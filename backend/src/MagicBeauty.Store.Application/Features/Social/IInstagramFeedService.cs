using MagicBeauty.Store.Contracts.Social.Responses;

namespace MagicBeauty.Store.Application.Features.Social;

/// <summary>
/// Historias y reels de la cuenta de Instagram de la tienda. Lo implementa
/// infraestructura (habla con la Graph API de Meta y guarda el resultado en
/// memoria). Nunca falla por culpa de Meta: ante cualquier error devuelve listas vacías.
/// </summary>
public interface IInstagramFeedService
{
    Task<InstagramFeedDto> GetFeedAsync(CancellationToken cancellationToken);
}
