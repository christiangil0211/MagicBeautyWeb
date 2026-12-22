namespace MagicBeauty.Store.Contracts.Social.Responses;

/// <summary>
/// Historias vigentes y reels recientes de la cuenta de Instagram de la tienda.
/// Si Meta no responde, las listas llegan vacías: la tienda oculta esas secciones.
/// </summary>
public sealed class InstagramFeedDto
{
    public string Username { get; set; } = string.Empty;

    public string ProfileUrl { get; set; } = string.Empty;

    /// <summary>De la más antigua a la más nueva, como las muestra Instagram (solo las últimas 24 h).</summary>
    public List<InstagramStoryDto> Stories { get; set; } = [];

    /// <summary>Del más nuevo al más antiguo.</summary>
    public List<InstagramReelDto> Reels { get; set; } = [];
}

/// <summary>
/// Una historia. <see cref="MediaUrl"/> es un enlace temporal de la CDN de Meta
/// (nulo si el contenido tiene derechos de autor) y <see cref="ThumbnailUrl"/>
/// suele faltar en las historias de video: la tienda resuelve ambos casos.
/// </summary>
public sealed class InstagramStoryDto
{
    public string Id { get; set; } = string.Empty;

    /// <summary>IMAGE o VIDEO.</summary>
    public string MediaType { get; set; } = string.Empty;

    public string? MediaUrl { get; set; }

    public string? ThumbnailUrl { get; set; }

    public string Permalink { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }
}

/// <summary>Un reel. Sin <see cref="MediaUrl"/>, la tienda abre el <see cref="Permalink"/>.</summary>
public sealed class InstagramReelDto
{
    public string Id { get; set; } = string.Empty;

    public string? MediaUrl { get; set; }

    public string? ThumbnailUrl { get; set; }

    public string Permalink { get; set; } = string.Empty;

    public string? Caption { get; set; }

    public DateTimeOffset? Timestamp { get; set; }
}
