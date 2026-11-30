using MagicBeauty.Store.Application.Features.Social;
using MagicBeauty.Store.Contracts.Social.Responses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MagicBeauty.Store.Api.Controllers;

/// <summary>
/// Redes sociales de la tienda (público, solo lectura). Siempre responde 200: si
/// Meta falla, historias y reels llegan vacíos y la tienda oculta esas secciones.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/social")]
public sealed class SocialController(IInstagramFeedService instagramFeed) : ControllerBase
{
    [HttpGet("instagram")]
    public async Task<ActionResult<InstagramFeedDto>> GetInstagram(CancellationToken cancellationToken)
    {
        var feed = await instagramFeed.GetFeedAsync(cancellationToken);

        // Cinco minutos en la caché del navegador. "private": la sesión es deslizante y
        // esta respuesta puede traer la cookie renovada; ningún intermediario debe guardarla.
        Response.Headers.CacheControl = "private, max-age=300";

        return Ok(feed);
    }
}
