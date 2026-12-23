using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Injection;
using Jellyfin.Plugin.HomeMediaDirectLive.Stats;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>
/// Adds one extra media source to M3U Live TV channels: the channel's own stream URL, marked direct-playable.
/// It never opens, probes or fetches anything (RequiresOpening = false, SupportsProbing = false): the URL is only
/// used by the client after the user presses play.
/// </summary>
public class DirectSourceProvider : IMediaSourceProvider
{
    private readonly IHttpContextAccessor _http;
    private readonly PlaylistService _playlists;
    private readonly StatsStore _stats;
    private readonly ILogger<DirectSourceProvider> _logger;

    /// <summary>Initializes a new instance of the <see cref="DirectSourceProvider"/> class.</summary>
    /// <param name="http">HTTP context accessor.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="stats">Stats.</param>
    /// <param name="logger">Logger.</param>
    public DirectSourceProvider(IHttpContextAccessor http, PlaylistService playlists, StatsStore stats, ILogger<DirectSourceProvider> logger)
    {
        _http = http;
        _playlists = playlists;
        _stats = stats;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
    {
        IEnumerable<MediaSourceInfo> none = Array.Empty<MediaSourceInfo>();
        try
        {
            var config = Plugin.Instance?.Configuration;
            var context = _http.HttpContext;
            if (config is not { Enabled: true } || context == null || item is not LiveTvChannel channel
                || channel.ExternalId?.StartsWith("m3u_", StringComparison.OrdinalIgnoreCase) != true)
            {
                return Task.FromResult(none);
            }

            var entry = _playlists.Current().Find(channel.ExternalId);
            if (entry == null)
            {
                return Task.FromResult(none);
            }

            var request = RequestInfo.From(context, WebInjector.Registered);
            var fallbacks = config.StopAfterFallbacks > 0 && request.Client != null
                ? _stats.RecentFallbacks(DateTime.UtcNow, request.Client, channel.Id.ToString("N"))
                : 0;
            var result = OfferRules.Decide(config, request, entry, WebScript.Version, fallbacks);
            _logger.LogDebug("Home Media Direct Live: {Channel} for {Client}: {Result}", channel.Name, request.Client, result);
            if (result != OfferResult.Offered)
            {
                return Task.FromResult(none);
            }

            var rule = OfferRules.FindClient(config, request.Client)!;
            IEnumerable<MediaSourceInfo> one = new[] { DirectSourceBuilder.Build(entry, channel.Name, rule.AllowHeaderChannels) };
            return Task.FromResult(one);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Home Media Direct Live: could not build a direct source");
            return Task.FromResult(none);
        }
    }

    /// <inheritdoc />
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Direct sources are never opened by the server.");
}

/// <summary>Reads the request facts the rules need.</summary>
public static class RequestInfo
{
    /// <summary>Claim type Jellyfin puts the client name in.</summary>
    public const string ClientClaim = "Jellyfin-Client";

    /// <summary>Build from an HTTP context.</summary>
    /// <param name="context">Context.</param>
    /// <param name="webInjectionActive">Whether the web script is injected.</param>
    /// <returns>Request info.</returns>
    public static OfferRequest From(HttpContext context, bool webInjectionActive)
    {
        var headers = context.Request.Headers;
        var client = context.User.FindFirst(ClientClaim)?.Value;
        var ready = headers[OfferRules.ReadyHeaderName].FirstOrDefault();
        var fallback = !string.IsNullOrEmpty(headers[OfferRules.FallbackHeaderName].FirstOrDefault());
        return new OfferRequest(client, ready, fallback, IsHttps(context.Request.Scheme, headers["X-Forwarded-Proto"].FirstOrDefault()), webInjectionActive);
    }

    /// <summary>Whether the page is served over https (directly or behind a proxy such as Caddy).</summary>
    /// <param name="scheme">Request scheme.</param>
    /// <param name="forwardedProto">X-Forwarded-Proto value (may be a list).</param>
    /// <returns>True if https.</returns>
    public static bool IsHttps(string? scheme, string? forwardedProto) =>
        string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)
        || (forwardedProto ?? string.Empty).Split(',').Any(p => string.Equals(p.Trim(), "https", StringComparison.OrdinalIgnoreCase));
}
