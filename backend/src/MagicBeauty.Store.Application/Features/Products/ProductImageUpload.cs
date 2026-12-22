namespace MagicBeauty.Store.Application.Features.Products;

/// <summary>Archivo de imagen recibido por la capa web, ya sin tipos de ASP.NET Core.</summary>
/// <param name="Source">Origen de la imagen; null = subida manual.</param>
/// <param name="SourceReference">Identificador de la imagen en el origen externo.</param>
public sealed record ProductImageUpload(
    Stream Content,
    long Length,
    string? AltText,
    int? ProductVariantId,
    int DisplayOrder,
    bool IsMain,
    string? Source = null,
    string? SourceReference = null);
