using Jellyfin.Plugin.HomeMediaDirectLive.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>Home Media Direct Live. Unofficial, not affiliated with the Jellyfin project.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Plugin id.</summary>
    public static readonly Guid PluginId = Guid.Parse("ec7108a9-af5c-4e62-8b07-19a0a3ab6096");

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Paths.</param>
    /// <param name="xmlSerializer">Serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>Gets the instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Home Media Direct Live";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description => "Starts Live TV channels faster by letting apps play the channel's own stream, with automatic fallback to normal Jellyfin playback. Unofficial, not affiliated with the Jellyfin project.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages() => new[]
    {
        new PluginPageInfo { Name = "HomeMediaDirectLive", DisplayName = "Direct Live", EmbeddedResourcePath = GetType().Namespace + ".Web.configPage.html", EnableInMainMenu = true, MenuSection = "server", MenuIcon = "live_tv" },
    };
}
