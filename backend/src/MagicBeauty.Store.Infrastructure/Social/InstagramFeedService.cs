using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using MagicBeauty.Store.Application.Features.Social;
using MagicBeauty.Store.Contracts.Social.Responses;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MagicBeauty.Store.Infrastructure.Social;

/// <summary>
/// Lee historias y reels de la Graph API de Meta (el token viaja en el encabezado
/// Authorization, lo configura <see cref="DependencyInjection"/>). Sin tareas en
/// segundo plano: Meta solo se consulta cuando expira la caché y alguien pide el
/// feed. Las URL de la CDN de Meta son temporales y no se guardan en la base.
/// </summary>
public sealed partial class InstagramFeedService(
    HttpClient httpClient,
    IMemoryCache cache,
    IOptions<InstagramOptions> options,
    TimeProvider timeProvider,
    ILogger<InstagramFeedService> logger) : IInstagramFeedService
{
    internal const string StoriesCacheKey = "instagram:stories";
    internal const string ReelsCacheKey = "instagram:reels";

    private const string StoryFields = "id,media_type,media_url,thumbnail_url,permalink,timestamp";
    private const string MediaFields = "id,media_type,media_product_type,media_url,thumbnail_url,permalink,caption,timestamp";

    /// <summary>Al expirar la caché, una sola petición va a Meta; las demás esperan su resultado.</summary>
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    private InstagramOptions Settings => options.Value;

    public async Task<InstagramFeedDto> GetFeedAsync(CancellationToken cancellationToken)
    {
        var stories = await GetCachedAsync(
            StoriesCacheKey, TimeSpan.FromMinutes(Settings.StoriesCacheMinutes), LoadStoriesAsync, cancellationToken);
        var reels = await GetCachedAsync(
            ReelsCacheKey, TimeSpan.FromMinutes(Settings.ReelsCacheMinutes), LoadReelsAsync, cancellationToken);

        return new InstagramFeedDto
        {
            Username = Settings.Username,
            ProfileUrl = Settings.ProfileUrl,
            // Historias: se vuelven a filtrar por si alguna venció mientras estaba en caché.
            Stories = stories.Where(IsCurrent).ToList(),
            Reels = [.. reels]
        };
    }

    /// <summary>Lo guardado si sigue vigente; si no, lo pide a Meta. Null = Meta falló (se guarda vacío poco tiempo).</summary>
    private async Task<IReadOnlyList<T>> GetCachedAsync<T>(
        string key,
        TimeSpan duration,
        Func<CancellationToken, Task<IReadOnlyList<T>?>> load,
        CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(key, out IReadOnlyList<T>? cached) && cached is not null)
        {
            return cached;
        }

        await RefreshLock.WaitAsync(cancellationToken);

        try
        {
            if (cache.TryGetValue(key, out cached) && cached is not null)
            {
                return cached;
            }

            var loaded = await load(cancellationToken);
            var value = loaded ?? [];
            var lifetime = loaded is null ? TimeSpan.FromMinutes(Settings.FailureCacheMinutes) : duration;

            cache.Set(key, value, lifetime);

            return value;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private async Task<IReadOnlyList<InstagramStoryDto>?> LoadStoriesAsync(CancellationToken cancellationToken)
    {
        var page = await FetchAsync("historias", $"{Uri.EscapeDataString(Settings.UserId)}/stories?fields={StoryFields}&limit=25", cancellationToken);

        return page?.Data?
            .Select(ToStory)
            .OfType<InstagramStoryDto>()
            .Where(IsCurrent)
            .OrderBy(story => story.Timestamp)
            .ToList();
    }

    private async Task<IReadOnlyList<InstagramReelDto>?> LoadReelsAsync(CancellationToken cancellationToken)
    {
        var page = await FetchAsync("reels", $"{Uri.EscapeDataString(Settings.UserId)}/media?fields={MediaFields}&limit=25", cancellationToken);

        return page?.Data?
            .Where(item => string.Equals(item.MediaProductType, "REELS", StringComparison.OrdinalIgnoreCase))
            .Select(ToReel)
            .OfType<InstagramReelDto>()
            .OrderByDescending(reel => reel.Timestamp ?? DateTimeOffset.MinValue)
            .Take(Math.Max(0, Settings.ReelsLimit))
            .ToList();
    }

    /// <summary>
    /// Una página de la Graph API, o null si Meta no respondió bien. Los registros
    /// nombran solo la sección: el token va en el encabezado y nunca se escribe.
    /// </summary>
    private async Task<GraphPage?> FetchAsync(string section, string relativeUrl, CancellationToken cancellationToken)
    {
        if (!Settings.IsConfigured)
        {
            // El aviso visible sale una vez al iniciar (WarnIfInstagramUnconfigured); aquí solo en Debug.
            logger.LogDebug("Instagram no está configurado; las {Section} quedan vacías.", section);
            return null;
        }

        try
        {
            using var response = await httpClient.GetAsync(relativeUrl, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorAsync(response, cancellationToken);
                logger.LogError(
                    "Meta respondió {StatusCode} al pedir las {Section} de Instagram. Código {ErrorCode} ({ErrorType}): {ErrorMessage}",
                    (int)response.StatusCode, section, error?.Code, error?.Type, error?.Message);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<GraphPage>(JsonOptions, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // La visitante cerró la página: no es un fallo de Meta y no se guarda nada.
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            logger.LogError("No se pudieron leer las {Section} de Instagram: {ErrorKind} {ErrorMessage}",
                section, exception.GetType().Name, exception.Message);
            return null;
        }
    }

    private static async Task<GraphError?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<GraphErrorBody>(JsonOptions, cancellationToken);
            return body?.Error;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private InstagramStoryDto? ToStory(GraphMedia item)
    {
        var timestamp = ParseTimestamp(item.Timestamp);

        if (string.IsNullOrWhiteSpace(item.Id) || timestamp is null)
        {
            return null;
        }

        return new InstagramStoryDto
        {
            Id = item.Id,
            MediaType = item.MediaType ?? "IMAGE",
            MediaUrl = NullIfEmpty(item.MediaUrl),
            ThumbnailUrl = NullIfEmpty(item.ThumbnailUrl),
            Permalink = item.Permalink ?? Settings.ProfileUrl,
            Timestamp = timestamp.Value
        };
    }

    private InstagramReelDto? ToReel(GraphMedia item)
    {
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            return null;
        }

        return new InstagramReelDto
        {
            Id = item.Id,
            MediaUrl = NullIfEmpty(item.MediaUrl),
            ThumbnailUrl = NullIfEmpty(item.ThumbnailUrl),
            Permalink = item.Permalink ?? Settings.ProfileUrl,
            Caption = NullIfEmpty(item.Caption),
            Timestamp = ParseTimestamp(item.Timestamp)
        };
    }

    /// <summary>Instagram borra las historias a las 24 h: las más viejas no se muestran.</summary>
    private bool IsCurrent(InstagramStoryDto story) =>
        timeProvider.GetUtcNow() - story.Timestamp <= TimeSpan.FromHours(24);

    /// <summary>Meta envía "2026-11-30T21:53:34+0000" (desfase sin dos puntos).</summary>
    internal static DateTimeOffset? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = CompactOffset().Replace(value.Trim(), "$1$2:$3");

        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex(@"([+-])(\d{2})(\d{2})$")]
    private static partial Regex CompactOffset();

    private sealed class GraphPage
    {
        public List<GraphMedia>? Data { get; set; }
    }

    private sealed class GraphMedia
    {
        public string? Id { get; set; }

        public string? MediaType { get; set; }

        public string? MediaProductType { get; set; }

        public string? MediaUrl { get; set; }

        public string? ThumbnailUrl { get; set; }

        public string? Permalink { get; set; }

        public string? Caption { get; set; }

        public string? Timestamp { get; set; }
    }

    private sealed class GraphErrorBody
    {
        public GraphError? Error { get; set; }
    }

    private sealed class GraphError
    {
        public string? Message { get; set; }

        public string? Type { get; set; }

        public int? Code { get; set; }
    }
}
