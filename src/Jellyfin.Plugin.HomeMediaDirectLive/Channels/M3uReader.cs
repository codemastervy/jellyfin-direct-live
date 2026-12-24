using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Channels;

/// <summary>One channel line of an M3U playlist.</summary>
/// <param name="Name">Display name after the comma.</param>
/// <param name="Url">Stream URL.</param>
/// <param name="Attributes">#EXTINF attributes (lower-case keys).</param>
/// <param name="Headers">Per-channel HTTP headers from #EXTVLCOPT / #EXTHTTP.</param>
public record M3uEntry(string Name, string Url, IReadOnlyDictionary<string, string> Attributes, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>Gets the group-title.</summary>
    public string? Group => Attributes.GetValueOrDefault("group-title");

    /// <summary>Gets the tvg-id.</summary>
    public string? TvgId => Attributes.GetValueOrDefault("tvg-id");

    /// <summary>Gets the channel number from tvg-chno / channel-number.</summary>
    public string? Number => Attributes.GetValueOrDefault("tvg-chno") ?? Attributes.GetValueOrDefault("channel-number");

    /// <summary>Gets the whole URL line as written (Jellyfin hashes this line for the channel id).</summary>
    public string RawLine { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the channel needs its own HTTP headers.</summary>
    public bool NeedsHeaders => Headers.Count > 0;
}

/// <summary>Reads M3U playlists including VLC per-channel options. Never throws on bad lines. (Copied from the Home Media TV Companion plugin.)</summary>
public static partial class M3uReader
{
    /// <summary>Parse playlist text.</summary>
    /// <param name="text">Playlist.</param>
    /// <returns>Entries in file order.</returns>
    public static List<M3uEntry> Parse(string text)
    {
        var result = new List<M3uEntry>();
        string? extinf = null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                extinf = line;
                headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                var opt = line["#EXTVLCOPT:".Length..];
                var eq = opt.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    var key = opt[..eq].Trim().ToLowerInvariant();
                    var value = opt[(eq + 1)..].Trim();
                    var header = key switch
                    {
                        "http-user-agent" => "User-Agent",
                        "http-referrer" or "http-referer" => "Referer",
                        "http-origin" => "Origin",
                        _ => null,
                    };
                    if (header != null && value.Length > 0)
                    {
                        AddHeader(headers, header, value);
                    }
                }

                continue;
            }

            if (line.StartsWith("#EXTHTTP:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line["#EXTHTTP:".Length..]);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                        {
                            AddHeader(headers, p.Name, p.Value.GetString()!);
                        }
                    }
                }
                catch (JsonException)
                {
                    // ignore malformed EXTHTTP
                }

                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            if (extinf != null && (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || line.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                var (attrs, name) = ParseExtinf(extinf);
                // "url|User-Agent=..." (Kodi style) also carries headers
                var url = line;
                var pipe = line.IndexOf('|', StringComparison.Ordinal);
                if (pipe > 0)
                {
                    url = line[..pipe];
                    foreach (var part in line[(pipe + 1)..].Split('&'))
                    {
                        var eq = part.IndexOf('=', StringComparison.Ordinal);
                        if (eq > 0)
                        {
                            AddHeader(headers, part[..eq], Uri.UnescapeDataString(part[(eq + 1)..]));
                        }
                    }
                }

                result.Add(new M3uEntry(name, url, attrs, headers) { RawLine = line });
            }

            extinf = null;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        return result;
    }

    /// <summary>
    /// Keeps an allowed header. A value with a line break (possible through "%0d%0a" or JSON escapes) is dropped:
    /// it would let a playlist add headers of its own choosing to the app's requests.
    /// </summary>
    private static void AddHeader(Dictionary<string, string> headers, string name, string value)
    {
        if (IsAllowedHeader(name) && value.Length > 0 && !value.Any(char.IsControl))
        {
            headers[name] = value;
        }
    }

    private static bool IsAllowedHeader(string name) =>
        name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Referer", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Origin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parse an #EXTINF line into attributes and the display name.</summary>
    /// <param name="line">Line.</param>
    /// <returns>Attributes and name.</returns>
    public static (Dictionary<string, string> Attributes, string Name) ParseExtinf(string line)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var body = line.Length > 8 ? line[8..] : string.Empty;
        // the name follows the first comma outside quotes (names may contain commas)
        var inQuote = false;
        var nameStart = -1;
        for (var i = 0; i < body.Length && nameStart == -1; i++)
        {
            if (body[i] == '"')
            {
                inQuote = !inQuote;
            }
            else if (body[i] == ',' && !inQuote)
            {
                nameStart = i + 1;
            }
        }

        var attrPart = nameStart > 0 ? body[..(nameStart - 1)] : body;
        foreach (Match m in AttributeRegex().Matches(attrPart))
        {
            attrs[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value.Trim();
        }

        var name = nameStart > 0 ? body[nameStart..].Trim() : attrs.GetValueOrDefault("tvg-name", string.Empty);
        return (attrs, name);
    }

    [GeneratedRegex("([A-Za-z0-9_-]+)=\"([^\"]*)\"")]
    private static partial Regex AttributeRegex();
}
