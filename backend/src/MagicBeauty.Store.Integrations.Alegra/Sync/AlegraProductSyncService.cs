using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using MagicBeauty.Store.Application.Common;
using MagicBeauty.Store.Application.Features.PriceTypes;
using MagicBeauty.Store.Application.Features.Products;
using MagicBeauty.Store.Contracts.PriceTypes.Responses;
using MagicBeauty.Store.Contracts.Products.Requests;
using MagicBeauty.Store.Contracts.Products.Responses;
using MagicBeauty.Store.Integrations.Alegra.Client;
using MagicBeauty.Store.Integrations.Alegra.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MagicBeauty.Store.Integrations.Alegra.Sync;

public interface IAlegraProductSyncService
{
    /// <summary>
    /// Trae los items de Alegra y actualiza (o crea) los productos de la tienda:
    /// nombre, descripcion, estado, precio e inventario. A los productos sin imagen
    /// principal les trae la foto de Alegra.
    /// </summary>
    Task<AlegraProductSyncResult> SyncAsync(CancellationToken cancellationToken);
}

/// <summary>Ya hay una actualizacion en curso: no se lanzan dos a la vez.</summary>
public sealed class AlegraSyncInProgressException()
    : Exception("Ya hay una actualización desde Alegra en curso. Espera a que termine.");

/// <summary>Una sola actualizacion a la vez en esta instancia del API.</summary>
public sealed class AlegraSyncLock
{
    internal SemaphoreSlim Semaphore { get; } = new(1, 1);
}

/// <summary>
/// Lo que paso hace poco con las fotos de cada item (en esta instancia), para que el cupo
/// de fotos avance hacia los demas productos en la siguiente corrida:
/// <list type="bullet">
/// <item>Confirmado sin foto en Alegra: no se vuelve a consultar durante un rato.</item>
/// <item>Fallo al traer la foto: se reintenta, pero despues de los que no se han intentado.</item>
/// </list>
/// </summary>
public sealed class AlegraImageMemory
{
    internal static readonly TimeSpan WithoutImageFor = TimeSpan.FromHours(1);
    internal static readonly TimeSpan FailedFor = TimeSpan.FromHours(1);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> withoutImage = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> failed = new(StringComparer.Ordinal);

    internal bool RecentlyWithoutImage(string alegraId) =>
        withoutImage.TryGetValue(alegraId, out var checkedAt) && DateTime.UtcNow - checkedAt < WithoutImageFor;

    internal bool RecentlyFailed(string alegraId) =>
        failed.TryGetValue(alegraId, out var failedAt) && DateTime.UtcNow - failedAt < FailedFor;

    internal void RememberWithoutImage(string alegraId)
    {
        failed.TryRemove(alegraId, out _);
        withoutImage[alegraId] = DateTime.UtcNow;
    }

    internal void RememberFailure(string alegraId) => failed[alegraId] = DateTime.UtcNow;

    internal void Forget(string alegraId)
    {
        withoutImage.TryRemove(alegraId, out _);
        failed.TryRemove(alegraId, out _);
    }
}

/// <summary>
/// Sincronizacion bajo demanda (boton del administrador).
/// <list type="bullet">
/// <item>El cruce es por el <b>id de Alegra</b>, guardado en <c>alegra.ProductLinks</c>. La
/// referencia solo se usa la primera vez, para asociar un producto existente o crear uno nuevo.</item>
/// <item>El listado de la tienda permite comparar nombre, estado, existencias y precio
/// predeterminado: el detalle de un producto solo se carga si algo difiere.</item>
/// <item>Solo usa los servicios de Application, asi que respeta las mismas reglas que el
/// formulario de producto y deja los movimientos de inventario.</item>
/// <item>Cada producto se guarda por separado: un item con error no detiene a los demas.</item>
/// </list>
/// </summary>
public sealed partial class AlegraProductSyncService(
    IAlegraClient alegraClient,
    IProductService productService,
    IPriceTypeService priceTypeService,
    AlegraDbContext linksDb,
    AlegraSyncLock syncLock,
    IAlegraImageDownloader imageDownloader,
    AlegraImageMemory imageMemory,
    IOptions<AlegraOptions> options,
    ILogger<AlegraProductSyncService> logger) : IAlegraProductSyncService
{
    internal const string InventoryReason = "Sincronización con Alegra";
    internal const string AdjustmentType = "ADJUSTMENT";

    [GeneratedRegex("^[A-Z]{3}[0-9]{3}$")]
    private static partial Regex StoreReferencePattern();

    public async Task<AlegraProductSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        if (!await syncLock.Semaphore.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            throw new AlegraSyncInProgressException();
        }

        try
        {
            return await RunAsync(cancellationToken);
        }
        finally
        {
            syncLock.Semaphore.Release();
        }
    }

    private async Task<AlegraProductSyncResult> RunAsync(CancellationToken cancellationToken)
    {
        var result = new AlegraProductSyncResult { StartedAt = DateTime.UtcNow };
        var settings = options.Value;

        var items = await alegraClient.GetItemsAsync(cancellationToken);
        result.Total = items.Count;

        var priceType = await ResolvePriceTypeAsync(settings, result, cancellationToken);
        var catalog = new StoreCatalog(await productService.GetAllAsync(null, null, null, null, null, cancellationToken));
        var links = await LoadLinksAsync(catalog, cancellationToken);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var imageBudget = new ImageBudget(settings.ImportImages ? Math.Max(0, settings.MaxImagesPerRun) : 0, settings.ImportImages);
        // Las fotos se traen al final y por prioridad, no en el orden del listado de Alegra:
        // asi el cupo no se gasta siempre en los mismos productos del principio.
        var pendingImages = new List<ImageCandidate>();

        try
        {
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var alegraId = item.Id?.Trim() ?? string.Empty;
                var reference = item.Reference?.Trim().ToUpperInvariant() ?? string.Empty;
                var name = item.Name?.Trim();
                var label = reference.Length > 0 ? reference : null;

                if (alegraId.Length == 0)
                {
                    Skip(result, label, name, "El ítem no tiene id en Alegra.");
                    continue;
                }

                if (!seenIds.Add(alegraId))
                {
                    Skip(result, label, name, "Alegra devolvió el mismo ítem dos veces; se tomó solo el primero.");
                    continue;
                }

                try
                {
                    if (links.ByAlegraId.TryGetValue(alegraId, out var link))
                    {
                        // Ya asociado: el id manda, aunque la referencia haya cambiado en Alegra.
                        var linkedProduct = catalog.ById[link.ProductId];
                        await UpdateAndCountAsync(linkedProduct, item, link, priceType, settings, result, cancellationToken);
                        QueueImage(pendingImages, imageBudget, linkedProduct, alegraId, item);
                        continue;
                    }

                    // Primera vez que se ve este item: se asocia por referencia o se crea.
                    if (reference.Length == 0)
                    {
                        Skip(result, null, name, "No tiene referencia en Alegra: no se puede asociar ni crear.");
                        continue;
                    }

                    if (!StoreReferencePattern().IsMatch(reference))
                    {
                        Skip(result, reference, name, "La referencia no tiene el formato de la tienda (3 letras y 3 números).");
                        continue;
                    }

                    if (catalog.ByReference.TryGetValue(reference, out var existing))
                    {
                        if (links.ByProductId.TryGetValue(existing.Id, out var other))
                        {
                            Skip(result, reference, name,
                                $"El producto ya está asociado a otro ítem de Alegra (id {other.AlegraItemId}); revisa la referencia repetida en Alegra.");
                            continue;
                        }

                        var newLink = links.Add(existing.Id, alegraId);
                        result.Linked++;
                        await UpdateAndCountAsync(existing, item, newLink, priceType, settings, result, cancellationToken);
                        QueueImage(pendingImages, imageBudget, existing, alegraId, item);
                        continue;
                    }

                    if (string.IsNullOrEmpty(name))
                    {
                        Skip(result, reference, name, "No tiene nombre en Alegra; no se puede crear el producto.");
                        continue;
                    }

                    var created = await CreateAsync(reference, name, item, priceType, settings, cancellationToken);
                    var createdProduct = catalog.Add(created);
                    var createdLink = links.Add(created.Id, alegraId);
                    createdLink.DescriptionHash = DescriptionHash(item);
                    result.Created++;
                    QueueImage(pendingImages, imageBudget, createdProduct, alegraId, item);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    result.Failed++;
                    result.Issues.Add(new AlegraSyncIssue
                    {
                        Kind = AlegraSyncIssue.Error,
                        Reference = label,
                        Name = name,
                        // Los errores de negocio traen un mensaje para el usuario; el resto no se expone.
                        Message = exception is ArgumentException or InvalidOperationException or KeyNotFoundException
                            ? exception.Message
                            : "No se pudo actualizar el producto."
                    });
                    logger.LogWarning(exception, "Alegra: no se pudo sincronizar el item {AlegraId} ({Reference})", alegraId, reference);
                }
            }
        }
        finally
        {
            // Los vinculos se guardan aunque la corrida se corte: los productos ya creados
            // quedan asociados y la siguiente corrida no los duplica.
            await linksDb.SaveChangesAsync(CancellationToken.None);
        }

        await ImportImagesAsync(pendingImages, imageBudget, result, settings, cancellationToken);

        if (imageBudget.Postponed > 0)
        {
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Message = imageBudget.Postponed == 1
                    ? "1 producto sin imagen quedó pendiente de traer su foto de Alegra: vuelve a ejecutar la actualización."
                    : $"{imageBudget.Postponed} productos sin imagen quedaron pendientes de traer su foto de Alegra: vuelve a ejecutar la actualización."
            });
        }

        result.FinishedAt = DateTime.UtcNow;
        logger.LogInformation(
            "Alegra: {Total} items, {Created} creados, {Updated} actualizados, {Unchanged} sin cambios, {Linked} asociados, {Skipped} omitidos, {Failed} con error, {Images} fotos, {Postponed} fotos pendientes",
            result.Total, result.Created, result.Updated, result.Unchanged, result.Linked, result.Skipped, result.Failed, result.ImagesImported, imageBudget.Postponed);

        return result;
    }

    private async Task UpdateAndCountAsync(
        ProductListItemDto product,
        AlegraItem item,
        AlegraProductLink link,
        PriceTypeDto? priceType,
        AlegraOptions settings,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var changed = await UpdateAsync(product, item, link, priceType, settings, result, cancellationToken);
        link.LastSyncedAt = DateTime.UtcNow;

        if (changed) result.Updated++;
        else result.Unchanged++;
    }

    private async Task<bool> UpdateAsync(
        ProductListItemDto listed,
        AlegraItem item,
        AlegraProductLink link,
        PriceTypeDto? priceType,
        AlegraOptions settings,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var alegraName = string.IsNullOrWhiteSpace(item.Name) ? null : item.Name.Trim();
        var descriptionHash = DescriptionHash(item);
        var amount = AlegraPrice(item, settings);
        var quantity = AlegraQuantity(item);

        if (quantity is not null && listed.HasVariants)
        {
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = listed.Reference,
                Name = listed.Name,
                Message = "Tiene tonos: el inventario se maneja por tono y no se actualizó desde Alegra."
            });
        }

        // Comparacion rapida contra el listado: si nada difiere no se carga el detalle.
        var mayDiffer =
            (alegraName is not null && alegraName != listed.Name)
            || item.IsActive != listed.IsActive
            || (quantity is not null && !listed.HasVariants && quantity != listed.TotalQuantity)
            // El listado solo trae el precio predeterminado: otro tipo de precio exige el detalle.
            || (priceType is not null && amount is not null && (!priceType.IsDefault || listed.DefaultPrice != amount))
            // La descripcion no esta en el listado: se mira si cambio en Alegra desde la ultima vez.
            || (descriptionHash is not null && descriptionHash != link.DescriptionHash);

        if (!mayDiffer)
        {
            return false;
        }

        var product = await productService.GetByIdAsync(listed.Id, cancellationToken);
        var changed = false;

        // Nombre y descripcion: solo si Alegra trae un valor, para no borrar lo de la tienda.
        var name = alegraName ?? product.Name;
        var description = string.IsNullOrWhiteSpace(item.Description) ? product.Description : item.Description.Trim();

        if (name != product.Name || description != product.Description || item.IsActive != product.IsActive)
        {
            await productService.UpdateAsync(product.Id, new UpdateProductRequest
            {
                Name = name,
                Description = description,
                // La marca nunca se toca desde Alegra: se conserva la de la tienda.
                BrandId = product.BrandId,
                IsActive = item.IsActive
            }, cancellationToken);
            changed = true;
        }

        if (priceType is not null && amount is not null)
        {
            var current = product.Prices.FirstOrDefault(price => price.PriceTypeId == priceType.Id);
            if (current is null || current.Amount != amount || !current.IsActive)
            {
                // SetPrices reemplaza la lista completa: se conservan los demas tipos de precio.
                var prices = product.Prices
                    .Where(price => price.PriceTypeId != priceType.Id)
                    .Select(price => new UpsertProductPriceRequest
                    {
                        PriceTypeId = price.PriceTypeId,
                        Amount = price.Amount,
                        IsActive = price.IsActive
                    })
                    .Append(new UpsertProductPriceRequest { PriceTypeId = priceType.Id, Amount = amount.Value })
                    .ToList();

                await productService.SetPricesAsync(product.Id, new SetProductPricesRequest { Prices = prices }, cancellationToken);
                changed = true;
            }
        }

        if (quantity is not null && !product.HasVariants)
        {
            var variant = product.Variants.FirstOrDefault(variant => variant.IsDefault) ?? product.Variants.FirstOrDefault();
            if (variant is not null && variant.Quantity != quantity)
            {
                await productService.AdjustInventoryAsync(variant.Id, new AdjustInventoryRequest
                {
                    Type = AdjustmentType,
                    Quantity = quantity.Value - variant.Quantity,
                    Reason = InventoryReason
                }, cancellationToken);
                changed = true;
            }
        }

        link.DescriptionHash = descriptionHash ?? link.DescriptionHash;
        return changed;
    }

    private async Task<ProductDto> CreateAsync(
        string reference,
        string name,
        AlegraItem item,
        PriceTypeDto? priceType,
        AlegraOptions settings,
        CancellationToken cancellationToken)
    {
        var amount = AlegraPrice(item, settings);

        return await productService.CreateAsync(new CreateProductRequest
        {
            Reference = reference,
            Name = name,
            Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim(),
            // La marca la decide solo la tienda: Alegra no la trae y el producto nace sin marca.
            BrandId = null,
            HasVariants = false,
            // Nace inactivo: el administrador le pone categorias e imagenes y lo publica.
            IsActive = false,
            InitialQuantity = AlegraQuantity(item) ?? 0,
            Prices = priceType is not null && amount is not null
                ? [new UpsertProductPriceRequest { PriceTypeId = priceType.Id, Amount = amount.Value }]
                : []
        }, cancellationToken);
    }

    /// <summary>
    /// Anota el producto para buscarle foto al final de la corrida si no tiene imagen
    /// principal (activa y de producto, la misma regla del catalogo).
    /// </summary>
    private void QueueImage(
        List<ImageCandidate> pending,
        ImageBudget budget,
        ProductListItemDto product,
        string alegraId,
        AlegraItem item)
    {
        if (budget.Enabled && string.IsNullOrEmpty(product.MainImageUrl) && !imageMemory.RecentlyWithoutImage(alegraId))
        {
            pending.Add(new ImageCandidate(product, alegraId, item));
        }
    }

    /// <summary>
    /// Trae las fotos pendientes dentro del cupo y del tiempo de la corrida. Primero los
    /// productos que no fallaron hace poco y, entre ellos, los mas recientes de la tienda
    /// (los que se acaban de crear desde Alegra son los que mas seguro no tienen foto).
    /// </summary>
    private async Task ImportImagesAsync(
        List<ImageCandidate> pending,
        ImageBudget budget,
        AlegraProductSyncResult result,
        AlegraOptions settings,
        CancellationToken cancellationToken)
    {
        if (pending.Count == 0)
        {
            return;
        }

        var deadline = result.StartedAt + TimeSpan.FromSeconds(Math.Max(0, settings.ImageTimeLimitSeconds));
        var ordered = pending
            .OrderBy(candidate => imageMemory.RecentlyFailed(candidate.AlegraId))
            .ThenByDescending(candidate => candidate.Product.Id)
            .ToList();

        foreach (var candidate in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (DateTime.UtcNow >= deadline)
            {
                budget.Stop();
            }

            if (!budget.TryTake())
            {
                continue;
            }

            await ImportImageAsync(candidate.Product, candidate.AlegraId, candidate.Item, budget, result, cancellationToken);
        }
    }

    /// <summary>
    /// Le trae al producto la foto de Alegra: la favorita o, si no hay, la primera. Un
    /// problema con la foto queda como aviso y no afecta al resto del producto.
    /// </summary>
    private async Task ImportImageAsync(
        ProductListItemDto product,
        string alegraId,
        AlegraItem item,
        ImageBudget budget,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        try
        {
            // Solo se confia en las fotos del listado si trae alguna: una lista vacia del
            // listado no prueba que el item no tenga fotos, eso lo dice el detalle.
            var fromListing = item.Images is { Count: > 0 };
            var images = fromListing ? item.Images! : await DetailImagesAsync(alegraId, cancellationToken);
            var attempt = await TryUploadAsync(product, images, cancellationToken);

            // Las URLs del listado pueden estar vencidas: el detalle trae unas recien firmadas.
            if (attempt.Url is null && fromListing && attempt.Error is AlegraImageDownloadException { Expired: true })
            {
                attempt = await TryUploadAsync(product, await DetailImagesAsync(alegraId, cancellationToken), cancellationToken);
            }

            if (attempt.Url is not null)
            {
                product.MainImageUrl = attempt.Url;
                imageMemory.Forget(alegraId);
                result.ImagesImported++;
                return;
            }

            if (attempt.Error is null)
            {
                imageMemory.RememberWithoutImage(alegraId);
                result.Issues.Add(new AlegraSyncIssue
                {
                    Kind = AlegraSyncIssue.Warning,
                    Reference = product.Reference,
                    Name = product.Name,
                    Message = "No tiene imagen principal y en Alegra no tiene foto."
                });
                return;
            }

            throw attempt.Error;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (exception is AlegraException { RateLimited: true })
            {
                // Alegra pidio frenar: el resto de fotos queda para la proxima corrida.
                budget.Stop();
            }
            else
            {
                // La siguiente corrida empieza por otros productos y deja este para el final.
                imageMemory.RememberFailure(alegraId);
            }

            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = product.Reference,
                Name = product.Name,
                Message = "No se pudo traer la foto de Alegra: " + (exception is AlegraException or AlegraImageDownloadException or ArgumentException
                    ? exception.Message
                    : "error al guardar la imagen.")
            });
            logger.LogWarning(exception, "Alegra: no se pudo importar la foto del item {AlegraId} ({Reference})", alegraId, product.Reference);
        }
    }

    private async Task<List<AlegraItemImage>> DetailImagesAsync(string alegraId, CancellationToken cancellationToken) =>
        (await alegraClient.GetItemWithImagesAsync(alegraId, cancellationToken))?.Images ?? [];

    /// <summary>
    /// Prueba las fotos en orden (favorita primero) hasta guardar una. Devuelve la URL
    /// guardada, o el ultimo error; ambos null si no habia ninguna foto utilizable.
    /// </summary>
    private async Task<(string? Url, Exception? Error)> TryUploadAsync(
        ProductListItemDto product,
        IReadOnlyList<AlegraItemImage> images,
        CancellationToken cancellationToken)
    {
        var candidates = images
            .Select((image, index) => (image, index))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.image.Url))
            .OrderByDescending(entry => entry.image.Favorite)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.image.Url!.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(3);

        Exception? lastError = null;
        foreach (var url in candidates)
        {
            try
            {
                await using var content = await imageDownloader.DownloadAsync(url, ImageUploadRules.MaxBytes, cancellationToken);
                var image = await productService.UploadImageAsync(
                    product.Id,
                    new ProductImageUpload(content, content.Length, product.Name, ProductVariantId: null, DisplayOrder: 0, IsMain: true),
                    cancellationToken);
                return (image.Url, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                lastError = exception;
            }
        }

        return (null, lastError);
    }

    /// <summary>Producto sin imagen principal al que se le buscara foto al final de la corrida.</summary>
    private sealed record ImageCandidate(ProductListItemDto Product, string AlegraId, AlegraItem Item);

    /// <summary>Cupo de productos a los que se les busca foto en una corrida.</summary>
    private sealed class ImageBudget(int limit, bool enabled)
    {
        private int remaining = limit;

        public bool Enabled { get; } = enabled;

        /// <summary>Productos sin imagen que quedaron para la proxima corrida.</summary>
        public int Postponed { get; private set; }

        public bool TryTake()
        {
            if (remaining > 0)
            {
                remaining--;
                return true;
            }

            Postponed++;
            return false;
        }

        public void Stop() => remaining = 0;
    }

    /// <summary>Vinculos guardados; los de productos que ya no existen se descartan.</summary>
    private async Task<LinkIndex> LoadLinksAsync(StoreCatalog catalog, CancellationToken cancellationToken)
    {
        var stored = await linksDb.ProductLinks.ToListAsync(cancellationToken);
        var orphans = stored.Where(link => !catalog.ById.ContainsKey(link.ProductId)).ToList();

        // El producto se borro en la tienda: si vuelve a llegar de Alegra se asocia o se crea de nuevo.
        linksDb.ProductLinks.RemoveRange(orphans);

        return new LinkIndex(linksDb, stored.Except(orphans));
    }

    private async Task<PriceTypeDto?> ResolvePriceTypeAsync(
        AlegraOptions settings,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var priceTypes = await priceTypeService.GetAllAsync(cancellationToken);
        var priceType = string.IsNullOrWhiteSpace(settings.PriceTypeCode)
            ? priceTypes.FirstOrDefault(type => type.IsDefault)
            : priceTypes.FirstOrDefault(type => string.Equals(type.Code, settings.PriceTypeCode.Trim(), StringComparison.OrdinalIgnoreCase));

        if (priceType is null)
        {
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Message = "No se encontró el tipo de precio configurado para Alegra: los precios no se actualizaron."
            });
        }

        return priceType;
    }

    /// <summary>Precio de la lista configurada; null si Alegra no lo trae o no es positivo.</summary>
    private static decimal? AlegraPrice(AlegraItem item, AlegraOptions settings)
    {
        var listId = settings.PriceListId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var amount = item.Price.FirstOrDefault(price => price.IdPriceList == listId)?.Price;

        return amount > 0 ? decimal.Round(amount.Value, 2) : null;
    }

    /// <summary>Existencias enteras y no negativas; null si el item no maneja inventario.</summary>
    private static int? AlegraQuantity(AlegraItem item) =>
        item.Inventory?.AvailableQuantity is { } quantity
            ? (int)Math.Floor(Math.Max(0, quantity))
            : null;

    /// <summary>Huella (SHA-256) de la descripcion de Alegra; null si viene vacia.</summary>
    private static string? DescriptionHash(AlegraItem item) =>
        string.IsNullOrWhiteSpace(item.Description)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Description.Trim())));

    private static void Skip(AlegraProductSyncResult result, string? reference, string? name, string message)
    {
        result.Skipped++;
        result.Issues.Add(new AlegraSyncIssue { Kind = AlegraSyncIssue.Skipped, Reference = reference, Name = name, Message = message });
    }

    /// <summary>Productos de la tienda por id y por referencia (una sola consulta).</summary>
    private sealed class StoreCatalog
    {
        public StoreCatalog(IEnumerable<ProductListItemDto> products)
        {
            foreach (var product in products) Add(product);
        }

        public Dictionary<int, ProductListItemDto> ById { get; } = [];

        public Dictionary<string, ProductListItemDto> ByReference { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ProductListItemDto Add(ProductListItemDto product)
        {
            ById[product.Id] = product;
            ByReference[product.Reference] = product;
            return product;
        }

        public ProductListItemDto Add(ProductDto created) => Add(new ProductListItemDto
        {
            Id = created.Id,
            Reference = created.Reference,
            Name = created.Name,
            BrandId = created.BrandId,
            HasVariants = created.HasVariants,
            IsActive = created.IsActive
        });
    }

    /// <summary>Vinculos en memoria, en ambos sentidos; los nuevos se agregan al contexto.</summary>
    private sealed class LinkIndex
    {
        private readonly AlegraDbContext db;

        public LinkIndex(AlegraDbContext db, IEnumerable<AlegraProductLink> links)
        {
            this.db = db;
            foreach (var link in links) Index(link);
        }

        public Dictionary<string, AlegraProductLink> ByAlegraId { get; } = new(StringComparer.Ordinal);

        public Dictionary<int, AlegraProductLink> ByProductId { get; } = [];

        public AlegraProductLink Add(int productId, string alegraId)
        {
            var now = DateTime.UtcNow;
            var link = new AlegraProductLink { ProductId = productId, AlegraItemId = alegraId, LinkedAt = now, LastSyncedAt = now };
            db.ProductLinks.Add(link);
            Index(link);
            return link;
        }

        private void Index(AlegraProductLink link)
        {
            ByAlegraId[link.AlegraItemId] = link;
            ByProductId[link.ProductId] = link;
        }
    }
}
