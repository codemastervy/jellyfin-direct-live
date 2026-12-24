using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Channels;

/// <summary>
/// The M3U tuner's channels keyed by the id Jellyfin gives them. Jellyfin 12.4's M3U tuner names every channel
/// "m3u_" + md5(tuner url) + md5(url line) (M3UTunerHost.GetFullChannelIdPrefix + M3uParser), and stores that as
/// the channel item's ExternalId, so the match is exact.
/// </summary>
public sealed class PlaylistIndex
{
    private readonly Dictionary<string, M3uEntry> _byExternalId;

    private PlaylistIndex(Dictionary<string, M3uEntry> byExternalId, IReadOnlyList<string> groups)
    {
        _byExternalId = byExternalId;
        Groups = groups;
    }

    /// <summary>Gets an empty index.</summary>
    public static PlaylistIndex Empty { get; } = new(new Dictionary<string, M3uEntry>(StringComparer.OrdinalIgnoreCase), Array.Empty<string>());

    /// <summary>Gets the number of channels.</summary>
    public int Count => _byExternalId.Count;

    /// <summary>Gets all channels.</summary>
    public IReadOnlyCollection<M3uEntry> Entries => _byExternalId.Values;

    /// <summary>Gets the distinct group-titles in playlist order.</summary>
    public IReadOnlyList<string> Groups { get; }

    /// <summary>Jellyfin's string.GetMD5().ToString("N") (MD5 of the UTF-16 string, read as a Guid).</summary>
    /// <param name="value">Value.</param>
    /// <returns>32 hex chars.</returns>
    public static string JellyfinMd5(string value) => new Guid(MD5.HashData(Encoding.Unicode.GetBytes(value))).ToString("N");

    /// <summary>The ExternalId Jellyfin gives a channel of this tuner.</summary>
    /// <param name="tunerUrl">The tuner's configured Url (file path or URL).</param>
    /// <param name="rawLine">The channel's URL line.</param>
    /// <returns>External id.</returns>
    public static string ExternalId(string tunerUrl, string rawLine) => "m3u_" + JellyfinMd5(tunerUrl) + JellyfinMd5(rawLine.Trim());

    /// <summary>Build the index for one tuner.</summary>
    /// <param name="tuners">(tuner url, playlist text) pairs.</param>
    /// <returns>Index.</returns>
    public static PlaylistIndex Build(IEnumerable<(string TunerUrl, string Text)> tuners)
    {
        var map = new Dictionary<string, M3uEntry>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tunerUrl, text) in tuners)
        {
            foreach (var e in M3uReader.Parse(text))
            {
                map.TryAdd(ExternalId(tunerUrl, e.RawLine), e);
                if (!string.IsNullOrWhiteSpace(e.Group) && seen.Add(e.Group))
                {
                    groups.Add(e.Group);
                }
            }
        }

        return new PlaylistIndex(map, groups);
    }

    /// <summary>Find a channel by its Jellyfin ExternalId.</summary>
    /// <param name="externalId">ExternalId.</param>
    /// <returns>Entry or null.</returns>
    public M3uEntry? Find(string? externalId) =>
        externalId != null && _byExternalId.TryGetValue(externalId, out var e) ? e : null;
}
