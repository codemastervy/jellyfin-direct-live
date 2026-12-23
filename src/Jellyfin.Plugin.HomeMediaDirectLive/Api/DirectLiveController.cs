using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Injection;
using Jellyfin.Plugin.HomeMediaDirectLive.Stats;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Api;

/// <summary>What the web script reports.</summary>
public class WebReport
{
    /// <summary>Gets or sets the result: "fallback" or "active".</summary>
    [Required]
    public string Result { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel id (for fallbacks).</summary>
    public string? ChannelId { get; set; }

    /// <summary>Gets or sets the failure reason.</summary>
    public string? Reason { get; set; }

    /// <summary>Gets or sets the jellyfin-web version the script saw.</summary>
    public string? WebVersion { get; set; }

    /// <summary>Gets or sets a value indicating whether the script activated on this version.</summary>
    public bool Active { get; set; }
}

/// <summary>Plugin API.</summary>
[ApiController]
[Route("HomeMediaDirectLive")]
public class DirectLiveController : ControllerBase
{
    /// <summary>Most web players remembered for the settings page (the name comes from the app).</summary>
    private const int MaxWebSeen = 50;

    private static readonly object WebLock = new();
    private static readonly Dictionary<string, (string Version, bool Active, DateTime At)> WebSeen = new(StringComparer.OrdinalIgnoreCase);

    private readonly StatsStore _stats;
    private readonly PlaylistService _playlists;
    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _library;

    /// <summary>Initializes a new instance of the <see cref="DirectLiveController"/> class.</summary>
    /// <param name="stats">Stats.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="sessions">Sessions.</param>
    /// <param name="library">Library (channel names only).</param>
    public DirectLiveController(StatsStore stats, PlaylistService playlists, ISessionManager sessions, ILibraryManager library)
    {
        _stats = stats;
        _playlists = playlists;
        _sessions = sessions;
        _library = library;
    }

    /// <summary>The web script (loaded by jellyfin-web's index.html through File Transformation).</summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("web.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ContentResult WebJs()
    {
        Response.Headers.CacheControl = "no-cache";
        var config = Plugin.Instance?.Configuration;
        var enabled = config?.Enabled ?? false;
        // non-sensitive health line, so the owner can check the setup without signing in
        Response.Headers["X-HMDL-Status"] = $"on={enabled}; injected={WebInjector.Registered}; apps-on={config?.Clients.Count(c => c.Enabled) ?? 0}";
        return Content(enabled ? WebScript.Text(config!.FailuresResetAt) : "/* Home Media Direct Live is off */", "application/javascript");
    }

    /// <summary>Report from the web script (this server only).</summary>
    /// <param name="report">Report.</param>
    /// <returns>No content.</returns>
    [HttpPost("Report")]
    [Authorize]
    [Consumes(MediaTypeNames.Application.Json)]
    public ActionResult Report([FromBody] WebReport report)
    {
        var client = User.FindFirst(RequestInfo.ClientClaim)?.Value ?? "unknown";
        var device = User.FindFirst("Jellyfin-DeviceId")?.Value ?? string.Empty;
        if (string.Equals(report.Result, "fallback", StringComparison.Ordinal) && Guid.TryParse(report.ChannelId, out var channelId))
        {
            _stats.Fallback(DateTime.UtcNow, client, device, channelId.ToString("N"), Trim(report.Reason, 80));
        }

        if (report.WebVersion != null)
        {
            lock (WebLock)
            {
                if (WebSeen.Count >= MaxWebSeen && !WebSeen.ContainsKey(client))
                {
                    WebSeen.Remove(WebSeen.MinBy(w => w.Value.At).Key);
                }

                WebSeen[client] = (Trim(report.WebVersion, 40)!, report.Active, DateTime.UtcNow);
            }
        }

        return NoContent();
    }

    /// <summary>Forget all failures, so every channel gets another try in every app.</summary>
    /// <returns>No content.</returns>
    [HttpPost("ResetFailures")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult ResetFailures()
    {
        _stats.Clear();
        var plugin = Plugin.Instance;
        if (plugin != null)
        {
            plugin.Configuration.FailuresResetAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            plugin.SaveConfiguration();
        }

        return NoContent();
    }

    /// <summary>Status for the settings page.</summary>
    /// <returns>Status.</returns>
    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<object> Status()
    {
        var index = _playlists.Current();
        var now = DateTime.UtcNow;
        var config = Plugin.Instance?.Configuration;
        var https = RequestInfo.IsHttps(Request.Scheme, Request.Headers["X-Forwarded-Proto"].FirstOrDefault());
        List<object> web;
        lock (WebLock)
        {
            web = WebSeen.Select(w => (object)new { Client = w.Key, w.Value.Version, w.Value.Active, w.Value.At }).ToList();
        }

        return new
        {
            WebInjection = WebInjector.Registered,
            WebInjectionStatus = WebInjector.Status,
            WebScriptVersion = WebScript.Version,
            TestedWebVersions = WebScript.TestedWebVersions,
            WebSeen = web,
            Channels = index.Count,
            index.Groups,
            SkippedUrlTuners = _playlists.SkippedUrlTuners.Count,
            Totals = _stats.Totals(now),
            Latest = _stats.Latest(now, 20).Select(e => new { e.At, e.Client, e.ChannelId, Channel = ChannelName(e.ChannelId), e.Kind, e.Reason }),
            WorstChannels = _stats.WorstChannels(now, 10).Select(c => new { c.ChannelId, Channel = ChannelName(c.ChannelId), c.Direct, c.Fallback }),
            Coverage = (config?.Clients ?? new()).Where(c => c.Enabled).Select(c => new
            {
                Client = c.Name,
                Results = OfferRules.Coverage(config!, c, index.Entries, https, WebInjector.Registered, WebScript.Version)
                    .ToDictionary(r => r.Key.ToString(), r => r.Value),
            }),
            ClientsSeen = _sessions.Sessions.Select(s => s.Client).Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c).ToList(),
        };
    }

    private string? ChannelName(string channelId)
    {
        try
        {
            return Guid.TryParse(channelId, out var id) ? _library.GetItemById(id)?.Name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? Trim(string? s, int max) => s == null ? null : (s.Length <= max ? s : s[..max]);
}
