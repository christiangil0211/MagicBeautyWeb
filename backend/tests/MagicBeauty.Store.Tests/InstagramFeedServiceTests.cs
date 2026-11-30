using System.Net;
using System.Text;
using System.Text.Json;

using MagicBeauty.Store.Api.Controllers;
using MagicBeauty.Store.Application.Features.Social;
using MagicBeauty.Store.Contracts.Social.Responses;
using MagicBeauty.Store.Infrastructure.Social;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

/// <summary>Historias y reels de Instagram leídos de la Graph API de Meta.</summary>
public sealed class InstagramFeedServiceTests : IDisposable
{
    private const string Token = "token-secreto-de-prueba";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 22, 0, 0, TimeSpan.Zero);

    private readonly MemoryCache cache = new(new MemoryCacheOptions());

    public void Dispose() => cache.Dispose();

    [Fact]
    public async Task Returns_stories_and_reels_with_the_token_only_in_the_authorization_header()
    {
        var handler = Meta(
            stories: [Story("s1", "IMAGE", "https://cdn.test/s1.jpg", Now.AddHours(-2))],
            media: [Media("r1", "VIDEO", "REELS", "https://cdn.test/r1.mp4", Now.AddDays(-1), caption: "Nuevo labial\nsegunda línea")]);

        var feed = await Service(handler).GetFeedAsync(CancellationToken.None);

        Assert.Equal("magicbeautycosmeticscali", feed.Username);
        Assert.Equal("https://www.instagram.com/magicbeautycosmeticscali/", feed.ProfileUrl);

        var story = Assert.Single(feed.Stories);
        Assert.Equal("s1", story.Id);
        Assert.Equal("IMAGE", story.MediaType);
        Assert.Equal("https://cdn.test/s1.jpg", story.MediaUrl);
        Assert.Equal("https://www.instagram.com/stories/s1", story.Permalink);
        Assert.Equal(Now.AddHours(-2), story.Timestamp);

        var reel = Assert.Single(feed.Reels);
        Assert.Equal("r1", reel.Id);
        Assert.Equal("https://cdn.test/r1.mp4", reel.MediaUrl);
        Assert.Equal("Nuevo labial\nsegunda línea", reel.Caption);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            Assert.DoesNotContain(Token, request.RequestUri!.ToString());
        });
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsolutePath == "/v25.0/17841424957751361/stories");
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsolutePath == "/v25.0/17841424957751361/media");
    }

    [Fact]
    public async Task Keeps_items_without_media_url_with_null_media_and_thumbnail()
    {
        var handler = Meta(
            stories: [Story("s1", "VIDEO", mediaUrl: null, Now.AddHours(-1))],
            media: [Media("r1", "VIDEO", "REELS", mediaUrl: null, Now.AddDays(-1), thumbnailUrl: "https://cdn.test/r1.jpg")]);

        var feed = await Service(handler).GetFeedAsync(CancellationToken.None);

        var story = Assert.Single(feed.Stories);
        Assert.Null(story.MediaUrl);
        Assert.Null(story.ThumbnailUrl);
        Assert.Equal("VIDEO", story.MediaType);

        var reel = Assert.Single(feed.Reels);
        Assert.Null(reel.MediaUrl);
        Assert.Equal("https://cdn.test/r1.jpg", reel.ThumbnailUrl);
        Assert.Equal("https://www.instagram.com/stories/r1", reel.Permalink);
    }

    [Fact]
    public async Task Reels_are_only_reels_newest_first_up_to_the_limit()
    {
        var handler = Meta(
            stories: [],
            media:
            [
                Media("old-reel", "VIDEO", "REELS", "https://cdn.test/1.mp4", Now.AddDays(-10)),
                Media("post", "IMAGE", "FEED", "https://cdn.test/2.jpg", Now.AddDays(-1)),
                Media("carousel", "CAROUSEL_ALBUM", "FEED", "https://cdn.test/3.jpg", Now.AddDays(-2)),
                Media("new-reel", "VIDEO", "REELS", "https://cdn.test/4.mp4", Now.AddDays(-1)),
                Media("mid-reel", "VIDEO", "REELS", "https://cdn.test/5.mp4", Now.AddDays(-5))
            ]);

        var feed = await Service(handler, options => options.ReelsLimit = 2).GetFeedAsync(CancellationToken.None);

        Assert.Equal(["new-reel", "mid-reel"], feed.Reels.Select(reel => reel.Id));
    }

    [Fact]
    public async Task Stories_go_oldest_first_and_skip_those_older_than_24_hours()
    {
        var handler = Meta(
            stories:
            [
                Story("newest", "IMAGE", "https://cdn.test/a.jpg", Now.AddMinutes(-10)),
                Story("expired", "IMAGE", "https://cdn.test/b.jpg", Now.AddHours(-25)),
                Story("oldest", "VIDEO", "https://cdn.test/c.mp4", Now.AddHours(-23)),
                Story("middle", "IMAGE", "https://cdn.test/d.jpg", Now.AddHours(-5))
            ],
            media: []);

        var feed = await Service(handler).GetFeedAsync(CancellationToken.None);

        Assert.Equal(["oldest", "middle", "newest"], feed.Stories.Select(story => story.Id));
    }

    [Fact]
    public async Task Story_that_expires_while_cached_is_no_longer_returned()
    {
        var clock = new FixedTimeProvider(Now);
        var handler = Meta(stories: [Story("s1", "IMAGE", "https://cdn.test/s1.jpg", Now.AddHours(-23.9))], media: []);
        var service = Service(handler, clock: clock);

        Assert.Single((await service.GetFeedAsync(CancellationToken.None)).Stories);

        clock.Now = Now.AddMinutes(20);

        Assert.Empty((await service.GetFeedAsync(CancellationToken.None)).Stories);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Meta_error_returns_empty_lists_and_is_cached_briefly(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => Json(status, new { error = new { message = "Invalid OAuth access token.", type = "OAuthException", code = 190 } }));
        var service = Service(handler);

        var first = await service.GetFeedAsync(CancellationToken.None);
        var second = await service.GetFeedAsync(CancellationToken.None);

        Assert.Empty(first.Stories);
        Assert.Empty(first.Reels);
        Assert.Equal("magicbeautycosmeticscali", first.Username);
        Assert.Empty(second.Stories);
        // Un intento por sección; el segundo pedido sale de la caché sin volver a Meta.
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Network_failure_or_timeout_returns_empty_lists()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/stories")
            ? throw new HttpRequestException("No such host is known.")
            : throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."));

        var feed = await Service(handler).GetFeedAsync(CancellationToken.None);

        Assert.Empty(feed.Stories);
        Assert.Empty(feed.Reels);
    }

    [Fact]
    public async Task Invalid_json_returns_empty_lists()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>no es json</html>", Encoding.UTF8, "application/json")
        });

        var feed = await Service(handler).GetFeedAsync(CancellationToken.None);

        Assert.Empty(feed.Stories);
        Assert.Empty(feed.Reels);
    }

    [Fact]
    public async Task Second_request_is_served_from_cache()
    {
        var handler = Meta(
            stories: [Story("s1", "IMAGE", "https://cdn.test/s1.jpg", Now.AddHours(-1))],
            media: [Media("r1", "VIDEO", "REELS", "https://cdn.test/r1.mp4", Now.AddDays(-1))]);
        var service = Service(handler);

        await service.GetFeedAsync(CancellationToken.None);
        var cached = await service.GetFeedAsync(CancellationToken.None);

        Assert.Single(cached.Stories);
        Assert.Single(cached.Reels);
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(cache.TryGetValue(InstagramFeedService.StoriesCacheKey, out _));
        Assert.True(cache.TryGetValue(InstagramFeedService.ReelsCacheKey, out _));
    }

    [Fact]
    public async Task Without_token_it_does_not_call_meta()
    {
        var handler = Meta(stories: [], media: []);

        var feed = await Service(handler, options => options.AccessToken = "").GetFeedAsync(CancellationToken.None);

        Assert.Empty(feed.Stories);
        Assert.Empty(feed.Reels);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Cancelled_request_is_not_cached_as_a_failure()
    {
        var handler = new StubHandler(_ => throw new TaskCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler).GetFeedAsync(cancelled.Token));

        Assert.False(cache.TryGetValue(InstagramFeedService.StoriesCacheKey, out _));
    }

    [Theory]
    [InlineData("2026-11-30T21:53:34+0000", "2026-11-30T21:53:34+00:00")]
    [InlineData("2026-11-30T16:53:34-0500", "2026-11-30T21:53:34+00:00")]
    [InlineData("2026-11-30T21:53:34+00:00", "2026-11-30T21:53:34+00:00")]
    public void Parses_meta_timestamps(string value, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected), InstagramFeedService.ParseTimestamp(value));
    }

    [Fact]
    public void Parse_timestamp_returns_null_for_garbage()
    {
        Assert.Null(InstagramFeedService.ParseTimestamp("ayer"));
        Assert.Null(InstagramFeedService.ParseTimestamp(null));
    }

    [Fact]
    public async Task Endpoint_answers_ok_with_private_cache_header()
    {
        var feed = new InstagramFeedDto { Username = "magicbeautycosmeticscali" };
        var service = new Mock<IInstagramFeedService>();
        service.Setup(s => s.GetFeedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(feed);

        var controller = new SocialController(service.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetInstagram(CancellationToken.None);

        Assert.Same(feed, Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("private, max-age=300", controller.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    [InlineData(Token, 0)]
    public void Startup_warns_once_when_the_token_is_missing(string token, int expectedWarnings)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .Configure<InstagramOptions>(options =>
            {
                options.AccessToken = token;
                options.UserId = "17841424957751361";
            })
            .BuildServiceProvider();
        var logger = new CapturingLogger();

        MagicBeauty.Store.Infrastructure.DependencyInjection.WarnIfInstagramUnconfigured(services, logger);

        Assert.Equal(expectedWarnings, logger.Warnings.Count);
        Assert.All(logger.Warnings, message =>
        {
            Assert.Contains("Instagram:AccessToken", message);
            Assert.DoesNotContain(Token, message);
        });
    }

    private InstagramFeedService Service(
        StubHandler handler,
        Action<InstagramOptions>? configure = null,
        TimeProvider? clock = null)
    {
        var options = new InstagramOptions { AccessToken = Token, UserId = "17841424957751361" };
        configure?.Invoke(options);

        var http = new HttpClient(handler) { BaseAddress = new Uri("https://graph.facebook.com/v25.0/") };
        if (options.IsConfigured)
        {
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.AccessToken);
        }

        return new InstagramFeedService(
            http, cache, Options.Create(options), clock ?? new FixedTimeProvider(Now), NullLogger<InstagramFeedService>.Instance);
    }

    private static StubHandler Meta(object[] stories, object[] media) => new(request =>
        request.RequestUri!.AbsolutePath.EndsWith("/stories")
            ? Json(HttpStatusCode.OK, Page(stories))
            : Json(HttpStatusCode.OK, Page(media)));

    private static object Page(object[] data) => new
    {
        data,
        paging = new { cursors = new { before = "b", after = "a" } }
    };

    private static object Story(string id, string mediaType, string? mediaUrl, DateTimeOffset timestamp) => new Dictionary<string, object?>
    {
        ["id"] = id,
        ["media_type"] = mediaType,
        ["media_url"] = mediaUrl,
        ["permalink"] = $"https://www.instagram.com/stories/{id}",
        ["timestamp"] = MetaTimestamp(timestamp)
    };

    private static object Media(
        string id, string mediaType, string productType, string? mediaUrl, DateTimeOffset timestamp,
        string? thumbnailUrl = null, string? caption = null) => new Dictionary<string, object?>
    {
        ["id"] = id,
        ["media_type"] = mediaType,
        ["media_product_type"] = productType,
        ["media_url"] = mediaUrl,
        ["thumbnail_url"] = thumbnailUrl,
        ["permalink"] = $"https://www.instagram.com/stories/{id}",
        ["caption"] = caption,
        ["timestamp"] = MetaTimestamp(timestamp)
    };

    /// <summary>El formato real de Meta: "2026-11-30T21:53:34+0000".</summary>
    private static string MetaTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "+0000";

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
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
