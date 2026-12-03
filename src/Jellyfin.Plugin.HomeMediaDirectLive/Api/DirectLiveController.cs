using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Injection;
using Jellyfin.Plugin.HomeMediaDirectLive.Stats;
using MediaBrowser.Common.Api;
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
    private static readonly object WebLock = new();
    private static readonly Dictionary<string, (string Version, bool Active, DateTime At)> WebSeen = new(StringComparer.OrdinalIgnoreCase);

    private readonly StatsStore _stats;
    private readonly PlaylistService _playlists;
    private readonly ISessionManager _sessions;

    /// <summary>Initializes a new instance of the <see cref="DirectLiveController"/> class.</summary>
    /// <param name="stats">Stats.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="sessions">Sessions.</param>
    public DirectLiveController(StatsStore stats, PlaylistService playlists, ISessionManager sessions)
    {
        _stats = stats;
        _playlists = playlists;
        _sessions = sessions;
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
        return Content(enabled ? WebScript.Text() : "/* Home Media Direct Live is off */", "application/javascript");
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
        if (string.Equals(report.Result, "fallback", StringComparison.Ordinal) && !string.IsNullOrEmpty(report.ChannelId))
        {
            _stats.Fallback(DateTime.UtcNow, client, device, report.ChannelId, Trim(report.Reason, 80));
        }

        if (report.WebVersion != null)
        {
            lock (WebLock)
            {
                WebSeen[client] = (Trim(report.WebVersion, 40)!, report.Active, DateTime.UtcNow);
            }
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
            Latest = _stats.Latest(20).Select(e => new { e.At, e.Client, e.ChannelId, e.Kind, e.Reason }),
            ClientsSeen = _sessions.Sessions.Select(s => s.Client).Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c).ToList(),
        };
    }

    private static string? Trim(string? s, int max) => s == null ? null : (s.Length <= max ? s : s[..max]);
}
