using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>Builds the extra direct-play media source for a channel. Pure; unit-tested.</summary>
public static class DirectSourceBuilder
{
    /// <summary>Prefix of every media source id this plugin adds.</summary>
    public const string IdPrefix = "hmdl";

    /// <summary>
    /// Bitrate reported for the direct source. When a client can't direct play it, Jellyfin sorts sources by
    /// bitrate against the client's limit, so a very high value keeps it behind the normal tuner source.
    /// (Jellyfin skips bitrate limits for remote sources, so direct play itself is not affected.)
    /// </summary>
    public const int SortLastBitrate = int.MaxValue;

    /// <summary>Whether a media source id is one of ours.</summary>
    /// <param name="mediaSourceId">Id.</param>
    /// <returns>True if ours.</returns>
    public static bool IsOurs(string? mediaSourceId) =>
        mediaSourceId != null && mediaSourceId.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The source id for a channel URL.</summary>
    /// <param name="url">URL.</param>
    /// <returns>Id.</returns>
    public static string SourceId(string url) => IdPrefix + PlaylistIndex.JellyfinMd5(url)[..28];

    /// <summary>
    /// Stream info the source reports. Nothing is probed (that would contact the stream), so it states the usual
    /// IPTV HLS codecs, H.264 video and AAC audio. Jellyfin 12.4 refuses direct play when the video codec is unknown;
    /// if the real stream differs, the player fails and the client switches back to server playback.
    /// </summary>
    /// <returns>Streams.</returns>
    public static List<MediaStream> AssumedStreams() => new()
    {
        new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", IsDefault = true },
        new MediaStream { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", IsDefault = true, Channels = 2 },
    };

    /// <summary>
    /// Build the source. Container is "m3u8" (not "hls") because Jellyfin 12.4's StreamBuilder refuses direct play
    /// for the "hls" container; the web script adds an "m3u8" direct-play profile and shows it to the player as hls.
    /// </summary>
    /// <param name="entry">Playlist entry.</param>
    /// <param name="channelName">Channel name for the source name.</param>
    /// <param name="includeHeaders">Whether to pass the channel's #EXTVLCOPT headers.</param>
    /// <returns>Source.</returns>
    public static MediaSourceInfo Build(M3uEntry entry, string? channelName, bool includeHeaders)
    {
        var container = OfferRules.ContainerOf(entry.Url) ?? "m3u8";
        return new MediaSourceInfo
        {
            Id = SourceId(entry.Url),
            Name = (channelName ?? entry.Name) + " (direct)",
            Path = entry.Url,
            Protocol = MediaProtocol.Http,
            Container = container,
            Type = MediaSourceType.Default,
            IsRemote = true,
            IsInfiniteStream = true,
            RequiresOpening = false,
            RequiresClosing = false,
            SupportsDirectPlay = true,
            SupportsDirectStream = false,
            SupportsTranscoding = false,
            SupportsProbing = false,
            ReadAtNativeFramerate = false,
            Bitrate = SortLastBitrate,
            MediaStreams = AssumedStreams(),
            RequiredHttpHeaders = includeHeaders
                ? new Dictionary<string, string>(entry.Headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(),
        };
    }
}
