namespace MagicBeauty.Store.Integrations.Alegra.Sync;

/// <summary>Resumen de una actualizacion de productos desde Alegra.</summary>
public sealed class AlegraProductSyncResult
{
    /// <summary>Items leidos de Alegra.</summary>
    public int Total { get; set; }

    /// <summary>Productos nuevos, creados inactivos para que el administrador los revise.</summary>
    public int Created { get; set; }

    public int Updated { get; set; }

    public int Unchanged { get; set; }

    /// <summary>
    /// Productos existentes que se asociaron por primera vez a su item de Alegra (por
    /// referencia). Desde entonces se cruzan por el id de Alegra.
    /// </summary>
    public int Linked { get; set; }

    /// <summary>Items que no se pudieron llevar a la tienda (sin referencia, formato invalido...).</summary>
    public int Skipped { get; set; }

    public int Failed { get; set; }

    /// <summary>Productos sin imagen principal que recibieron la foto de Alegra.</summary>
    public int ImagesImported { get; set; }

    /// <summary>
    /// Imagenes principales cambiadas por la de Alegra: porque alli cambio la foto o porque
    /// la que habia no venia de Alegra (Alegra manda).
    /// </summary>
    public int ImagesReplaced { get; set; }

    /// <summary>
    /// Productos a los que se les quito la foto porque era de un producto anterior (su nombre
    /// ya no coincide con el de Alegra) y en Alegra no tienen foto.
    /// </summary>
    public int ImagesRemoved { get; set; }

    /// <summary>Productos cuya marca cambio segun el final de su nombre en Alegra.</summary>
    public int BrandsUpdated { get; set; }

    /// <summary>Productos que siguen sin imagen principal al terminar (el motivo va en <see cref="Issues"/>).</summary>
    public int ProductsWithoutImage { get; set; }

    /// <summary>Precios por cada tipo de precio mapeado a una lista de Alegra.</summary>
    public List<AlegraPriceStats> Prices { get; set; } = [];

    /// <summary>Productos a los que Alegra no les trae precio en alguna lista mapeada.</summary>
    public int ProductsMissingPrices { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime FinishedAt { get; set; }

    /// <summary>Detalle de lo omitido, lo fallido y los avisos, para mostrarlo al administrador.</summary>
    public List<AlegraSyncIssue> Issues { get; set; } = [];
}

/// <summary>Lo que paso con un tipo de precio de la tienda en la corrida.</summary>
public sealed class AlegraPriceStats
{
    public string PriceTypeCode { get; set; } = string.Empty;

    public string PriceTypeName { get; set; } = string.Empty;

    /// <summary>Id de la lista de Alegra que lo alimenta.</summary>
    public int PriceListId { get; set; }

    /// <summary>Precios existentes que cambiaron de valor (o se reactivaron).</summary>
    public int Updated { get; set; }

    /// <summary>Precios que el producto no tenia y se crearon (incluye productos nuevos).</summary>
    public int Created { get; set; }

    /// <summary>Productos sin precio en esta lista de Alegra: se conservo el de la tienda.</summary>
    public int Missing { get; set; }
}

public sealed class AlegraSyncIssue
{
    public const string Skipped = "skipped";
    public const string Error = "error";
    public const string Warning = "warning";

    public string Kind { get; set; } = Warning;

    public string? Reference { get; set; }

    public string? Name { get; set; }

    public string Message { get; set; } = string.Empty;
}
