using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using MagicBeauty.Store.Application.Common;
using MagicBeauty.Store.Application.Features.Brands;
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
    /// nombre, descripcion, estado, precios (una lista de Alegra por tipo de precio) e
    /// inventario. A los productos sin imagen principal les trae la foto de Alegra, y
    /// cambia la que vino de Alegra si alli cambio.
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
/// <item>Precios: cada lista de Alegra se asigna por su id a un tipo de precio de la tienda
/// (<see cref="AlegraOptions.PriceLists"/>). Si Alegra no trae precio en una lista, se conserva
/// el de la tienda y queda un aviso.</item>
/// <item>El listado de la tienda permite comparar nombre, estado, existencias y precios:
/// el detalle de un producto solo se carga si algo difiere.</item>
/// <item>Fotos: solo se tocan las imagenes que vinieron de Alegra; las subidas en el
/// administrador nunca se reemplazan.</item>
/// <item>Solo usa los servicios de Application, asi que respeta las mismas reglas que el
/// formulario de producto y deja los movimientos de inventario.</item>
/// <item>Cada producto se guarda por separado: un item con error no detiene a los demas.</item>
/// </list>
/// </summary>
public sealed partial class AlegraProductSyncService(
    IAlegraClient alegraClient,
    IProductService productService,
    IPriceTypeService priceTypeService,
    IBrandService brandService,
    AlegraDbContext linksDb,
    AlegraSyncLock syncLock,
    IAlegraImageDownloader imageDownloader,
    AlegraImageMemory imageMemory,
    IOptions<AlegraOptions> options,
    ILogger<AlegraProductSyncService> logger) : IAlegraProductSyncService
{
    internal const string InventoryReason = "Sincronización con Alegra";
    internal const string AdjustmentType = "ADJUSTMENT";

    /// <summary>Origen que se guarda en las imagenes traidas de Alegra.</summary>
    public const string ImageSource = "ALEGRA";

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

        var priceTargets = await ResolvePriceTargetsAsync(settings, result, cancellationToken);
        var catalog = new StoreCatalog(await productService.GetAllAsync(null, null, null, null, null, cancellationToken));
        var links = await LoadLinksAsync(catalog, cancellationToken);
        // Alegra no trae la marca: se deduce del final de su nombre (ver AlegraBrandMatcher).
        var brands = new AlegraBrandMatcher(await brandService.GetAllAsync(null, cancellationToken));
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
                        await UpdateAndCountAsync(linkedProduct, item, link, priceTargets, brands, result, cancellationToken);
                        QueueImage(pendingImages, imageBudget, result, linkedProduct, link, item);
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
                        await UpdateAndCountAsync(existing, item, newLink, priceTargets, brands, result, cancellationToken);
                        QueueImage(pendingImages, imageBudget, result, existing, newLink, item);
                        continue;
                    }

                    if (string.IsNullOrEmpty(name))
                    {
                        Skip(result, reference, name, "No tiene nombre en Alegra; no se puede crear el producto.");
                        continue;
                    }

                    var created = await CreateAsync(reference, name, item, priceTargets, brands, result, cancellationToken);
                    var createdProduct = catalog.Add(created);
                    var createdLink = links.Add(created.Id, alegraId);
                    createdLink.DescriptionHash = DescriptionHash(item);
                    result.Created++;
                    QueueImage(pendingImages, imageBudget, result, createdProduct, createdLink, item);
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

        try
        {
            await ImportImagesAsync(pendingImages, imageBudget, result, settings, cancellationToken);
        }
        finally
        {
            // Fecha de la ultima revision de cada foto: ordena las revisiones de la proxima corrida.
            await linksDb.SaveChangesAsync(CancellationToken.None);
        }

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
            "Alegra: {Total} items, {Created} creados, {Updated} actualizados, {Unchanged} sin cambios, {Linked} asociados, {Skipped} omitidos, {Failed} con error, {Images} fotos, {Replaced} fotos cambiadas, {WithoutImage} sin imagen, {MissingPrices} sin precio en alguna lista",
            result.Total, result.Created, result.Updated, result.Unchanged, result.Linked, result.Skipped, result.Failed,
            result.ImagesImported, result.ImagesReplaced, result.ProductsWithoutImage, result.ProductsMissingPrices);

        return result;
    }

    private async Task UpdateAndCountAsync(
        ProductListItemDto product,
        AlegraItem item,
        AlegraProductLink link,
        IReadOnlyList<PriceTarget> priceTargets,
        AlegraBrandMatcher brands,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var changed = await UpdateAsync(product, item, link, priceTargets, brands, result, cancellationToken);
        link.LastSyncedAt = DateTime.UtcNow;

        if (changed) result.Updated++;
        else result.Unchanged++;
    }

    private async Task<bool> UpdateAsync(
        ProductListItemDto listed,
        AlegraItem item,
        AlegraProductLink link,
        IReadOnlyList<PriceTarget> priceTargets,
        AlegraBrandMatcher brands,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var alegraName = string.IsNullOrWhiteSpace(item.Name) ? null : item.Name.Trim();
        // La marca con la que termina el nombre de Alegra; sin coincidencia se conserva la de la tienda.
        var matchedBrand = brands.Match(alegraName ?? listed.Name);
        var brandId = matchedBrand?.Id ?? listed.BrandId;
        var descriptionHash = DescriptionHash(item);
        var amounts = ReadPrices(item, priceTargets, result, listed.Reference, listed.Name);
        var quantity = AlegraQuantity(item, result, listed.Reference, listed.Name);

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
            || brandId != listed.BrandId
            || (quantity is not null && !listed.HasVariants && quantity != listed.TotalQuantity)
            // El listado trae los precios activos por tipo: un precio faltante, inactivo o distinto exige el detalle.
            || amounts.Any(price => !listed.Prices.TryGetValue(price.Target.PriceTypeId, out var current) || current != price.Amount)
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

        // Con el detalle a la vista: la marca deducida, o la que el producto ya tiene.
        brandId = matchedBrand?.Id ?? product.BrandId;

        if (name != product.Name || description != product.Description || item.IsActive != product.IsActive || brandId != product.BrandId)
        {
            await productService.UpdateAsync(product.Id, new UpdateProductRequest
            {
                Name = name,
                Description = description,
                BrandId = brandId,
                IsActive = item.IsActive
            }, cancellationToken);
            changed = true;

            if (brandId != product.BrandId)
            {
                result.BrandsUpdated++;
                result.Issues.Add(new AlegraSyncIssue
                {
                    Kind = AlegraSyncIssue.Warning,
                    Reference = product.Reference,
                    Name = name,
                    Message = $"Marca: {(string.IsNullOrEmpty(product.BrandName) ? "sin marca" : product.BrandName)} → {matchedBrand!.Name}, según el nombre en Alegra."
                });
            }
        }

        // Que pasa con cada precio que trae Alegra: se crea (no existia) o se actualiza (cambio o estaba inactivo).
        var created = new List<PriceTarget>();
        var updated = new List<PriceTarget>();
        foreach (var amount in amounts)
        {
            var current = product.Prices.FirstOrDefault(price => price.PriceTypeId == amount.Target.PriceTypeId);
            if (current is null) created.Add(amount.Target);
            else if (current.Amount != amount.Amount || !current.IsActive) updated.Add(amount.Target);
        }

        if (created.Count + updated.Count > 0)
        {
            // SetPrices reemplaza la lista completa (y actualiza la fecha del producto):
            // se conservan los tipos de precio que no vinieron de Alegra en esta corrida.
            var fromAlegra = amounts.Select(amount => amount.Target.PriceTypeId).ToHashSet();
            var prices = product.Prices
                .Where(price => !fromAlegra.Contains(price.PriceTypeId))
                .Select(price => new UpsertProductPriceRequest
                {
                    PriceTypeId = price.PriceTypeId,
                    Amount = price.Amount,
                    IsActive = price.IsActive
                })
                .Concat(amounts.Select(amount => amount.ToRequest()))
                .ToList();

            await productService.SetPricesAsync(product.Id, new SetProductPricesRequest { Prices = prices }, cancellationToken);
            created.ForEach(target => target.Stats.Created++);
            updated.ForEach(target => target.Stats.Updated++);
            changed = true;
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
        IReadOnlyList<PriceTarget> priceTargets,
        AlegraBrandMatcher brands,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var amounts = ReadPrices(item, priceTargets, result, reference, name);

        var created = await productService.CreateAsync(new CreateProductRequest
        {
            Reference = reference,
            Name = name,
            Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim(),
            // Alegra no trae la marca: la del final del nombre, o sin marca.
            BrandId = brands.Match(name)?.Id,
            HasVariants = false,
            // Nace inactivo: el administrador le pone categorias e imagenes y lo publica.
            IsActive = false,
            InitialQuantity = AlegraQuantity(item, result, reference, name) ?? 0,
            Prices = amounts.Select(amount => amount.ToRequest()).ToList()
        }, cancellationToken);

        foreach (var amount in amounts) amount.Target.Stats.Created++;
        return created;
    }

    /// <summary>
    /// Precios de Alegra para cada tipo de precio mapeado. Si una lista no trae precio
    /// (o no es positivo), se cuenta, se avisa y el precio de la tienda se conserva.
    /// </summary>
    private static List<AlegraAmount> ReadPrices(
        AlegraItem item,
        IReadOnlyList<PriceTarget> targets,
        AlegraProductSyncResult result,
        string? reference,
        string? name)
    {
        var amounts = new List<AlegraAmount>();
        var missing = new List<PriceTarget>();

        foreach (var target in targets)
        {
            var amount = item.Price.FirstOrDefault(price => price.IdPriceList?.Trim() == target.ListId)?.Price;
            if (amount > 0) amounts.Add(new AlegraAmount(target, decimal.Round(amount.Value, 2)));
            else missing.Add(target);
        }

        if (missing.Count > 0)
        {
            result.ProductsMissingPrices++;
            foreach (var target in missing) target.Stats.Missing++;

            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = reference,
                Name = name,
                Message = "Alegra no trae precio en " + string.Join(", ", missing.Select(target => target.Describe())) +
                          ": se conservó el de la tienda."
            });
        }

        return amounts;
    }

    // ----- Fotos -----

    /// <summary>
    /// Anota el producto para revisar su foto al final de la corrida. Alegra manda sobre la
    /// foto de los productos vinculados:
    /// <list type="bullet">
    /// <item>Sin imagen principal: se le busca la foto de Alegra.</item>
    /// <item>Con imagen principal traida de Alegra: se mira si en Alegra cambio.</item>
    /// <item>Con una imagen que no vino de Alegra (subida a mano o de la carga inicial): si el
    /// item tiene foto en Alegra, la reemplaza. Si no tiene, se conserva, salvo que sea de un
    /// producto anterior (su texto, el nombre al subirla, ya no coincide con Alegra).</item>
    /// </list>
    /// </summary>
    private void QueueImage(
        List<ImageCandidate> pending,
        ImageBudget budget,
        AlegraProductSyncResult result,
        ProductListItemDto product,
        AlegraProductLink link,
        AlegraItem item)
    {
        if (!budget.Enabled)
        {
            return;
        }

        // El nombre vigente es el de Alegra: el del listado de la tienda puede ser el anterior.
        var alegraName = string.IsNullOrWhiteSpace(item.Name) ? product.Name : item.Name.Trim();

        if (string.IsNullOrEmpty(product.MainImageUrl))
        {
            if (imageMemory.RecentlyWithoutImage(link.AlegraItemId))
            {
                ReportWithoutImage(result, product, "en Alegra no tiene foto (revisado hace menos de 1 hora).");
                return;
            }

            pending.Add(new ImageCandidate(product, link, item, ImageWork.Import, alegraName));
            return;
        }

        if (string.Equals(product.MainImageSource, ImageSource, StringComparison.Ordinal))
        {
            // Solo se puede saber si cambio cuando se guardo el id de la foto de Alegra.
            if (product.MainImageId is not null && !string.IsNullOrEmpty(product.MainImageSourceReference))
            {
                pending.Add(new ImageCandidate(product, link, item, ImageWork.CheckAlegra, alegraName));
            }

            return;
        }

        pending.Add(new ImageCandidate(product, link, item, ImageWork.Adopt, alegraName)
        {
            Stale = IsFromAnotherProduct(product.MainImageAltText, alegraName)
        });
    }

    /// <summary>
    /// Una foto que no vino de Alegra es de otro producto cuando su texto alternativo (el
    /// nombre que tenia el producto al subirla) no coincide con el nombre de Alegra: la
    /// referencia paso a otro producto o se renombro. Sin texto no se puede saber.
    /// </summary>
    private static bool IsFromAnotherProduct(string? altText, string alegraName) =>
        !string.IsNullOrWhiteSpace(altText) && !AlegraBrandMatcher.SameName(altText, alegraName);

    /// <summary>
    /// Trae las fotos pendientes dentro del cupo y del tiempo de la corrida. Primero los
    /// productos sin imagen (los que no fallaron hace poco y, entre ellos, los mas recientes
    /// de la tienda); despues, las fotos que son de otro producto; al final, las demas
    /// revisiones, empezando por las revisadas hace mas tiempo.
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
            .OrderBy(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Work == ImageWork.Import && imageMemory.RecentlyFailed(candidate.Link.AlegraItemId))
            .ThenBy(candidate => candidate.Work == ImageWork.Import ? DateTime.MinValue : candidate.Link.ImageCheckedAt ?? DateTime.MinValue)
            .ThenByDescending(candidate => candidate.Product.Id)
            .ToList();

        foreach (var candidate in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (DateTime.UtcNow >= deadline)
            {
                budget.Stop();
            }

            if (candidate.Work == ImageWork.CheckAlegra)
            {
                await CheckAlegraImageAsync(candidate, budget, result, cancellationToken);
                continue;
            }

            if (candidate.Work == ImageWork.Adopt)
            {
                await AdoptAlegraImageAsync(candidate, budget, result, cancellationToken);
                continue;
            }

            if (!budget.TryTake())
            {
                budget.Postponed++;
                ReportWithoutImage(result, candidate.Product, "quedó pendiente para la próxima actualización (cupo de fotos por corrida).");
                continue;
            }

            await ImportImageAsync(candidate, budget, result, cancellationToken);
        }
    }

    /// <summary>
    /// Le trae al producto sin imagen la foto de Alegra: la favorita o, si no hay, la
    /// primera. Si no queda con imagen, el motivo queda en el resumen.
    /// </summary>
    private async Task ImportImageAsync(
        ImageCandidate candidate,
        ImageBudget budget,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var product = candidate.Product;
        var alegraId = candidate.Link.AlegraItemId;

        try
        {
            var attempt = await TryUploadAlegraImageAsync(candidate, cancellationToken);

            if (attempt.Image is not null)
            {
                product.MainImageUrl = attempt.Image.Url;
                imageMemory.Forget(alegraId);
                result.ImagesImported++;
                return;
            }

            if (attempt.Failure is null)
            {
                imageMemory.RememberWithoutImage(alegraId);
                ReportWithoutImage(result, product, "en Alegra no tiene foto.");
                return;
            }

            // La siguiente corrida empieza por otros productos y deja este para el final.
            imageMemory.RememberFailure(alegraId);
            ReportWithoutImage(result, product, attempt.Failure);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HandleAlegraError(exception, budget, alegraId);
            ReportWithoutImage(result, product, "no se pudo consultar la foto en Alegra: " + ReadableMessage(exception));
            logger.LogWarning(exception, "Alegra: no se pudo importar la foto del item {AlegraId} ({Reference})", alegraId, product.Reference);
        }
    }

    /// <summary>
    /// La imagen principal vino de Alegra: si alli la foto cambio, se sube la nueva como
    /// principal y se borra la anterior (registro y archivo). Si Alegra ya no tiene foto,
    /// se conserva la actual.
    /// </summary>
    private async Task CheckAlegraImageAsync(
        ImageCandidate candidate,
        ImageBudget budget,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var product = candidate.Product;
        var alegraId = candidate.Link.AlegraItemId;

        // Si el listado trae las fotos y la principal es la misma, no hace falta consultar nada.
        if (candidate.Item.Images is { Count: > 0 } listed && PreferredImageKey(listed) == product.MainImageSourceReference)
        {
            candidate.Link.ImageCheckedAt = DateTime.UtcNow;
            return;
        }

        if (!budget.TryTake())
        {
            return;
        }

        try
        {
            var images = candidate.Item.Images is { Count: > 0 } fromListing
                ? fromListing
                : await DetailImagesAsync(alegraId, cancellationToken);
            candidate.Link.ImageCheckedAt = DateTime.UtcNow;

            var key = PreferredImageKey(images);
            if (key is null || key == product.MainImageSourceReference)
            {
                return;
            }

            var attempt = await TryUploadAlegraImageAsync(candidate with { Item = new AlegraItem { Id = alegraId, Images = images } }, cancellationToken);
            if (attempt.Image is null)
            {
                result.Issues.Add(new AlegraSyncIssue
                {
                    Kind = AlegraSyncIssue.Warning,
                    Reference = product.Reference,
                    Name = product.Name,
                    Message = "La foto cambió en Alegra pero no se pudo traer: " + (attempt.Failure ?? "Alegra no la entregó.") + " Se conservó la actual."
                });
                return;
            }

            result.ImagesReplaced++;
            var previousId = product.MainImageId!.Value;
            product.MainImageUrl = attempt.Image.Url;
            product.MainImageId = attempt.Image.Id;
            product.MainImageSourceReference = key;

            try
            {
                // La anterior ya no es principal (la nueva la reemplazo): se borra con su archivo.
                await productService.DeleteImageAsync(previousId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Alegra: no se pudo borrar la foto anterior {ImageId} de {Reference}", previousId, product.Reference);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HandleAlegraError(exception, budget, alegraId);
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = product.Reference,
                Name = product.Name,
                Message = "No se pudo revisar si cambió la foto en Alegra: " + ReadableMessage(exception)
            });
            logger.LogWarning(exception, "Alegra: no se pudo revisar la foto del item {AlegraId} ({Reference})", alegraId, product.Reference);
        }
    }

    /// <summary>
    /// La imagen principal no vino de Alegra. Si el item tiene foto en Alegra, esa pasa a ser
    /// la principal y la anterior se borra (registro y archivo), con las demas fotos generales
    /// que eran del producto anterior. Si Alegra no tiene foto, la actual se conserva salvo que
    /// sea de otro producto: entonces se quita y el producto queda sin imagen hasta que la
    /// tenga en Alegra. Las fotos de tonos no se tocan.
    /// </summary>
    private async Task AdoptAlegraImageAsync(
        ImageCandidate candidate,
        ImageBudget budget,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var product = candidate.Product;
        var alegraId = candidate.Link.AlegraItemId;

        if (!budget.TryTake())
        {
            if (candidate.Stale)
            {
                result.Issues.Add(new AlegraSyncIssue
                {
                    Kind = AlegraSyncIssue.Warning,
                    Reference = product.Reference,
                    Name = candidate.AlegraName,
                    Message = $"La foto parece de otro producto («{product.MainImageAltText}»): se revisará en la próxima actualización (cupo de fotos por corrida)."
                });
            }

            return;
        }

        try
        {
            var images = candidate.Item.Images is { Count: > 0 } fromListing
                ? fromListing
                : await DetailImagesAsync(alegraId, cancellationToken);
            candidate.Link.ImageCheckedAt = DateTime.UtcNow;

            if (!OrderedImages(images).Any())
            {
                if (candidate.Stale)
                {
                    await DeleteImagesAsync(candidate, image => IsFromAnotherProduct(image.AltText, candidate.AlegraName), cancellationToken);
                    result.ImagesRemoved++;
                    ReportWithoutImage(result, product, $"se quitó la foto de «{product.MainImageAltText}», que era de otro producto, y en Alegra no tiene foto.");
                }

                return;
            }

            var attempt = await TryUploadAlegraImageAsync(candidate with { Item = new AlegraItem { Id = alegraId, Images = images } }, cancellationToken);
            if (attempt.Image is null)
            {
                result.Issues.Add(new AlegraSyncIssue
                {
                    Kind = AlegraSyncIssue.Warning,
                    Reference = product.Reference,
                    Name = candidate.AlegraName,
                    Message = "No se pudo traer la foto de Alegra para reemplazar la actual: " + (attempt.Failure ?? "Alegra no la entregó.") + " Se conservó la actual."
                });
                return;
            }

            result.ImagesReplaced++;
            var previousId = product.MainImageId;
            product.MainImageUrl = attempt.Image.Url;
            product.MainImageId = attempt.Image.Id;
            product.MainImageSource = ImageSource;

            // La anterior principal y las fotos generales del producto anterior.
            await DeleteImagesAsync(
                candidate,
                image => image.Id != attempt.Image.Id && (image.Id == previousId || IsFromAnotherProduct(image.AltText, candidate.AlegraName)),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HandleAlegraError(exception, budget, alegraId);
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = product.Reference,
                Name = candidate.AlegraName,
                Message = "No se pudo revisar la foto en Alegra: " + ReadableMessage(exception)
            });
            logger.LogWarning(exception, "Alegra: no se pudo revisar la foto del item {AlegraId} ({Reference})", alegraId, product.Reference);
        }
    }

    /// <summary>Borra (registro y archivo) las fotos generales que no vinieron de Alegra y cumplen la condicion.</summary>
    private async Task DeleteImagesAsync(ImageCandidate candidate, Func<ProductImageDto, bool> shouldDelete, CancellationToken cancellationToken)
    {
        var images = await productService.GetImagesAsync(candidate.Product.Id, cancellationToken);

        foreach (var image in images.Where(image => image.ProductVariantId is null
                     && !string.Equals(image.Source, ImageSource, StringComparison.Ordinal)
                     && shouldDelete(image)))
        {
            try
            {
                await productService.DeleteImageAsync(image.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Alegra: no se pudo borrar la foto {ImageId} de {Reference}", image.Id, candidate.Product.Reference);
            }
        }
    }

    private void HandleAlegraError(Exception exception, ImageBudget budget, string alegraId)
    {
        if (exception is AlegraException { RateLimited: true })
        {
            // Alegra pidio frenar: el resto de fotos queda para la proxima corrida.
            budget.Stop();
        }
        else
        {
            imageMemory.RememberFailure(alegraId);
        }
    }

    private static string ReadableMessage(Exception exception) =>
        exception is AlegraException or AlegraImageDownloadException ? exception.Message : "error inesperado.";

    /// <summary>
    /// Fotos del listado si trae alguna (una lista vacia del listado no prueba que el item no
    /// tenga fotos: eso lo dice el detalle). Si la URL del listado vencio, se reintenta con
    /// las recien firmadas del detalle.
    /// </summary>
    private async Task<UploadAttempt> TryUploadAlegraImageAsync(ImageCandidate candidate, CancellationToken cancellationToken)
    {
        var alegraId = candidate.Link.AlegraItemId;
        var fromListing = candidate.Item.Images is { Count: > 0 };
        var images = fromListing ? candidate.Item.Images! : await DetailImagesAsync(alegraId, cancellationToken);
        var attempt = await TryUploadAsync(candidate, images, cancellationToken);

        if (attempt.Image is null && fromListing && attempt.Expired)
        {
            attempt = await TryUploadAsync(candidate, await DetailImagesAsync(alegraId, cancellationToken), cancellationToken);
        }

        return attempt;
    }

    private async Task<List<AlegraItemImage>> DetailImagesAsync(string alegraId, CancellationToken cancellationToken) =>
        (await alegraClient.GetItemWithImagesAsync(alegraId, cancellationToken))?.Images ?? [];

    /// <summary>
    /// Prueba las fotos en orden (favorita primero) hasta guardar una, marcada como de
    /// Alegra. Si ninguna sirve, devuelve el motivo del ultimo intento; sin imagen ni
    /// motivo = no habia ninguna foto utilizable.
    /// </summary>
    private async Task<UploadAttempt> TryUploadAsync(
        ImageCandidate candidate,
        IReadOnlyList<AlegraItemImage> images,
        CancellationToken cancellationToken)
    {
        string? failure = null;
        var expired = false;

        foreach (var image in OrderedImages(images).Take(3))
        {
            MemoryStream content;
            try
            {
                content = await imageDownloader.DownloadAsync(image.Url!.Trim(), ImageUploadRules.MaxBytes, cancellationToken);
            }
            catch (AlegraImageDownloadException exception)
            {
                failure = "error al descargar la foto de Alegra: " + exception.Message;
                expired = exception.Expired;
                continue;
            }

            try
            {
                await using (content)
                {
                    var saved = await productService.UploadImageAsync(
                        candidate.Product.Id,
                        // El texto es el nombre vigente en Alegra: asi se sabe de que producto es la foto.
                        new ProductImageUpload(content, content.Length, candidate.AlegraName, ProductVariantId: null, DisplayOrder: 0, IsMain: true,
                            Source: ImageSource, SourceReference: ImageKey(image)),
                        cancellationToken);
                    return new UploadAttempt(saved, null, false);
                }
            }
            catch (ArgumentException exception)
            {
                failure = "la foto de Alegra no es una imagen válida: " + exception.Message;
                expired = false;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failure = "error al subir la foto al almacenamiento.";
                expired = false;
                logger.LogWarning(exception, "Alegra: no se pudo guardar la foto de {Reference}", candidate.Product.Reference);
            }
        }

        return new UploadAttempt(null, failure, expired);
    }

    /// <summary>Favorita primero, luego en el orden de Alegra; solo las que tienen URL.</summary>
    private static IEnumerable<AlegraItemImage> OrderedImages(IReadOnlyList<AlegraItemImage> images) =>
        images
            .Select((image, index) => (image, index))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.image.Url))
            .OrderByDescending(entry => entry.image.Favorite)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.image)
            .DistinctBy(image => image.Url!.Trim(), StringComparer.Ordinal);

    private static string? PreferredImageKey(IReadOnlyList<AlegraItemImage> images) =>
        OrderedImages(images).FirstOrDefault() is { } image ? ImageKey(image) : null;

    /// <summary>
    /// Identificador de una foto de Alegra: su <c>images[].id</c>. La URL nunca sirve para
    /// comparar (lleva firma y vencimiento). Sin id = no se puede saber si cambio.
    /// </summary>
    internal static string? ImageKey(AlegraItemImage image) =>
        string.IsNullOrWhiteSpace(image.Id) ? null : image.Id.Trim();

    private static void ReportWithoutImage(AlegraProductSyncResult result, ProductListItemDto product, string reason)
    {
        result.ProductsWithoutImage++;
        result.Issues.Add(new AlegraSyncIssue
        {
            Kind = AlegraSyncIssue.Warning,
            Reference = product.Reference,
            Name = product.Name,
            Message = "Sin imagen principal: " + reason
        });
    }

    /// <summary>Que se hace con la foto de un producto al final de la corrida.</summary>
    private enum ImageWork
    {
        /// <summary>No tiene imagen principal: se trae la de Alegra.</summary>
        Import,

        /// <summary>Su imagen principal vino de Alegra: se mira si alli cambio.</summary>
        CheckAlegra,

        /// <summary>Su imagen principal no vino de Alegra: la de Alegra la reemplaza.</summary>
        Adopt
    }

    /// <summary>Producto cuya foto se revisa al final de la corrida.</summary>
    /// <param name="AlegraName">Nombre vigente en Alegra; con el se guardan y se comparan las fotos.</param>
    private sealed record ImageCandidate(ProductListItemDto Product, AlegraProductLink Link, AlegraItem Item, ImageWork Work, string AlegraName)
    {
        /// <summary>La foto que tiene es de un producto anterior (solo en <see cref="ImageWork.Adopt"/>).</summary>
        public bool Stale { get; init; }

        /// <summary>Orden en el cupo: sin imagen, luego fotos de otro producto, luego el resto.</summary>
        public int Priority => Work == ImageWork.Import ? 0 : Stale ? 1 : 2;
    }

    private sealed record UploadAttempt(ProductImageDto? Image, string? Failure, bool Expired);

    /// <summary>Cupo de consultas y descargas de fotos en una corrida.</summary>
    private sealed class ImageBudget(int limit, bool enabled)
    {
        private int remaining = limit;

        public bool Enabled { get; } = enabled;

        /// <summary>Productos sin imagen que quedaron para la proxima corrida.</summary>
        public int Postponed { get; set; }

        public bool TryTake()
        {
            if (remaining <= 0)
            {
                return false;
            }

            remaining--;
            return true;
        }

        public void Stop() => remaining = 0;
    }

    // ----- Vinculos y precios -----

    /// <summary>Vinculos guardados; los de productos que ya no existen se descartan.</summary>
    private async Task<LinkIndex> LoadLinksAsync(StoreCatalog catalog, CancellationToken cancellationToken)
    {
        var stored = await linksDb.ProductLinks.ToListAsync(cancellationToken);
        var orphans = stored.Where(link => !catalog.ById.ContainsKey(link.ProductId)).ToList();

        // El producto se borro en la tienda: si vuelve a llegar de Alegra se asocia o se crea de nuevo.
        linksDb.ProductLinks.RemoveRange(orphans);

        return new LinkIndex(linksDb, stored.Except(orphans));
    }

    /// <summary>
    /// Lista de Alegra (por id) → tipo de precio de la tienda (por codigo), segun
    /// <see cref="AlegraOptions.PriceLists"/>; si esta vacia, la pareja antigua
    /// <see cref="AlegraOptions.PriceListId"/> / <see cref="AlegraOptions.PriceTypeCode"/>.
    /// Un mapeo invalido se avisa y se ignora; los demas siguen.
    /// </summary>
    private async Task<IReadOnlyList<PriceTarget>> ResolvePriceTargetsAsync(
        AlegraOptions settings,
        AlegraProductSyncResult result,
        CancellationToken cancellationToken)
    {
        var priceTypes = await priceTypeService.GetAllAsync(cancellationToken);
        var targets = new List<PriceTarget>();

        void Warn(string message) =>
            result.Issues.Add(new AlegraSyncIssue { Kind = AlegraSyncIssue.Warning, Message = message });

        if (settings.PriceLists.Count == 0)
        {
            var legacy = string.IsNullOrWhiteSpace(settings.PriceTypeCode)
                ? priceTypes.FirstOrDefault(type => type.IsDefault)
                : FindPriceType(priceTypes, settings.PriceTypeCode);

            if (legacy is null)
            {
                Warn("No se encontró el tipo de precio configurado para Alegra: los precios no se actualizaron.");
            }
            else
            {
                targets.Add(new PriceTarget(legacy, settings.PriceListId));
            }
        }
        else
        {
            foreach (var mapping in settings.PriceLists)
            {
                var priceType = FindPriceType(priceTypes, mapping.PriceTypeCode);

                if (mapping.PriceListId <= 0)
                {
                    Warn($"La lista de Alegra para el tipo de precio \"{mapping.PriceTypeCode}\" no tiene un id válido: ese precio no se actualizó.");
                }
                else if (priceType is null)
                {
                    Warn($"No existe el tipo de precio \"{mapping.PriceTypeCode}\" en la tienda: la lista {mapping.PriceListId} de Alegra no se aplicó.");
                }
                else if (targets.Any(target => target.PriceTypeId == priceType.Id))
                {
                    Warn($"El tipo de precio \"{priceType.Code}\" está asignado a más de una lista de Alegra: se usó solo la primera.");
                }
                else
                {
                    targets.Add(new PriceTarget(priceType, mapping.PriceListId));
                }
            }
        }

        result.Prices = targets.Select(target => target.Stats).ToList();
        return targets;
    }

    private static PriceTypeDto? FindPriceType(IEnumerable<PriceTypeDto> priceTypes, string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? null
            : priceTypes.FirstOrDefault(type => string.Equals(type.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Lista de Alegra que alimenta un tipo de precio de la tienda, con sus conteos.</summary>
    private sealed class PriceTarget
    {
        public PriceTarget(PriceTypeDto priceType, int priceListId)
        {
            PriceTypeId = priceType.Id;
            ListId = priceListId.ToString(CultureInfo.InvariantCulture);
            Stats = new AlegraPriceStats { PriceTypeCode = priceType.Code, PriceTypeName = priceType.Name, PriceListId = priceListId };
        }

        public int PriceTypeId { get; }

        public string ListId { get; }

        public AlegraPriceStats Stats { get; }

        public string Describe() => $"la lista {ListId} ({Stats.PriceTypeName})";
    }

    private sealed record AlegraAmount(PriceTarget Target, decimal Amount)
    {
        public UpsertProductPriceRequest ToRequest() => new() { PriceTypeId = Target.PriceTypeId, Amount = Amount };
    }

    /// <summary>
    /// Existencias de la tienda: <c>inventory.availableQuantity</c> de Alegra, que es el
    /// total de todas las bodegas (no se elige una bodega). Enteras y no negativas: un
    /// negativo (vendido sin existencias en Alegra) se guarda como 0 con un aviso. Null si
    /// el item no maneja inventario.
    /// </summary>
    private static int? AlegraQuantity(AlegraItem item, AlegraProductSyncResult result, string? reference, string? name)
    {
        if (item.Inventory?.AvailableQuantity is not { } quantity)
        {
            return null;
        }

        if (quantity < 0)
        {
            result.Issues.Add(new AlegraSyncIssue
            {
                Kind = AlegraSyncIssue.Warning,
                Reference = reference,
                Name = name,
                Message = $"En Alegra tiene inventario negativo ({quantity.ToString("0.##", CultureInfo.InvariantCulture)}): en la tienda quedó en 0."
            });
            return 0;
        }

        return (int)Math.Floor(quantity);
    }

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
