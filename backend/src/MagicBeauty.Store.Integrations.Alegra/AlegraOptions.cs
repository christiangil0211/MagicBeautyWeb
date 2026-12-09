namespace MagicBeauty.Store.Integrations.Alegra;

/// <summary>
/// Configuracion de la seccion <c>Integrations:Alegra</c>. El correo y el token son
/// secretos: van en appsettings.{Ambiente}.json (no versionado) o en la
/// configuracion de Azure (<c>Integrations__Alegra__Token</c>).
/// </summary>
public sealed class AlegraOptions
{
    public const string SectionName = "Integrations:Alegra";

    /// <summary>Apagada por defecto: el boton del administrador no aparece.</summary>
    public bool Enabled { get; set; }

    public string BaseUrl { get; set; } = "https://api.alegra.com/api/v1/";

    /// <summary>Usuario de la API: el correo de la cuenta de Alegra.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Token de la API (Alegra › Configuración › Integraciones).</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Que lista de precios de Alegra (por su id) alimenta cada tipo de precio de la
    /// tienda (por su codigo), p. ej. 1 → RETAIL y el id de "Mayorista" → WHOLESALE. Un
    /// tipo de precio nuevo se agrega aqui, sin tocar codigo. Vacia = se usa la pareja
    /// antigua <see cref="PriceListId"/> / <see cref="PriceTypeCode"/>.
    /// </summary>
    public List<AlegraPriceListMapping> PriceLists { get; set; } = [];

    /// <summary>
    /// Configuracion antigua (una sola lista), solo si <see cref="PriceLists"/> esta vacia.
    /// </summary>
    public int PriceListId { get; set; } = 1;

    /// <summary>
    /// Configuracion antigua: tipo de precio que recibe <see cref="PriceListId"/>.
    /// Vacio = el tipo de precio predeterminado.
    /// </summary>
    public string? PriceTypeCode { get; set; }

    /// <summary>Alegra devuelve como maximo 30 items por pagina.</summary>
    public int PageSize { get; set; } = 30;

    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Trae la foto principal de Alegra a los productos que no tienen imagen principal.</summary>
    public bool ImportImages { get; set; } = true;

    /// <summary>
    /// Productos a los que se les busca foto por corrida. Acota la duracion de la peticion
    /// (App Service corta a los 230 s) y las consultas a Alegra; el resto sigue en la proxima.
    /// </summary>
    public int MaxImagesPerRun { get; set; } = 40;

    /// <summary>
    /// Segundos desde el inicio de la corrida despues de los cuales no se empiezan mas fotos
    /// (lo que falte sigue en la proxima). Deja margen antes del corte de 230 s de App Service.
    /// </summary>
    public int ImageTimeLimitSeconds { get; set; } = 150;

    /// <summary>Tiempo maximo para descargar una foto.</summary>
    public int ImageTimeoutSeconds { get; set; } = 30;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Token) && !string.IsNullOrWhiteSpace(BaseUrl);
}

/// <summary>Una lista de precios de Alegra y el tipo de precio de la tienda que la recibe.</summary>
public sealed class AlegraPriceListMapping
{
    /// <summary>Id de la lista en Alegra (Alegra › Inventario › Listas de precios).</summary>
    public int PriceListId { get; set; }

    /// <summary>Codigo del tipo de precio de la tienda (RETAIL, WHOLESALE...).</summary>
    public string PriceTypeCode { get; set; } = string.Empty;
}
