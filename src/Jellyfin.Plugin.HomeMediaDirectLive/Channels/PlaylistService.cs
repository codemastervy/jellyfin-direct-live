using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Channels;

/// <summary>
/// Reads the M3U tuner playlists configured in Jellyfin, read-only. Only local files are read: a tuner whose
/// playlist is a URL is skipped (this plugin makes no network calls). Re-read only when a file changes.
/// </summary>
public class PlaylistService
{
    private readonly IConfigurationManager _config;
    private readonly ILogger<PlaylistService> _logger;
    private readonly object _lock = new();
    private string _stamp = string.Empty;
    private PlaylistIndex _index = PlaylistIndex.Empty;

    /// <summary>Initializes a new instance of the <see cref="PlaylistService"/> class.</summary>
    /// <param name="config">Configuration manager.</param>
    /// <param name="logger">Logger.</param>
    public PlaylistService(IConfigurationManager config, ILogger<PlaylistService> logger)
    {
        _config = config;
        _logger = logger;
    }

    /// <summary>Gets the tuner playlists that were skipped because they are URLs.</summary>
    public IReadOnlyList<string> SkippedUrlTuners { get; private set; } = Array.Empty<string>();

    /// <summary>The current index (re-reads changed files).</summary>
    /// <returns>Index.</returns>
    public PlaylistIndex Current()
    {
        try
        {
            var tuners = M3uTunerLocations();
            var files = tuners.Where(t => !IsUrl(t)).ToList();
            var stamp = string.Join('|', files.Select(f =>
            {
                var fi = new FileInfo(f);
                return fi.Exists ? $"{f}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}" : $"{f}:missing";
            }));

            lock (_lock)
            {
                if (stamp == _stamp)
                {
                    return _index;
                }

                var list = new List<(string, string)>();
                foreach (var f in files.Where(File.Exists))
                {
                    list.Add((f, File.ReadAllText(f)));
                }

                _index = PlaylistIndex.Build(list);
                _stamp = stamp;
                SkippedUrlTuners = tuners.Where(IsUrl).ToList();
                _logger.LogInformation("Home Media Direct Live: read {Count} channels from {Files} playlist file(s)", _index.Count, list.Count);
                return _index;
            }
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Home Media Direct Live: could not read the tuner playlists");
            return _index;
        }
    }

    private List<string> M3uTunerLocations()
    {
        var options = _config.GetConfiguration("livetv") as LiveTvOptions;
        return (options?.TunerHosts ?? Array.Empty<TunerHostInfo>())
            .Where(t => string.Equals(t.Type, "m3u", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(t.Url))
            .Select(t => t.Url)
            .ToList();
    }

    private static bool IsUrl(string location) =>
        location.Contains("://", StringComparison.Ordinal);
}
