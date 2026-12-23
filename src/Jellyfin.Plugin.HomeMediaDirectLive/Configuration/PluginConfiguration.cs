using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Configuration;

/// <summary>One client app's switch.</summary>
public class ClientRule
{
    /// <summary>Gets or sets the client name exactly as Jellyfin shows it (Dashboard › Devices, "App").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether direct play is offered to this client.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the client plays with jellyfin-web (a browser or a web-wrapper app).
    /// Those clients only get the direct source when the plugin's web script is loaded and ready (X-HMDL-Ready).
    /// </summary>
    public bool WebPlayer { get; set; }

    /// <summary>Gets or sets a value indicating whether channels that need #EXTVLCOPT headers are offered too.</summary>
    public bool AllowHeaderChannels { get; set; }
}

/// <summary>Plugin settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether the plugin is on (master switch).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets the per-client switches. Empty until the admin adds the clients they use.</summary>
    public List<ClientRule> Clients { get; set; } = new();

    /// <summary>Gets or sets the playlist groups to include, one per line (empty = all).</summary>
    public string IncludeGroups { get; set; } = string.Empty;

    /// <summary>Gets or sets the playlist groups to exclude, one per line.</summary>
    public string ExcludeGroups { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets after how many switch-backs in 7 days a channel is no longer offered to that app (0 = never stop).
    /// </summary>
    public int StopAfterFallbacks { get; set; }

    /// <summary>
    /// Gets or sets when the owner last pressed "Try failed channels again" (Unix milliseconds). Browsers forget
    /// failures they remembered before this.
    /// </summary>
    public long FailuresResetAt { get; set; }
}
