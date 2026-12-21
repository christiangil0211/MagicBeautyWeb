using System.Net;
using System.Text;
using System.Text.Json;

using MagicBeauty.Store.Application.Common.Interfaces;
using MagicBeauty.Store.Application.Features.Brands;
using MagicBeauty.Store.Application.Features.PriceTypes;
using MagicBeauty.Store.Application.Features.Products;
using MagicBeauty.Store.Contracts.Products.Requests;
using MagicBeauty.Store.Domain.Entities;
using MagicBeauty.Store.Domain.Enums;
using MagicBeauty.Store.Infrastructure.Persistence;
using MagicBeauty.Store.Infrastructure.Persistence.Repositories;
using MagicBeauty.Store.Integrations.Alegra;
using MagicBeauty.Store.Integrations.Alegra.Client;
using MagicBeauty.Store.Integrations.Alegra.Persistence;
using MagicBeauty.Store.Integrations.Alegra.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

/// <summary>Integracion con Alegra: actualizacion bajo demanda de productos.</summary>
public sealed class AlegraIntegrationTests : IDisposable
{
    private const int Retail = 1;
    private const int Wholesale = 2;
    private static readonly DateTime SeededAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly MagicBeautyDbContext db;
    private readonly AlegraDbContext linksDb;
    private Mock<IProductService> products = null!;
    private Mock<IAlegraClient> AlegraMock = null!;
    private readonly AlegraImageMemory imageMemory = new();
    private readonly FakeDownloader fakeDownloader = new();
    private IAlegraImageDownloader Downloader => fakeDownloader;
    /// <summary>Fotos que devuelve el detalle de Alegra, por id de item.</summary>
    private readonly Dictionary<string, Func<List<AlegraItemImage>>> DetailImages = [];
    private readonly List<string> SavedBlobs = [];
    private readonly List<string> DeletedBlobs = [];
    private bool FailStorage;
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];

    public AlegraIntegrationTests()
    {
        db = CreateStoreDatabase();
        linksDb = new AlegraDbContext(new DbContextOptionsBuilder<AlegraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    }

    public void Dispose()
    {
        db.Dispose();
        linksDb.Dispose();
    }

    // ----- Cruce por id de Alegra -----

    [Fact]
    public async Task LinksExistingProductsByReferenceTheFirstTimeAndThenByAlegraId()
    {
        var first = await SyncAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((1, 0, 1), (first.Linked, first.Created, first.Unchanged));
        Assert.Equal(("501", 1), await LinkAsync(1));

        // En Alegra le cambiaron la referencia: sigue siendo el mismo producto por su id.
        var second = await SyncAsync(Item("501", "XYZ999", "Labial rojo intenso", 20000m, 10));
        db.ChangeTracker.Clear();

        Assert.Equal((0, 0, 1), (second.Linked, second.Created, second.Updated));
        Assert.Equal("Labial rojo intenso", (await LoadAsync("ACO011")).Name);
        Assert.False(await db.Products.AnyAsync(product => product.Reference == "XYZ999"));
    }

    [Fact]
    public async Task DoesNotLinkTwoAlegraItemsToTheSameProduct()
    {
        var result = await SyncAsync(
            Item("501", "ACO011", "Labial rojo", 20000m, 10),
            Item("502", "aco011", "Copia con la misma referencia", 1m, 1));

        Assert.Equal((1, 1), (result.Linked, result.Skipped));
        Assert.Contains("id 501", result.Issues.Single().Message);
        Assert.Equal("Labial rojo", (await LoadAsync("ACO011")).Name);
    }

    [Fact]
    public async Task ForgetsTheLinkOfADeletedProductAndCreatesItAgain()
    {
        linksDb.ProductLinks.Add(new AlegraProductLink { ProductId = 999, AlegraItemId = "777", LinkedAt = SeededAt, LastSyncedAt = SeededAt });
        await linksDb.SaveChangesAsync();

        var result = await SyncAsync(Item("777", "NEW001", "Volvió a Alegra", 1000m, 1));

        Assert.Equal(1, result.Created);
        var product = await LoadAsync("NEW001");
        Assert.Equal(("777", product.Id), await LinkAsync(product.Id));
        Assert.False(await linksDb.ProductLinks.AnyAsync(link => link.ProductId == 999));
    }

    [Fact]
    public async Task SkipsItemsWithoutIdOrWithoutAUsableReference()
    {
        var result = await SyncAsync(
            Item(null, "NEW001", "Sin id", 1000m, 1),
            Item("601", null, "Sin referencia", 1000m, 1),
            Item("602", "12345", "Formato de Alegra", 1000m, 1),
            Item("603", "NEW002", "Válido", 1000m, 1),
            Item("603", "NEW002", "Repetido", 1000m, 1));

        Assert.Equal((5, 1, 4), (result.Total, result.Created, result.Skipped));
        Assert.All(result.Issues, issue => Assert.Equal(AlegraSyncIssue.Skipped, issue.Kind));
        Assert.Equal("Válido", (await LoadAsync("NEW002")).Name);
    }

    // ----- Datos que se actualizan -----

    [Fact]
    public async Task UpdatesNameDescriptionStatusPriceAndStockOfAnExistingProduct()
    {
        var result = await SyncAsync(Item("501", "ACO011", "Labial mate rojo", 25000m, 7, description: "Larga duración", status: "inactive"));
        db.ChangeTracker.Clear();

        Assert.Equal((1, 1, 0, 0, 0), (result.Total, result.Updated, result.Created, result.Skipped, result.Failed));
        var product = await LoadAsync("ACO011");
        Assert.Equal("Labial mate rojo", product.Name);
        Assert.Equal("Larga duración", product.Description);
        Assert.False(product.IsActive);
        // Solo cambia el tipo de precio configurado; el mayorista se conserva.
        Assert.Equal(25000m, product.Prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(15000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        // El inventario queda igual a Alegra y deja un ajuste trazable.
        var variant = product.Variants.Single();
        Assert.Equal(7, variant.Quantity);
        var movement = await db.InventoryMovements.SingleAsync(item => item.ProductVariantId == variant.Id);
        Assert.Equal((InventoryMovementType.Adjustment, -3, 10, 7), (movement.Type, movement.Quantity, movement.PreviousQuantity, movement.NewQuantity));
        Assert.Equal("Sincronización con Alegra", movement.Reason);
    }

    [Fact]
    public async Task CreatesMissingProductsInactiveWithoutBrandStockPriceAndLink()
    {
        var result = await SyncAsync(Item("700", "NEW001", "Base líquida", 42000m, 5));
        db.ChangeTracker.Clear();

        Assert.Equal(1, result.Created);
        var product = await LoadAsync("NEW001");
        Assert.False(product.IsActive);
        // El nombre no termina en ninguna marca: nace sin marca.
        Assert.Null(product.BrandId);
        Assert.False(product.HasVariants);
        Assert.Equal(5, product.Variants.Single().Quantity);
        Assert.Equal(42000m, product.Prices.Single().Amount);
        Assert.Equal(("700", product.Id), await LinkAsync(product.Id));
    }

    [Fact]
    public async Task NeverCreatesBrandsAndKeepsTheBrandWhenTheNameDoesNotEndInOne()
    {
        var brandsBefore = await db.Brands.CountAsync();

        await SyncAsync(
            Item("701", "NEW001", "Uno", 1000m, 1),
            Item("702", "NEW002", "Dos", 1000m, 1),
            Item("500", "ACO011", "Labial rojo renombrado", 1000m, 1));
        db.ChangeTracker.Clear();

        Assert.Equal(brandsBefore, await db.Brands.CountAsync());
        Assert.False(await db.Brands.AnyAsync(brand => brand.Name == "Sin marca"));
        Assert.Equal(1, (await LoadAsync("ACO011")).BrandId);
    }

    // ----- Marca: la del final del nombre en Alegra -----

    [Fact]
    public async Task Bri057TakesTheBrandThatEndsItsAlegraName()
    {
        // En Alegra la referencia paso a otro producto: el nombre trae la marca nueva.
        var result = await SyncAsync(Item("501", "ACO011", "LIP GLOSS SWEET CREAMY TRENDY", 20000m, 10));
        db.ChangeTracker.Clear();

        Assert.Equal((1, 1), (result.Updated, result.BrandsUpdated));
        Assert.Equal(2, (await LoadAsync("ACO011")).BrandId);
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011" && issue.Message == "Marca: Milagros → Trendy, según el nombre en Alegra.");
    }

    [Fact]
    public async Task AWrongBrandIsFixedEvenWhenNothingElseChanged()
    {
        // Nombre, precio y existencias iguales: solo la marca difiere del final del nombre.
        await SyncAsync(Item("501", "ACO011", "Labial rojo Kiss Beauty", 20000m, 10));
        var product = await db.Products.SingleAsync(item => item.Reference == "ACO011");
        product.BrandId = 1;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await SyncAsync(Item("501", "ACO011", "Labial rojo Kiss Beauty", 20000m, 10));

        Assert.Equal(1, result.BrandsUpdated);
        Assert.Equal(3, (await LoadAsync("ACO011")).BrandId);
    }

    [Fact]
    public async Task TheLongestBrandWinsAndAccentsOrCaseDoNotMatter()
    {
        await SyncAsync(
            Item("701", "SHA032", "Shampoo ADN salmón MAGIC HAIR", 1000m, 1),
            Item("702", "SHA033", "Shampoo liso hair", 1000m, 1),
            Item("703", "KIT014", "Kit viajero kiss-beauty", 1000m, 1));
        db.ChangeTracker.Clear();

        Assert.Equal(5, (await LoadAsync("SHA032")).BrandId);
        Assert.Equal(4, (await LoadAsync("SHA033")).BrandId);
        Assert.Equal(3, (await LoadAsync("KIT014")).BrandId);
    }

    [Fact]
    public async Task NeverAssignsAnInactiveBrandTheNoBrandPlaceholderOrABrandInTheMiddle()
    {
        db.Brands.Add(new Brand { Id = 7, Name = "Sin marca" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await SyncAsync(
            Item("701", "TIN009", "Tinta bear kiss PURPURE", 1000m, 1),
            Item("702", "GAN012", "Gancho mini SIN MARCA", 1000m, 1),
            Item("703", "PRI005", "Primer Trendy keep matte", 1000m, 1));
        db.ChangeTracker.Clear();

        Assert.Null((await LoadAsync("TIN009")).BrandId);
        Assert.Null((await LoadAsync("GAN012")).BrandId);
        Assert.Null((await LoadAsync("PRI005")).BrandId);
    }

    [Fact]
    public async Task DoesNotTouchTheStockOfProductsWithShadesAndWarnsAboutIt()
    {
        var result = await SyncAsync(Item("502", "TON001", "Paleta de tonos", 30000m, 99));
        db.ChangeTracker.Clear();

        Assert.Equal(1, result.Updated);
        Assert.Contains(result.Issues, issue => issue.Kind == AlegraSyncIssue.Warning && issue.Reference == "TON001");
        Assert.Equal(new[] { 4, 6 }, (await LoadAsync("TON001")).Variants.Select(variant => variant.Quantity).Order());
    }

    [Fact]
    public async Task UsesTheConfiguredPriceListAndPriceType()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        item.Price.Add(new AlegraItemPrice { IdPriceList = "2", Price = 13000m });

        await SyncAsync(new AlegraOptions { PriceListId = 2, PriceTypeCode = "mayorista" }, item);
        db.ChangeTracker.Clear();

        var prices = (await LoadAsync("ACO011")).Prices;
        Assert.Equal(13000m, prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal(20000m, prices.Single(price => price.PriceTypeId == Retail).Amount);
    }

    // ----- Precios: una lista de Alegra (por id) por cada tipo de precio -----

    /// <summary>General (1) → Detal y Mayorista (2) → Por mayor, como en produccion.</summary>
    private static AlegraOptions MappedPrices(int wholesaleListId = 2) => new()
    {
        ImportImages = false,
        PriceLists =
        [
            new AlegraPriceListMapping { PriceListId = 1, PriceTypeCode = "DETAL" },
            new AlegraPriceListMapping { PriceListId = wholesaleListId, PriceTypeCode = "MAYORISTA" }
        ]
    };

    private static AlegraItem WithPrice(AlegraItem item, string listId, decimal price)
    {
        item.Price.Add(new AlegraItemPrice { IdPriceList = listId, Price = price });
        return item;
    }

    [Fact]
    public async Task Mas002GetsRetailAndWholesaleFromTheirAlegraLists()
    {
        // Caso real: en la tienda el por mayor era 1.500 y en Alegra (Mayorista) es 48.000.
        await db.Products.AddAsync(new Product
        {
            Id = 3, Reference = "MAS002", Name = "MASCARILLA LECHE Y PROTEINA CLICK HAIR", IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt,
            Prices =
            [
                new ProductPrice { PriceTypeId = Retail, Amount = 60000m, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt },
                new ProductPrice { PriceTypeId = Wholesale, Amount = 1500m, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }
            ],
            Variants = [new ProductVariant { Name = "DEFAULT", Quantity = 2, IsDefault = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }]
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await SyncAsync(MappedPrices(),
            WithPrice(Item("900", "MAS002", "MASCARILLA LECHE Y PROTEINA CLICK HAIR", 60000m, 2), "2", 48000m));

        var product = await LoadAsync("MAS002");
        Assert.Equal(60000m, product.Prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(48000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        // La fecha del producto refleja el cambio de precio.
        Assert.True(product.UpdatedAt > SeededAt);
        Assert.Equal(1, result.Updated);
        Assert.Equal((0, 0, 0), Stats(result, "DETAL"));
        Assert.Equal((1, 0, 0), Stats(result, "MAYORISTA"));
    }

    [Fact]
    public async Task MapsListsByIdAndNotByTheirPositionInAlegra()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        // La lista mayorista llega primero y otra lista sin mapear en medio.
        item.Price.Insert(0, new AlegraItemPrice { IdPriceList = "5", Price = 999m });
        item.Price.Insert(0, new AlegraItemPrice { IdPriceList = "2", Price = 16000m });

        await SyncAsync(MappedPrices(), item);

        var prices = (await LoadAsync("ACO011")).Prices;
        Assert.Equal(20000m, prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(16000m, prices.Single(price => price.PriceTypeId == Wholesale).Amount);
    }

    [Fact]
    public async Task CreatesTheMissingWholesalePriceOfAnExistingProduct()
    {
        // ACO022 solo tiene precio al detal, como los 196 productos sin por mayor.
        await db.Products.AddAsync(new Product
        {
            Id = 4, Reference = "ACO022", Name = "Rubor", IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt,
            Prices = [new ProductPrice { PriceTypeId = Retail, Amount = 10000m, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }],
            Variants = [new ProductVariant { Name = "DEFAULT", Quantity = 1, IsDefault = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }]
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await SyncAsync(MappedPrices(), WithPrice(Item("901", "ACO022", "Rubor", 10000m, 1), "2", 8000m));

        Assert.Equal(8000m, (await LoadAsync("ACO022")).Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal((0, 1, 0), Stats(result, "MAYORISTA"));
    }

    [Fact]
    public async Task KeepsThePriceAndWarnsWhenAlegraDoesNotSendAMappedList()
    {
        var result = await SyncAsync(MappedPrices(), Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal(15000m, (await LoadAsync("ACO011")).Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal(1, result.ProductsMissingPrices);
        Assert.Equal((0, 0, 1), Stats(result, "MAYORISTA"));
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011" && issue.Message.Contains("lista 2") && issue.Message.Contains("se conservó"));
        // Nada cambio: ni siquiera se carga el detalle.
        Assert.Equal(1, result.Unchanged);
        products.Verify(service => service.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ADifferentWholesalePriceIsDetectedWithoutChangesInTheRetailPrice()
    {
        var result = await SyncAsync(MappedPrices(), WithPrice(Item("501", "ACO011", "Labial rojo", 20000m, 10), "2", 15000m));
        Assert.Equal(1, result.Unchanged);

        result = await SyncAsync(MappedPrices(), WithPrice(Item("501", "ACO011", "Labial rojo", 20000m, 10), "2", 14000m));
        Assert.Equal(1, result.Updated);
        Assert.Equal(14000m, (await LoadAsync("ACO011")).Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
    }

    [Fact]
    public async Task NewProductsGetEveryMappedPrice()
    {
        var result = await SyncAsync(MappedPrices(), WithPrice(Item("700", "NEW001", "Base líquida", 42000m, 5), "2", 33600m));

        var prices = (await LoadAsync("NEW001")).Prices;
        Assert.Equal(42000m, prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(33600m, prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal((0, 1, 0), Stats(result, "DETAL"));
        Assert.Equal((0, 1, 0), Stats(result, "MAYORISTA"));
    }

    [Fact]
    public async Task WarnsAboutMappingsToUnknownPriceTypesAndAppliesTheRest()
    {
        var settings = MappedPrices();
        settings.PriceLists.Add(new AlegraPriceListMapping { PriceListId = 3, PriceTypeCode = "DISTRIBUIDOR" });

        var result = await SyncAsync(settings, WithPrice(Item("501", "ACO011", "Labial rojo", 20000m, 10), "2", 14000m));

        Assert.Contains(result.Issues, issue => issue.Reference is null && issue.Message.Contains("DISTRIBUIDOR"));
        Assert.Equal(new[] { "DETAL", "MAYORISTA" }, result.Prices.Select(stats => stats.PriceTypeCode));
        Assert.Equal(14000m, (await LoadAsync("ACO011")).Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
    }

    // ----- Respuesta de GET /items de Alegra -----

    /// <summary>
    /// ACE009 y ACE008 tal como los devuelve GET /items de la cuenta de Magic Beauty
    /// (2026-12-09). Solo se cambiaron los valores de Signature y Key-Pair-Id de las URLs
    /// firmadas, para no guardar en el repositorio un acceso valido a las fotos.
    /// </summary>
    private const string RealAlegraItemsJson = """
        [
          {
            "id": "1499",
            "category": { "id": "5148", "name": "Ventas" },
            "hasNoIvaDays": false,
            "itemCategory": { "id": 13, "name": "CUIDADO CAPILAR", "description": "", "status": "active" },
            "name": "ACEITE ARGAN KARSEEL SOBRE",
            "description": null,
            "reference": "ACE009",
            "status": "active",
            "calculationScale": 6,
            "price": [
              { "idPriceList": "1", "name": "Detal", "type": "amount", "price": 8000, "currency": { "code": "COP", "symbol": "$" }, "main": true, "edited": false },
              { "idPriceList": "2", "name": "Mayorista", "type": "amount", "price": 5000, "currency": { "code": "COP", "symbol": "$" }, "main": false, "edited": false }
            ],
            "inventory": {
              "initialQuantity": 0,
              "initialQuantityDate": "2026-07-01",
              "unit": "unit",
              "unitCost": 2700,
              "availableQuantity": 11,
              "warehouses": [
                { "name": "BodegaPasoancho", "observations": null, "isDefault": false, "status": "active", "id": "2", "costCenter": null, "address": "Cll 13 # 44A-26", "initialQuantity": 0, "availableQuantity": 11, "minQuantity": null, "maxQuantity": null }
              ]
            },
            "accounting": {
              "inventory": { "id": "5046", "idParent": "5002", "name": "Inventarios", "text": "Inventarios", "code": null, "description": "", "type": "asset", "readOnly": false, "nature": "debit", "blocked": "no", "status": "active", "categoryRule": { "id": "7", "name": "Inventario", "key": "INVENTORY" }, "use": "movement", "showThirdPartyBalance": true },
              "inventariablePurchase": { "id": "5261", "idParent": "5260", "name": "Costos del inventario", "text": "Costos del inventario", "code": null, "description": "", "type": "cost", "readOnly": false, "nature": "debit", "blocked": "no", "status": "active", "categoryRule": { "id": "33", "name": "Costo de ventas", "key": "INVENTARIABLE_PURCHASES" }, "use": "movement", "showThirdPartyBalance": true }
            },
            "tax": [],
            "images": [
              {
                "id": 1667,
                "name": "WhatsApp Image 2026-10-22 at 12.42.57 PM.jpeg",
                "url": "https://cdn3.alegra.com/88ee0a89ba2c80c2e6c6955fe1ee5eada9854f8a-1792691071-WhatsApp+Image+2026-10-22+at+12.42.57+PM.jpeg?Expires=1797453927&Signature=FIRMA&Key-Pair-Id=LLAVE",
                "favorite": false
              },
              {
                "id": 1668,
                "name": "WhatsApp Image 2026-10-22 at 12.42.57 PM.jpeg",
                "url": "https://cdn3.alegra.com/88ee0a89ba2c80c2e6c6955fe1ee5eada9854f8a-1792691071-WhatsApp+Image+2026-10-22+at+12.42.57+PM.jpeg?Expires=1797453927&Signature=FIRMA&Key-Pair-Id=LLAVE",
                "favorite": true
              }
            ],
            "customFields": [],
            "productKey": null,
            "type": "product",
            "itemType": null
          },
          {
            "id": "1483",
            "category": { "id": "5148", "name": "Ventas" },
            "hasNoIvaDays": false,
            "itemCategory": { "id": 26, "name": "CUIDADO CORPORAL", "description": "", "status": "active" },
            "name": "ACEITE CORPORAL CHOCOLATE 150ML PURPURE",
            "description": null,
            "reference": "ACE008",
            "status": "active",
            "calculationScale": 6,
            "price": [
              { "idPriceList": "1", "name": "Detal", "type": "amount", "price": 28000, "currency": { "code": "COP", "symbol": "$" }, "main": true, "edited": false },
              { "idPriceList": "2", "name": "Mayorista", "type": "amount", "price": 23000, "currency": { "code": "COP", "symbol": "$" }, "main": false, "edited": false }
            ],
            "inventory": {
              "initialQuantity": 0,
              "initialQuantityDate": "2026-06-13",
              "unit": "unit",
              "unitCost": 17000,
              "availableQuantity": 0,
              "warehouses": [
                { "name": "BodegaPasoancho", "observations": null, "isDefault": false, "status": "active", "id": "2", "costCenter": null, "address": "Cll 13 # 44A-26", "initialQuantity": 0, "availableQuantity": 0, "minQuantity": null, "maxQuantity": null }
              ]
            },
            "accounting": {
              "inventory": { "id": "5046", "idParent": "5002", "name": "Inventarios", "text": "Inventarios", "code": null, "description": "", "type": "asset", "readOnly": false, "nature": "debit", "blocked": "no", "status": "active", "categoryRule": { "id": "7", "name": "Inventario", "key": "INVENTORY" }, "use": "movement", "showThirdPartyBalance": true },
              "inventariablePurchase": { "id": "5261", "idParent": "5260", "name": "Costos del inventario", "text": "Costos del inventario", "code": null, "description": "", "type": "cost", "readOnly": false, "nature": "debit", "blocked": "no", "status": "active", "categoryRule": { "id": "33", "name": "Costo de ventas", "key": "INVENTARIABLE_PURCHASES" }, "use": "movement", "showThirdPartyBalance": true }
            },
            "tax": [],
            "images": [
              {
                "id": 1477,
                "name": "Captura de pantalla 2026-06-22 170603.jpg",
                "url": "https://cdn3.alegra.com/88ee0a89ba2c80c2e6c6955fe1ee5eada9854f8a-1782166210-Captura+de+pantalla+2026-06-22+170603.jpg?Expires=1797453927&Signature=FIRMA&Key-Pair-Id=LLAVE",
                "favorite": true
              }
            ],
            "customFields": [],
            "productKey": null,
            "type": "product",
            "itemType": null
          }
        ]
        """;

    /// <summary>
    /// ACO030 (dos bodegas) y ACO031 (inventario negativo) tal como los devuelve GET /items
    /// (2026-12-09). Solo se cambiaron Signature y Key-Pair-Id de las URLs firmadas.
    /// </summary>
    private const string WarehouseCasesJson = """
        [
          {
            "id": "1217",
            "category": { "id": "5148", "name": "Ventas" },
            "hasNoIvaDays": false,
            "itemCategory": { "id": 13, "name": "CUIDADO CAPILAR", "description": "", "status": "active" },
            "name": "ACONDICIONADOR CEBOLLA MILAGROS",
            "description": null,
            "reference": "ACO030",
            "status": "active",
            "calculationScale": 6,
            "price": [
              { "idPriceList": "1", "name": "Detal", "type": "amount", "price": 37000, "currency": { "code": "COP", "symbol": "$" }, "main": true, "edited": false },
              { "idPriceList": "2", "name": "Mayorista", "type": "amount", "price": 32000, "currency": { "code": "COP", "symbol": "$" }, "main": false, "edited": false }
            ],
            "inventory": {
              "initialQuantity": 0,
              "initialQuantityDate": "2025-11-04",
              "unit": "unit",
              "unitCost": 27000,
              "availableQuantity": 3,
              "warehouses": [
                { "name": "BodegaPasoancho", "observations": null, "isDefault": false, "status": "active", "id": "2", "costCenter": null, "address": "Cll 13 # 44A-26", "initialQuantity": 0, "availableQuantity": 3, "minQuantity": 0, "maxQuantity": 0 },
                { "name": "Principal", "observations": null, "isDefault": true, "status": "active", "id": "1", "costCenter": null, "address": null, "initialQuantity": 0, "availableQuantity": 0, "minQuantity": null, "maxQuantity": null }
              ]
            },
            "tax": [],
            "images": [
              {
                "id": 1124,
                "name": "Imagen de WhatsApp 2025-11-11 a las 15.03.28_62a51c4a.jpg",
                "url": "https://cdn3.alegra.com/88ee0a89ba2c80c2e6c6955fe1ee5eada9854f8a-1762891605-Imagen+de+WhatsApp+2025-11-11+a+las+15.03.28_62a51c4a.jpg?Expires=1797454765&Signature=FIRMA&Key-Pair-Id=LLAVE",
                "favorite": true
              }
            ],
            "customFields": [],
            "productKey": null,
            "type": "product",
            "itemType": null
          },
          {
            "id": "1254",
            "category": { "id": "5148", "name": "Ventas" },
            "hasNoIvaDays": false,
            "itemCategory": { "id": 13, "name": "CUIDADO CAPILAR", "description": "", "status": "active" },
            "name": "ACONDICIONADOR AMINOACIDOS MAGIC HAIR",
            "description": null,
            "reference": "ACO031",
            "status": "active",
            "calculationScale": 6,
            "price": [
              { "idPriceList": "1", "name": "Detal", "type": "amount", "price": 45000, "currency": { "code": "COP", "symbol": "$" }, "main": true, "edited": false },
              { "idPriceList": "2", "name": "Mayorista", "type": "amount", "price": 35000, "currency": { "code": "COP", "symbol": "$" }, "main": false, "edited": false }
            ],
            "inventory": {
              "initialQuantity": 0,
              "initialQuantityDate": "2025-11-28",
              "unit": "unit",
              "unitCost": 26000,
              "availableQuantity": -1,
              "warehouses": [
                { "name": "BodegaPasoancho", "observations": null, "isDefault": false, "status": "active", "id": "2", "costCenter": null, "address": "Cll 13 # 44A-26", "initialQuantity": 0, "availableQuantity": -1, "minQuantity": 0, "maxQuantity": 0 }
              ]
            },
            "tax": [],
            "images": [
              {
                "id": 1182,
                "name": "Screenshot_4.png",
                "url": "https://cdn3.alegra.com/88ee0a89ba2c80c2e6c6955fe1ee5eada9854f8a-1766374270-Screenshot_4.png?Expires=1797454781&Signature=FIRMA&Key-Pair-Id=LLAVE",
                "favorite": true
              }
            ],
            "customFields": [],
            "productKey": null,
            "type": "product",
            "itemType": null
          }
        ]
        """;

    private static AlegraItem[] FromJson(string json) =>
        JsonSerializer.Deserialize<AlegraItem[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void ReadsTheRealAlegraResponse()
    {
        var items = FromJson(RealAlegraItemsJson);

        var ace009 = items[0];
        Assert.Equal(("1499", "ACE009", true), (ace009.Id, ace009.Reference, ace009.IsActive));
        // idPriceList llega como texto; el precio, como numero.
        Assert.Equal(new[] { ("1", 8000m), ("2", 5000m) }, ace009.Price.Select(price => (price.IdPriceList!, price.Price!.Value)));
        Assert.Equal(11m, ace009.Inventory!.AvailableQuantity);
        // images[].id llega como numero y se guarda como texto.
        Assert.Equal(new[] { ("1667", false), ("1668", true) }, ace009.Images!.Select(image => (image.Id!, image.Favorite)));
        Assert.Equal(("1483", "ACE008"), (items[1].Id, items[1].Reference));
    }

    [Fact]
    public async Task Ace009GetsRetailWholesaleStockAndItsFavoritePhoto()
    {
        var settings = MappedPrices();
        settings.ImportImages = true;

        var result = await SyncAsync(settings, FromJson(RealAlegraItemsJson)[0]);

        var product = await LoadAsync("ACE009");
        Assert.Equal(8000m, product.Prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(5000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal(11, product.Variants.Single().Quantity);
        Assert.Equal(0, result.ProductsMissingPrices);
        // Dos fotos con la misma URL: se usa la favorita (la segunda) y se guarda su id.
        Assert.Single(fakeDownloader.Requested);
        AlegraMock.Verify(client => client.GetItemWithImagesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        var image = Assert.Single(await ImagesAsync("ACE009"));
        Assert.Equal(("ALEGRA", "1668", true), (image.Source, image.SourceReference, image.IsMain));
    }

    [Fact]
    public async Task Ace008GetsItsPricesZeroStockAndItsOnlyPhoto()
    {
        var settings = MappedPrices();
        settings.ImportImages = true;

        await SyncAsync(settings, FromJson(RealAlegraItemsJson)[1]);

        var product = await LoadAsync("ACE008");
        Assert.Equal(28000m, product.Prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(23000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
        Assert.Equal(0, product.Variants.Single().Quantity);
        Assert.Equal("1477", Assert.Single(await ImagesAsync("ACE008")).SourceReference);
    }

    [Fact]
    public async Task TheSameRealPhotoIsNotDownloadedAgainOnTheNextRun()
    {
        var settings = MappedPrices();
        settings.ImportImages = true;
        await SyncAsync(settings, FromJson(RealAlegraItemsJson)[0]);
        fakeDownloader.Requested.Clear();

        // Alegra vuelve a firmar la URL en cada respuesta; el id de la favorita sigue siendo 1668.
        var again = FromJson(RealAlegraItemsJson.Replace("Expires=1797453927", "Expires=1797999999"))[0];
        var result = await SyncAsync(settings, again);

        Assert.Equal((0, 0), (result.ImagesReplaced, result.ImagesImported));
        Assert.Empty(fakeDownloader.Requested);
    }

    [Fact]
    public async Task Aco030UsesTheTotalOfAllWarehouses()
    {
        await SyncAsync(MappedPrices(), FromJson(WarehouseCasesJson)[0]);

        var product = await LoadAsync("ACO030");
        // inventory.availableQuantity (3) = BodegaPasoancho 3 + Principal 0.
        Assert.Equal(3, product.Variants.Single().Quantity);
        Assert.Equal(37000m, product.Prices.Single(price => price.PriceTypeId == Retail).Amount);
        Assert.Equal(32000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
    }

    [Fact]
    public async Task Aco031NegativeStockIsSavedAsZeroWithAWarning()
    {
        var result = await SyncAsync(MappedPrices(), FromJson(WarehouseCasesJson)[1]);

        var product = await LoadAsync("ACO031");
        Assert.Equal(0, product.Variants.Single().Quantity);
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO031" && issue.Message.Contains("inventario negativo (-1)"));
        Assert.Equal(35000m, product.Prices.Single(price => price.PriceTypeId == Wholesale).Amount);
    }

    [Fact]
    public async Task NegativeStockOfAnExistingProductLeavesItAtZero()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 0);
        item.Inventory = new AlegraItemInventory { AvailableQuantity = -3 };

        var result = await SyncAsync(item);

        Assert.Equal(0, (await LoadAsync("ACO011")).Variants.Single().Quantity);
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011" && issue.Message.Contains("inventario negativo (-3)"));
    }

    private static (int Updated, int Created, int Missing) Stats(AlegraProductSyncResult result, string code)
    {
        var stats = result.Prices.Single(stats => stats.PriceTypeCode == code);
        return (stats.Updated, stats.Created, stats.Missing);
    }

    [Fact]
    public async Task ItemsWithoutInventoryKeepTheStoreStock()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 0);
        item.Inventory = null;

        var result = await SyncAsync(item);

        Assert.Equal(1, result.Unchanged);
        Assert.Equal(10, (await LoadAsync("ACO011")).Variants.Single().Quantity);
    }

    // ----- Velocidad: el detalle solo se carga si algo difiere -----

    [Fact]
    public async Task DoesNotLoadTheDetailOfProductsThatDidNotChange()
    {
        var before = (await LoadAsync("ACO011")).UpdatedAt;

        var result = await SyncAsync(Item("501", "aco011", "Labial rojo", 20000m, 10));

        Assert.Equal(1, result.Unchanged);
        products.Verify(service => service.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(before, (await LoadAsync("ACO011")).UpdatedAt);
        Assert.Empty(await db.InventoryMovements.ToListAsync());
    }

    [Fact]
    public async Task ReloadsTheDetailOnlyWhenTheAlegraDescriptionChanges()
    {
        await SyncAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10, description: "Primera"));
        await SyncAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10, description: "Primera"));
        products.Verify(service => service.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        var result = await SyncAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10, description: "Segunda"));
        db.ChangeTracker.Clear();

        Assert.Equal(1, result.Updated);
        Assert.Equal("Segunda", (await LoadAsync("ACO011")).Description);
    }

    // ----- Fotos de Alegra -----

    [Fact]
    public async Task ImportsTheFavoritePhotoOfAnUnchangedProductWithoutMainImage()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/a.png"), Photo("https://alegra.test/fav.png", favorite: true)];

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        // Aunque los datos no cambien, la foto se trae igual.
        Assert.Equal((1, 1, 0), (result.Unchanged, result.ImagesImported, result.Failed));
        Assert.Equal(new[] { "https://alegra.test/fav.png" }, fakeDownloader.Requested);
        var image = Assert.Single(await ImagesAsync("ACO011"));
        Assert.True(image.IsMain && image.IsActive);
        Assert.Null(image.ProductVariantId);
        Assert.StartsWith("products/aco011/", Assert.Single(SavedBlobs));
        Assert.Equal("https://blob.test/product-images/" + SavedBlobs[0], image.Url);
    }

    [Fact]
    public async Task CreatedProductsGetThePhotoThatCameInTheListing()
    {
        var item = Item("700", "KIT058", "Kit labios", 42000m, 5);
        item.Images = [Photo("https://alegra.test/kit058.png")];

        var result = await SyncWithImagesAsync(item);

        Assert.Equal((1, 1), (result.Created, result.ImagesImported));
        Assert.Single(await ImagesAsync("KIT058"), image => image.IsMain && image.ProductVariantId is null);
        AlegraMock.Verify(client => client.GetItemWithImagesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }


    [Fact]
    public async Task AnExpiredListingUrlIsRetriedWithAFreshOneFromTheDetail()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        item.Images = [Photo("https://alegra.test/vencida.png")];
        DetailImages["501"] = () => [Photo("https://alegra.test/nueva.png")];
        fakeDownloader.Respond = url => url.Contains("vencida")
            ? throw new AlegraImageDownloadException("Alegra no entregó la foto (HTTP 403).") { Expired = true }
            : PngBytes;

        var result = await SyncWithImagesAsync(item);

        Assert.Equal(1, result.ImagesImported);
        Assert.Equal(new[] { "https://alegra.test/vencida.png", "https://alegra.test/nueva.png" }, fakeDownloader.Requested);
    }

    [Fact]
    public async Task WarnsWhenAlegraHasNoPhotoAndDoesNotAskAgainRightAway()
    {
        var first = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));
        var second = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Contains(first.Issues, issue => issue.Reference == "ACO011" && issue.Message == "Sin imagen principal: en Alegra no tiene foto.");
        // La segunda corrida no consulta, pero igual dice por que sigue sin imagen.
        Assert.Contains(second.Issues, issue => issue.Reference == "ACO011" && issue.Message.Contains("revisado hace menos de 1 hora"));
        Assert.Equal((1, 1), (first.ProductsWithoutImage, second.ProductsWithoutImage));
        // Cada corrida crea su propio cliente simulado: este es el de la segunda.
        AlegraMock.Verify(client => client.GetItemWithImagesAsync("501", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(await ImagesAsync("ACO011"));
    }

    [Fact]
    public async Task APhotoProblemIsAWarningAndNotAProductError()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/no-es-imagen.txt")];
        fakeDownloader.Respond = _ => Encoding.UTF8.GetBytes("esto no es una imagen");

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial mate", 20000m, 10));

        Assert.Equal((0, 1, 0), (result.Failed, result.Updated, result.ImagesImported));
        Assert.Contains(result.Issues, issue => issue.Kind == AlegraSyncIssue.Warning
            && issue.Message.StartsWith("Sin imagen principal: la foto de Alegra no es una imagen válida"));
        Assert.Equal("Labial mate", (await LoadAsync("ACO011")).Name);
        Assert.Empty(await ImagesAsync("ACO011"));
        Assert.Empty(SavedBlobs);
    }

    [Fact]
    public async Task StopsAtTheImageQuotaAndReportsWhatIsPending()
    {
        DetailImages["701"] = () => [Photo("https://alegra.test/1.png")];
        DetailImages["702"] = () => [Photo("https://alegra.test/2.png")];

        var result = await SyncAsync(new AlegraOptions { MaxImagesPerRun = 1 },
            Item("701", "KIT001", "Uno", 1000m, 1),
            Item("702", "KIT002", "Dos", 1000m, 1));

        Assert.Equal((2, 1), (result.Created, result.ImagesImported));
        Assert.Contains(result.Issues, issue => issue.Message.StartsWith("1 producto sin imagen quedó pendiente"));
    }

    [Fact]
    public async Task TheQuotaGoesFirstToTheNewestProductsAndNotToTheStartOfTheListing()
    {
        // Antes la foto se buscaba en el orden del listado de Alegra: con mas productos sin
        // imagen que cupo, los items nuevos (los KIT del final) nunca llegaban a su turno.
        DetailImages["701"] = () => [Photo("https://alegra.test/viejo.png")];
        DetailImages["702"] = () => [Photo("https://alegra.test/nuevo.png")];
        await SyncAsync(Item("701", "KIT001", "Viejo", 1000m, 1));
        await SyncAsync(Item("702", "KIT058", "Nuevo", 1000m, 1));

        var result = await SyncAsync(new AlegraOptions { MaxImagesPerRun = 1 },
            Item("701", "KIT001", "Viejo", 1000m, 1),
            Item("702", "KIT058", "Nuevo", 1000m, 1));

        Assert.Equal(1, result.ImagesImported);
        Assert.Single(await ImagesAsync("KIT058"));
        Assert.Empty(await ImagesAsync("KIT001"));
    }

    [Fact]
    public async Task APhotoThatFailedGoesLastSoTheNextRunMovesOn()
    {
        DetailImages["701"] = () => [Photo("https://alegra.test/bien.png")];
        DetailImages["702"] = () => [Photo("https://alegra.test/rota.png")];
        fakeDownloader.Respond = url => url.Contains("rota")
            ? throw new AlegraImageDownloadException("No se pudo descargar la foto de Alegra.")
            : PngBytes;
        await SyncAsync(Item("701", "KIT001", "Viejo", 1000m, 1));
        await SyncAsync(Item("702", "KIT058", "Nuevo", 1000m, 1));
        var settings = new AlegraOptions { MaxImagesPerRun = 1 };
        AlegraItem[] items = [Item("701", "KIT001", "Viejo", 1000m, 1), Item("702", "KIT058", "Nuevo", 1000m, 1)];

        var first = await SyncAsync(settings, items);
        var second = await SyncAsync(settings, items);

        Assert.Equal((0, 1), (first.ImagesImported, second.ImagesImported));
        Assert.Single(await ImagesAsync("KIT001"));
        Assert.Equal(new[] { "https://alegra.test/rota.png", "https://alegra.test/bien.png" }, fakeDownloader.Requested);
    }

    // ----- Motivo de cada producto sin imagen -----

    [Fact]
    public async Task ReportsADownloadErrorWithItsHttpStatus()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/a.png")];
        fakeDownloader.Respond = _ => throw new AlegraImageDownloadException("Alegra no entregó la foto (HTTP 500).");

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal(1, result.ProductsWithoutImage);
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011"
            && issue.Message == "Sin imagen principal: error al descargar la foto de Alegra: Alegra no entregó la foto (HTTP 500).");
    }

    [Fact]
    public async Task ReportsABlobUploadError()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/a.png")];
        FailStorage = true;

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((0, 1), (result.ImagesImported, result.ProductsWithoutImage));
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011"
            && issue.Message == "Sin imagen principal: error al subir la foto al almacenamiento.");
        Assert.Empty(await ImagesAsync("ACO011"));
    }

    [Fact]
    public async Task ReportsEachProductLeftForTheNextRun()
    {
        DetailImages["701"] = () => [Photo("https://alegra.test/1.png")];
        DetailImages["702"] = () => [Photo("https://alegra.test/2.png")];

        var result = await SyncAsync(new AlegraOptions { MaxImagesPerRun = 1 },
            Item("701", "KIT001", "Uno", 1000m, 1),
            Item("702", "KIT002", "Dos", 1000m, 1));

        Assert.Equal(1, result.ProductsWithoutImage);
        Assert.Contains(result.Issues, issue => issue.Reference == "KIT001" && issue.Message.Contains("pendiente para la próxima actualización"));
    }

    // ----- Origen de la imagen y reemplazo -----

    [Fact]
    public async Task SavesThePhotoAsComingFromAlegraWithItsId()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/fav.png?firma=abc", favorite: true, id: "77")];

        await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        var image = Assert.Single(await ImagesAsync("ACO011"));
        Assert.Equal(("ALEGRA", "77"), (image.Source, image.SourceReference));
    }

    [Fact]
    public async Task APhotoWithoutIdIsImportedButNeverComparedByUrl()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/fav.png?Expires=1&Signature=a")];
        await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));
        Assert.Null(Assert.Single(await ImagesAsync("ACO011")).SourceReference);
        fakeDownloader.Requested.Clear();

        // Otra URL (otra firma u otra foto): sin id no se puede saber, asi que no se toca.
        DetailImages["501"] = () => [Photo("https://alegra.test/otra.png?Expires=2&Signature=b")];
        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal(0, result.ImagesReplaced);
        Assert.Empty(fakeDownloader.Requested);
        Assert.Single(await ImagesAsync("ACO011"));
    }

    [Fact]
    public async Task ReplacesTheAlegraPhotoWhenItChangedInAlegraAndDeletesTheOldBlob()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/vieja.png", id: "1")];
        await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));
        var old = Assert.Single(await ImagesAsync("ACO011"));

        DetailImages["501"] = () => [Photo("https://alegra.test/nueva.png", id: "2")];
        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((1, 0), (result.ImagesReplaced, result.ImagesImported));
        var image = Assert.Single(await ImagesAsync("ACO011"));
        Assert.True(image.IsMain);
        Assert.Equal(("ALEGRA", "2"), (image.Source, image.SourceReference));
        Assert.Equal(new[] { old.Url }, DeletedBlobs);
        Assert.NotNull((await linksDb.ProductLinks.AsNoTracking().SingleAsync()).ImageCheckedAt);
    }

    [Fact]
    public async Task KeepsTheAlegraPhotoWhenItDidNotChange()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        item.Images = [Photo("https://alegra.test/foto.png?firma=1", id: "1")];
        await SyncWithImagesAsync(item);
        fakeDownloader.Requested.Clear();

        // Mismo id con otra firma en la URL: es la misma foto.
        item.Images = [Photo("https://alegra.test/foto.png?firma=2", id: "1")];
        var result = await SyncWithImagesAsync(item);

        Assert.Equal((0, 0), (result.ImagesReplaced, result.ImagesImported));
        Assert.Empty(fakeDownloader.Requested);
        Assert.Empty(DeletedBlobs);
        Assert.Single(await ImagesAsync("ACO011"));
    }

    [Fact]
    public async Task KeepsTheAlegraPhotoWhenAlegraNoLongerHasOne()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/foto.png", id: "1")];
        await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        DetailImages["501"] = () => [];
        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal(0, result.ImagesReplaced);
        Assert.Single(await ImagesAsync("ACO011"));
        Assert.Empty(DeletedBlobs);
    }

    // ----- Alegra manda: fotos que no vinieron de Alegra -----

    /// <summary>Foto que no vino de Alegra (administrador o carga inicial); por defecto, general de ACO011.</summary>
    private async Task SeedManualImageAsync(string url, string? altText, bool isMain = true, int productId = 1, int? variantId = null)
    {
        db.ProductImages.Add(new ProductImage
        {
            ProductId = productId, ProductVariantId = variantId, Url = url, AltText = altText,
            IsMain = isMain, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task TheAlegraPhotoReplacesAManualImageAndDeletesIt()
    {
        await SeedManualImageAsync("https://blob.test/propia.png", "Labial rojo");
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        item.Images = [Photo("https://alegra.test/otra.png", id: "9")];

        var result = await SyncWithImagesAsync(item);

        Assert.Equal((1, 0), (result.ImagesReplaced, result.ImagesImported));
        var image = Assert.Single(await ImagesAsync("ACO011"));
        Assert.True(image.IsMain);
        Assert.Equal(("ALEGRA", "9", "Labial rojo"), (image.Source, image.SourceReference, image.AltText));
        Assert.Equal(new[] { "https://blob.test/propia.png" }, DeletedBlobs);
    }

    [Fact]
    public async Task Bri057ThePhotoOfThePreviousProductIsReplacedByTheAlegraOne()
    {
        // La foto de la carga inicial lleva el nombre de entonces; en Alegra la referencia ya es otro producto.
        await SeedManualImageAsync("https://blob.test/coconut.jpg", "LIP OIL COCONUT KISS BEAUTY");
        await SeedManualImageAsync("https://blob.test/coconut-2.jpg", "LIP OIL COCONUT KISS BEAUTY", isMain: false);
        DetailImages["501"] = () => [Photo("https://alegra.test/sweet-creamy.png", id: "5")];

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "LIP GLOSS SWEET CREAMY TRENDY", 20000m, 10));

        Assert.Equal(1, result.ImagesReplaced);
        var image = Assert.Single(await ImagesAsync("ACO011"));
        Assert.Equal(("ALEGRA", "LIP GLOSS SWEET CREAMY TRENDY"), (image.Source, image.AltText));
        Assert.Equal(new[] { "https://blob.test/coconut-2.jpg", "https://blob.test/coconut.jpg" }, DeletedBlobs.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Bri057WithoutAPhotoInAlegraThePhotoOfThePreviousProductIsRemoved()
    {
        await SeedManualImageAsync("https://blob.test/coconut.jpg", "LIP OIL COCONUT KISS BEAUTY");

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((1, 1), (result.ImagesRemoved, result.ProductsWithoutImage));
        Assert.Empty(await ImagesAsync("ACO011"));
        Assert.Equal(new[] { "https://blob.test/coconut.jpg" }, DeletedBlobs);
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011"
            && issue.Message == "Sin imagen principal: se quitó la foto de «LIP OIL COCONUT KISS BEAUTY», que era de otro producto, y en Alegra no tiene foto.");
    }

    [Fact]
    public async Task ARenameInAlegraRemovesTheOldPhotoInTheSameRun()
    {
        // La foto coincide con el nombre de la tienda, pero en Alegra el producto ya se llama distinto.
        await SeedManualImageAsync("https://blob.test/labial.png", "Labial rojo");

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Gloss cereza Trendy", 20000m, 10));

        Assert.Equal(1, result.ImagesRemoved);
        Assert.Empty(await ImagesAsync("ACO011"));
        Assert.Equal("Gloss cereza Trendy", (await LoadAsync("ACO011")).Name);
    }

    [Theory]
    [InlineData("LABIAL ROJO")]
    [InlineData(null)]
    public async Task KeepsAManualImageOfTheSameProductWhenAlegraHasNoPhoto(string? altText)
    {
        // Sin texto no se puede saber de que producto es: se conserva.
        await SeedManualImageAsync("https://blob.test/propia.png", altText);

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((0, 0), (result.ImagesReplaced, result.ImagesRemoved));
        Assert.Equal("https://blob.test/propia.png", Assert.Single(await ImagesAsync("ACO011")).Url);
        Assert.Empty(DeletedBlobs);
        Assert.NotNull((await linksDb.ProductLinks.AsNoTracking().SingleAsync()).ImageCheckedAt);
    }

    [Fact]
    public async Task KeepsTheManualImageWhenTheAlegraPhotoCannotBeDownloaded()
    {
        await SeedManualImageAsync("https://blob.test/coconut.jpg", "LIP OIL COCONUT KISS BEAUTY");
        DetailImages["501"] = () => [Photo("https://alegra.test/rota.png", id: "5")];
        fakeDownloader.Respond = _ => throw new AlegraImageDownloadException("Alegra no entregó la foto (HTTP 500).");

        var result = await SyncWithImagesAsync(Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal((0, 0), (result.ImagesReplaced, result.ImagesRemoved));
        Assert.Single(await ImagesAsync("ACO011"));
        Assert.Contains(result.Issues, issue => issue.Message.StartsWith("No se pudo traer la foto de Alegra para reemplazar la actual"));
    }

    [Fact]
    public async Task NeverTouchesShadePhotos()
    {
        var rosa = await db.ProductVariants.AsNoTracking().SingleAsync(variant => variant.Name == "Rosa");
        await SeedManualImageAsync("https://blob.test/rosa.png", "Otro producto", productId: 2, variantId: rosa.Id);
        await SeedManualImageAsync("https://blob.test/general.png", "Otro producto", productId: 2);

        // La general es de otro producto y Alegra no tiene foto: se quita; la del tono se queda.
        var result = await SyncWithImagesAsync(Item("502", "TON001", "Paleta de tonos", 1000m, 1));

        Assert.Equal(1, result.ImagesRemoved);
        Assert.Equal("https://blob.test/rosa.png", Assert.Single(await ImagesAsync("TON001")).Url);
        Assert.Equal(new[] { "https://blob.test/general.png" }, DeletedBlobs);
    }

    [Fact]
    public async Task PhotosOfAnotherProductGoBeforeTheOtherChecks()
    {
        await SyncAsync(Item("701", "KIT001", "Uno", 1000m, 1), Item("702", "KIT002", "Dos", 1000m, 1));
        var kit001 = await db.Products.SingleAsync(product => product.Reference == "KIT001");
        var kit002 = await db.Products.SingleAsync(product => product.Reference == "KIT002");
        db.ProductImages.AddRange(
            new ProductImage { ProductId = kit001.Id, Url = "https://blob.test/uno.png", AltText = "Uno", IsMain = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt },
            new ProductImage { ProductId = kit002.Id, Url = "https://blob.test/viejo.png", AltText = "Producto anterior", IsMain = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await SyncAsync(new AlegraOptions { MaxImagesPerRun = 1 }, Item("701", "KIT001", "Uno", 1000m, 1), Item("702", "KIT002", "Dos", 1000m, 1));

        Assert.Equal(1, result.ImagesRemoved);
        Assert.Empty(await ImagesAsync("KIT002"));
        Assert.Single(await ImagesAsync("KIT001"));
    }

    [Fact]
    public async Task APhotoOfAnotherProductLeftForTheNextRunIsReported()
    {
        await SeedManualImageAsync("https://blob.test/coconut.jpg", "LIP OIL COCONUT KISS BEAUTY");

        var result = await SyncAsync(new AlegraOptions { MaxImagesPerRun = 0 }, Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Single(await ImagesAsync("ACO011"));
        Assert.Contains(result.Issues, issue => issue.Reference == "ACO011"
            && issue.Message == "La foto parece de otro producto («LIP OIL COCONUT KISS BEAUTY»): se revisará en la próxima actualización (cupo de fotos por corrida).");
    }

    [Fact]
    public async Task PhotoChecksRotateStartingWithTheOldestChecked()
    {
        DetailImages["701"] = () => [Photo("https://alegra.test/1.png", id: "1")];
        DetailImages["702"] = () => [Photo("https://alegra.test/2.png", id: "2")];
        AlegraItem[] items = [Item("701", "KIT001", "Uno", 1000m, 1), Item("702", "KIT002", "Dos", 1000m, 1)];
        await SyncWithImagesAsync(items);
        var settings = new AlegraOptions { MaxImagesPerRun = 1 };

        await SyncAsync(settings, items);
        var afterFirst = await linksDb.ProductLinks.AsNoTracking().ToDictionaryAsync(link => link.AlegraItemId, link => link.ImageCheckedAt);
        await SyncAsync(settings, items);
        var afterSecond = await linksDb.ProductLinks.AsNoTracking().ToDictionaryAsync(link => link.AlegraItemId, link => link.ImageCheckedAt);

        // Una revision por corrida: cada corrida le toca a un producto distinto.
        Assert.Single(afterFirst.Values, checkedAt => checkedAt is not null);
        Assert.All(afterSecond.Values, checkedAt => Assert.NotNull(checkedAt));
    }

    [Fact]
    public async Task AnEmptyPhotoListInTheListingIsCheckedAgainstTheDetail()
    {
        var item = Item("501", "ACO011", "Labial rojo", 20000m, 10);
        item.Images = [];
        DetailImages["501"] = () => [Photo("https://alegra.test/detalle.png")];

        var result = await SyncWithImagesAsync(item);

        Assert.Equal(1, result.ImagesImported);
        Assert.Single(await ImagesAsync("ACO011"));
    }

    [Fact]
    public async Task StopsStartingPhotosWhenTheRunIsOutOfTime()
    {
        DetailImages["501"] = () => [Photo("https://alegra.test/a.png")];

        var result = await SyncAsync(new AlegraOptions { ImageTimeLimitSeconds = 0 }, Item("501", "ACO011", "Labial rojo", 20000m, 10));

        Assert.Equal(0, result.ImagesImported);
        Assert.Empty(fakeDownloader.Requested);
        Assert.Contains(result.Issues, issue => issue.Message.StartsWith("1 producto sin imagen quedó pendiente"));
    }

    [Fact]
    public void ReadsAlegraPhotos()
    {
        const string json = """
            [
              { "id": 1, "images": [ { "id": 9, "url": "https://a/1.png", "favorite": "yes" }, { "url": "https://a/2.png" } ] },
              { "id": 2, "images": { "url": "https://a/3.png", "favorite": true } },
              { "id": 3 }
            ]
            """;

        var items = JsonSerializer.Deserialize<List<AlegraItem>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(("https://a/1.png", true, false), (items[0].Images![0].Url, items[0].Images![0].Favorite, items[0].Images![1].Favorite));
        Assert.True(Assert.Single(items[1].Images!).Favorite);
        Assert.Null(items[2].Images);
    }

    [Fact]
    public async Task DownloaderSendsNoCredentialsAndLimitsTheSize()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[100]) });
        var downloader = new AlegraImageDownloader(new HttpClient(handler));

        await using var content = await downloader.DownloadAsync("https://fotos.test/a.png", 100, default);
        var tooBig = await Assert.ThrowsAsync<AlegraImageDownloadException>(() => downloader.DownloadAsync("https://fotos.test/a.png", 99, default));

        Assert.Equal(100, content.Length);
        Assert.Contains("pesa más", tooBig.Message);
        Assert.All(handler.Requests, request => Assert.Null(request.Headers.Authorization));
    }

    [Fact]
    public async Task DownloaderMarksForbiddenUrlsAsExpired()
    {
        var downloader = new AlegraImageDownloader(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))));

        var exception = await Assert.ThrowsAsync<AlegraImageDownloadException>(() => downloader.DownloadAsync("https://fotos.test/a.png", 100, default));

        Assert.True(exception.Expired);
    }

    // ----- Concurrencia y cliente HTTP -----

    [Fact]
    public async Task DoesNotRunTwoUpdatesAtTheSameTime()
    {
        var syncLock = new AlegraSyncLock();
        await syncLock.Semaphore.WaitAsync();

        await Assert.ThrowsAsync<AlegraSyncInProgressException>(() => Service(new AlegraOptions(), syncLock).SyncAsync(default));
    }

    [Fact]
    public void ReadsTheShapesAlegraUsesForIdsReferencesAndAmounts()
    {
        const string json = """
            [
              { "id": 15, "name": "Labial", "reference": { "reference": "ACO011" }, "status": "active",
                "price": [ { "idPriceList": 1, "price": "25000.50" } ], "inventory": { "availableQuantity": 3.0 } },
              { "id": "16", "name": "Servicio", "reference": "SRV001", "status": "inactive",
                "price": [ { "idPriceList": "1", "price": 1000 } ] }
            ]
            """;

        var items = JsonSerializer.Deserialize<List<AlegraItem>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(("15", "ACO011", true, "1", 25000.50m, 3m), (items[0].Id, items[0].Reference, items[0].IsActive, items[0].Price[0].IdPriceList, items[0].Price[0].Price, items[0].Inventory!.AvailableQuantity));
        Assert.Equal(("16", "SRV001", false), (items[1].Id, items[1].Reference, items[1].IsActive));
        Assert.Null(items[1].Inventory);
    }

    [Fact]
    public async Task ClientReadsEveryPageWithBasicAuthentication()
    {
        var handler = new StubHandler(request =>
        {
            var start = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["start"]!);
            var count = start == 0 ? 2 : 1;
            var page = Enumerable.Range(start, count).Select(index => new { id = index, reference = "REF" + index.ToString("000") });
            return Json(HttpStatusCode.OK, page);
        });

        var items = await Client(handler, pageSize: 2).GetItemsAsync(default);

        Assert.Equal(new[] { "REF000", "REF001", "REF002" }, items.Select(item => item.Reference));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("Basic", handler.Requests[0].Headers.Authorization?.Scheme);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "credenciales")]
    [InlineData(HttpStatusCode.TooManyRequests, "limitó")]
    [InlineData(HttpStatusCode.InternalServerError, "error (500)")]
    public async Task ClientTurnsAlegraErrorsIntoReadableMessages(HttpStatusCode status, string expected)
    {
        var client = Client(new StubHandler(_ => new HttpResponseMessage(status)), pageSize: 30);

        var exception = await Assert.ThrowsAsync<AlegraException>(() => client.GetItemsAsync(default));

        Assert.Contains(expected, exception.Message);
    }

    // ----- Utilidades -----

    private static AlegraItem Item(string? id, string? reference, string? name, decimal price, int quantity, string? description = null, string status = "active") => new()
    {
        Id = id,
        Reference = reference,
        Name = name,
        Description = description,
        Status = status,
        Price = [new AlegraItemPrice { IdPriceList = "1", Price = price }],
        Inventory = new AlegraItemInventory { AvailableQuantity = quantity }
    };

    // Las pruebas de datos no miran fotos; las de fotos las activan de forma explicita.
    private Task<AlegraProductSyncResult> SyncAsync(params AlegraItem[] items) => SyncAsync(new AlegraOptions { ImportImages = false }, items);

    private Task<AlegraProductSyncResult> SyncWithImagesAsync(params AlegraItem[] items) => SyncAsync(new AlegraOptions(), items);

    private static AlegraItemImage Photo(string url, bool favorite = false, string? id = null) => new() { Id = id, Url = url, Favorite = favorite };

    private Task<List<ProductImage>> ImagesAsync(string reference) =>
        db.ProductImages.AsNoTracking().Where(image => image.Product!.Reference == reference).ToListAsync();

    /// <summary>Descarga simulada: PNG valido salvo que la prueba diga otra cosa.</summary>
    private sealed class FakeDownloader : IAlegraImageDownloader
    {
        public List<string> Requested { get; } = [];

        public Func<string, byte[]> Respond { get; set; } = _ => PngBytes;

        public Task<MemoryStream> DownloadAsync(string url, long maxBytes, CancellationToken cancellationToken)
        {
            Requested.Add(url);
            return Task.FromResult(new MemoryStream(Respond(url)));
        }
    }

    private async Task<AlegraProductSyncResult> SyncAsync(AlegraOptions options, params AlegraItem[] items)
    {
        var result = await Service(options, new AlegraSyncLock(), items).SyncAsync(default);
        // Cada corrida es una peticion distinta: sin entidades en memoria de la anterior.
        db.ChangeTracker.Clear();
        linksDb.ChangeTracker.Clear();
        return result;
    }

    private AlegraProductSyncService Service(AlegraOptions options, AlegraSyncLock syncLock, params AlegraItem[] items)
    {
        var alegra = new Mock<IAlegraClient>();
        alegra.Setup(client => client.GetItemsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(items);
        alegra.Setup(client => client.GetItemWithImagesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string id, CancellationToken _) => Task.FromResult<AlegraItem?>(DetailImages.TryGetValue(id, out var images)
                ? new AlegraItem { Id = id, Images = images() }
                : new AlegraItem { Id = id, Images = [] }));
        AlegraMock = alegra;

        var storage = new Mock<IFileStorage>();
        storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, Stream _, string _, CancellationToken _) =>
            {
                if (FailStorage) throw new IOException("blob caído");
                SavedBlobs.Add(path);
                return Task.FromResult("https://blob.test/product-images/" + path);
            });
        storage.Setup(s => s.DeleteByUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string url, CancellationToken _) =>
            {
                DeletedBlobs.Add(url);
                return Task.CompletedTask;
            });

        // El servicio real, observado para saber cuantas veces se carga el detalle.
        var real = new ProductService(new ProductRepository(db), new BrandRepository(db), new CategoryRepository(db), new PriceTypeRepository(db), storage.Object);
        products = new Mock<IProductService>();
        products.Setup(s => s.GetAllAsync(It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<bool?>(), It.IsAny<bool?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((int? b, int? c, bool? a, bool? h, string? s, CancellationToken t) => real.GetAllAsync(b, c, a, h, s, t));
        products.Setup(s => s.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken t) => real.GetByIdAsync(id, t));
        products.Setup(s => s.UpdateAsync(It.IsAny<int>(), It.IsAny<UpdateProductRequest>(), It.IsAny<CancellationToken>()))
            .Returns((int id, UpdateProductRequest r, CancellationToken t) => real.UpdateAsync(id, r, t));
        products.Setup(s => s.SetPricesAsync(It.IsAny<int>(), It.IsAny<SetProductPricesRequest>(), It.IsAny<CancellationToken>()))
            .Returns((int id, SetProductPricesRequest r, CancellationToken t) => real.SetPricesAsync(id, r, t));
        products.Setup(s => s.AdjustInventoryAsync(It.IsAny<int>(), It.IsAny<AdjustInventoryRequest>(), It.IsAny<CancellationToken>()))
            .Returns((int id, AdjustInventoryRequest r, CancellationToken t) => real.AdjustInventoryAsync(id, r, t));
        products.Setup(s => s.CreateAsync(It.IsAny<CreateProductRequest>(), It.IsAny<CancellationToken>()))
            .Returns((CreateProductRequest r, CancellationToken t) => real.CreateAsync(r, t));
        products.Setup(s => s.UploadImageAsync(It.IsAny<int>(), It.IsAny<ProductImageUpload>(), It.IsAny<CancellationToken>()))
            .Returns((int id, ProductImageUpload u, CancellationToken t) => real.UploadImageAsync(id, u, t));
        products.Setup(s => s.DeleteImageAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken t) => real.DeleteImageAsync(id, t));
        products.Setup(s => s.GetImagesAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken t) => real.GetImagesAsync(id, t));

        return new AlegraProductSyncService(
            alegra.Object,
            products.Object,
            new PriceTypeService(new PriceTypeRepository(db)),
            new BrandService(new BrandRepository(db), Mock.Of<IFileStorageFactory>(), NullLogger<BrandService>.Instance),
            linksDb,
            syncLock,
            Downloader,
            imageMemory,
            Options.Create(options),
            NullLogger<AlegraProductSyncService>.Instance);
    }

    private async Task<(string AlegraItemId, int ProductId)> LinkAsync(int productId)
    {
        var link = await linksDb.ProductLinks.AsNoTracking().SingleAsync(item => item.ProductId == productId);
        return (link.AlegraItemId, link.ProductId);
    }

    private static AlegraClient Client(HttpMessageHandler handler, int pageSize)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://alegra.test/api/v1/") };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "dGVzdDp0b2tlbg==");

        return new AlegraClient(http, Options.Create(new AlegraOptions { PageSize = pageSize }), NullLogger<AlegraClient>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private async Task<Product> LoadAsync(string reference) =>
        await db.Products.AsNoTracking()
            .Include(product => product.Prices)
            .Include(product => product.Variants)
            .SingleAsync(product => product.Reference == reference);

    private static MagicBeautyDbContext CreateStoreDatabase()
    {
        var options = new DbContextOptionsBuilder<MagicBeautyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new MagicBeautyDbContext(options);
        db.Brands.AddRange(
            new Brand { Id = 1, Name = "Milagros" },
            new Brand { Id = 2, Name = "Trendy" },
            new Brand { Id = 3, Name = "Kiss Beauty" },
            new Brand { Id = 4, Name = "Hair" },
            new Brand { Id = 5, Name = "Magic Hair" },
            new Brand { Id = 6, Name = "Purpure", IsActive = false });
        db.PriceTypes.AddRange(
            new PriceType { Id = Retail, Code = "DETAL", Name = "Detal", IsDefault = true, IsActive = true },
            new PriceType { Id = Wholesale, Code = "MAYORISTA", Name = "Mayorista", IsActive = true });
        db.Products.AddRange(
            new Product
            {
                Id = 1, Reference = "ACO011", Name = "Labial rojo", BrandId = 1, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt,
                Prices =
                [
                    new ProductPrice { PriceTypeId = Retail, Amount = 20000m, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt },
                    new ProductPrice { PriceTypeId = Wholesale, Amount = 15000m, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }
                ],
                Variants = [new ProductVariant { Name = "DEFAULT", Quantity = 10, IsDefault = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }]
            },
            new Product
            {
                Id = 2, Reference = "TON001", Name = "Paleta de tonos", BrandId = 1, HasVariants = true, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt,
                Variants =
                [
                    new ProductVariant { Name = "Rosa", Quantity = 4, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt },
                    new ProductVariant { Name = "Coral", Quantity = 6, IsActive = true, CreatedAt = SeededAt, UpdatedAt = SeededAt }
                ]
            });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return db;
    }
}
