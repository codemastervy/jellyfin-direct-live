using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Configuration;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>Why a channel was or wasn't offered for direct play.</summary>
public enum OfferResult
{
    /// <summary>Offered.</summary>
    Offered,

    /// <summary>Master switch off.</summary>
    PluginOff,

    /// <summary>The Home Media TV app / Jellyfin for Android TV: never offered.</summary>
    TvApp,

    /// <summary>Client not in the list, or switched off.</summary>
    ClientOff,

    /// <summary>A web-player client without the ready header of the current web script.</summary>
    WebScriptNotReady,

    /// <summary>The web script could not be injected on this server.</summary>
    WebInjectionUnavailable,

    /// <summary>The client asked for the normal path (fallback).</summary>
    Fallback,

    /// <summary>The page is https and the stream is http (mixed content).</summary>
    MixedContent,

    /// <summary>The channel needs its own headers and the client isn't allowed them.</summary>
    NeedsHeaders,

    /// <summary>The channel's group is excluded (or not included).</summary>
    GroupExcluded,

    /// <summary>The channel switched back too often in this app lately.</summary>
    KeepsFailing,

    /// <summary>Not an http(s) HLS or TS URL.</summary>
    UnsupportedUrl,
}

/// <summary>What the provider knows about one PlaybackInfo request.</summary>
/// <param name="Client">Client name from the caller's token (may be null).</param>
/// <param name="ReadyHeader">X-HMDL-Ready value, if sent.</param>
/// <param name="FallbackHeader">Whether X-HMDL-Fallback was sent.</param>
/// <param name="PageIsHttps">Whether the request came over https (scheme or X-Forwarded-Proto).</param>
/// <param name="WebInjectionActive">Whether the web script is being injected.</param>
public record OfferRequest(string? Client, string? ReadyHeader, bool FallbackHeader, bool PageIsHttps, bool WebInjectionActive);

/// <summary>Decides whether to add the direct source. Pure; unit-tested.</summary>
public static class OfferRules
{
    /// <summary>Request header the web script sends on every PlaybackInfo request once it is active.</summary>
    public const string ReadyHeaderName = "X-HMDL-Ready";

    /// <summary>Request header the web script sends when it wants the normal path.</summary>
    public const string FallbackHeaderName = "X-HMDL-Fallback";

    /// <summary>Client names that are never offered the source (the Home Media TV app has its own fast start).</summary>
    public static bool IsTvApp(string? client) =>
        client != null && client.StartsWith("Jellyfin for Android TV", StringComparison.OrdinalIgnoreCase);

    /// <summary>Decide.</summary>
    /// <param name="config">Settings.</param>
    /// <param name="request">Request.</param>
    /// <param name="entry">The channel's playlist entry.</param>
    /// <param name="webScriptVersion">Version of the web script this plugin serves.</param>
    /// <param name="recentFallbacks">How often this channel switched back in this app in the last 7 days.</param>
    /// <returns>Result.</returns>
    public static OfferResult Decide(PluginConfiguration config, OfferRequest request, M3uEntry entry, string webScriptVersion, int recentFallbacks = 0)
    {
        if (!config.Enabled)
        {
            return OfferResult.PluginOff;
        }

        if (IsTvApp(request.Client))
        {
            return OfferResult.TvApp;
        }

        var rule = FindClient(config, request.Client);
        if (rule == null || !rule.Enabled)
        {
            return OfferResult.ClientOff;
        }

        if (request.FallbackHeader)
        {
            return OfferResult.Fallback;
        }

        if (rule.WebPlayer)
        {
            if (!request.WebInjectionActive)
            {
                return OfferResult.WebInjectionUnavailable;
            }

            if (!string.Equals(request.ReadyHeader, webScriptVersion, StringComparison.Ordinal))
            {
                return OfferResult.WebScriptNotReady;
            }
        }

        if (ContainerOf(entry.Url) == null)
        {
            return OfferResult.UnsupportedUrl;
        }

        if (request.PageIsHttps && entry.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return OfferResult.MixedContent;
        }

        if (entry.NeedsHeaders && !rule.AllowHeaderChannels)
        {
            return OfferResult.NeedsHeaders;
        }

        if (!GroupAllowed(entry.Group, config.IncludeGroups, config.ExcludeGroups))
        {
            return OfferResult.GroupExcluded;
        }

        if (config.StopAfterFallbacks > 0 && recentFallbacks >= config.StopAfterFallbacks)
        {
            return OfferResult.KeepsFailing;
        }

        return OfferResult.Offered;
    }

    /// <summary>
    /// How many channels an app would be offered and why the others wouldn't, so the owner can check the settings
    /// without playing anything. Assumes the web script is ready.
    /// </summary>
    /// <param name="config">Settings.</param>
    /// <param name="rule">The app.</param>
    /// <param name="entries">Channels.</param>
    /// <param name="pageIsHttps">Whether the app reaches the server over https.</param>
    /// <param name="webInjectionActive">Whether the web script is being injected.</param>
    /// <param name="webScriptVersion">Version of the web script this plugin serves.</param>
    /// <returns>Counts per result.</returns>
    public static Dictionary<OfferResult, int> Coverage(PluginConfiguration config, ClientRule rule, IEnumerable<M3uEntry> entries, bool pageIsHttps, bool webInjectionActive, string webScriptVersion)
    {
        var request = new OfferRequest(rule.Name, webScriptVersion, false, pageIsHttps, webInjectionActive);
        return entries.GroupBy(e => Decide(config, request, e, webScriptVersion)).ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>The client rule for a client name (exact, case-insensitive).</summary>
    /// <param name="config">Settings.</param>
    /// <param name="client">Client name.</param>
    /// <returns>Rule or null.</returns>
    public static ClientRule? FindClient(PluginConfiguration config, string? client) =>
        string.IsNullOrWhiteSpace(client)
            ? null
            : config.Clients.FirstOrDefault(c => string.Equals(c.Name.Trim(), client.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Container for a stream URL: "m3u8" for HLS playlists, "ts" for MPEG-TS, null otherwise.</summary>
    /// <param name="url">URL.</param>
    /// <returns>Container or null.</returns>
    public static string? ContainerOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var path = uri.AbsolutePath;
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase))
        {
            return "m3u8";
        }

        return path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ? "ts" : null;
    }

    /// <summary>Whether a group passes the include/exclude lists (one name per line, case-insensitive).</summary>
    /// <param name="group">Group-title.</param>
    /// <param name="include">Include list (empty = all).</param>
    /// <param name="exclude">Exclude list.</param>
    /// <returns>True if allowed.</returns>
    public static bool GroupAllowed(string? group, string? include, string? exclude)
    {
        var g = (group ?? string.Empty).Trim();
        var inc = Lines(include);
        if (inc.Count > 0 && !inc.Contains(g))
        {
            return false;
        }

        return !Lines(exclude).Contains(g);
    }

    private static HashSet<string> Lines(string? text) =>
        (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
