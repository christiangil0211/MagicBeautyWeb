namespace MagicBeauty.Store.Contracts.Products.Responses;

public sealed class ProductListItemDto
{
    public int Id { get; set; }

    public string Reference { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>NULL = sin marca.</summary>
    public int? BrandId { get; set; }

    public string BrandName { get; set; } = string.Empty;

    public bool HasVariants { get; set; }

    public bool IsActive { get; set; }

    /// <summary>Suma de las existencias de las variantes activas.</summary>
    public int TotalQuantity { get; set; }

    /// <summary>Importe del tipo de precio predeterminado. Null si todavia no se cargo.</summary>
    public decimal? DefaultPrice { get; set; }

    /// <summary>Importes activos por id de tipo de precio.</summary>
    public Dictionary<int, decimal> Prices { get; set; } = [];

    public string? MainImageUrl { get; set; }

    public int? MainImageId { get; set; }

    /// <summary>Origen de la imagen principal: "MANUAL" o el de una integracion.</summary>
    public string? MainImageSource { get; set; }

    /// <summary>Identificador de la imagen principal en su origen externo.</summary>
    public string? MainImageSourceReference { get; set; }

    /// <summary>
    /// Texto alternativo de la imagen principal. En las fotos cargadas en lote es el nombre
    /// que tenia el producto al subirlas: la sincronizacion con Alegra lo usa para notar que
    /// la foto quedo de un producto anterior.
    /// </summary>
    public string? MainImageAltText { get; set; }

    /// <summary>Nombres de las categorias asociadas, para la columna del listado.</summary>
    public List<string> Categories { get; set; } = [];

    /// <summary>
    /// Categorias asociadas con su id. Sirve para saber si el producto ya pertenece a una
    /// categoria concreta: un producto puede tener N categorias y los nombres pueden
    /// repetirse en ramas distintas del arbol.
    /// </summary>
    public List<ProductCategoryDto> CategoryLinks { get; set; } = [];
}
