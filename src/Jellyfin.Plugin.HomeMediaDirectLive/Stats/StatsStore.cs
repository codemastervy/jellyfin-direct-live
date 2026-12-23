using System.Text.Json;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Stats;

/// <summary>One recorded event.</summary>
/// <param name="At">When (UTC).</param>
/// <param name="Client">Client name.</param>
/// <param name="Device">Device id (only used to pair a fallback with its direct start; not shown).</param>
/// <param name="ChannelId">Channel item id.</param>
/// <param name="Kind">"direct" or "fallback".</param>
/// <param name="Reason">Fallback reason, if any.</param>
public record StatEvent(DateTime At, string Client, string Device, string ChannelId, string Kind, string? Reason);

/// <summary>Per-client totals.</summary>
/// <param name="Client">Client.</param>
/// <param name="Direct">Direct-play starts.</param>
/// <param name="Fallback">Fallbacks.</param>
public record ClientTotals(string Client, int Direct, int Fallback);

/// <summary>How often one channel switched back.</summary>
/// <param name="ChannelId">Channel item id.</param>
/// <param name="Direct">Direct-play starts.</param>
/// <param name="Fallback">Fallbacks.</param>
public record ChannelTotals(string ChannelId, int Direct, int Fallback);

/// <summary>Recent direct-play and fallback events (last 7 days, at most 2000), kept in the plugin's own data folder.</summary>
public class StatsStore
{
    /// <summary>How long events are kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    /// <summary>How soon after a direct start a normal start on the same device and channel counts as a fallback.</summary>
    public static readonly TimeSpan PairWindow = TimeSpan.FromSeconds(60);

    private const int Max = 2000;
    private readonly object _lock = new();
    private readonly string? _file;
    private List<StatEvent> _events = new();

    /// <summary>Initializes a new instance of the <see cref="StatsStore"/> class.</summary>
    /// <param name="file">JSON file, or null for memory only.</param>
    public StatsStore(string? file)
    {
        _file = file;
        try
        {
            if (file != null && File.Exists(file))
            {
                _events = JsonSerializer.Deserialize<List<StatEvent>>(File.ReadAllText(file)) ?? new();
                _events.RemoveAll(e => e is null);
            }
        }
        catch (Exception)
        {
            _events = new();
        }
    }

    /// <summary>Record a direct-play start.</summary>
    /// <param name="now">Now.</param>
    /// <param name="client">Client.</param>
    /// <param name="device">Device.</param>
    /// <param name="channelId">Channel.</param>
    public void Direct(DateTime now, string client, string device, string channelId) =>
        Add(new StatEvent(now, client, device, Norm(channelId), "direct", null));

    /// <summary>Record a fallback reported by the web script.</summary>
    /// <param name="now">Now.</param>
    /// <param name="client">Client.</param>
    /// <param name="device">Device.</param>
    /// <param name="channelId">Channel.</param>
    /// <param name="reason">Reason.</param>
    public void Fallback(DateTime now, string client, string device, string channelId, string? reason)
    {
        var ch = Norm(channelId);
        lock (_lock)
        {
            // One failed start is one fallback, however often a browser reports it.
            var last = _events.LastOrDefault(e => e.Device == device && e.ChannelId == ch);
            if (last is { Kind: "fallback" } && now - last.At <= PairWindow)
            {
                return;
            }

            AddLocked(new StatEvent(now, client, device, ch, "fallback", reason));
        }
    }

    /// <summary>How often a channel switched back in an app in the last 7 days.</summary>
    /// <param name="now">Now.</param>
    /// <param name="client">Client.</param>
    /// <param name="channelId">Channel.</param>
    /// <returns>Count.</returns>
    public int RecentFallbacks(DateTime now, string client, string channelId)
    {
        var ch = Norm(channelId);
        lock (_lock)
        {
            return _events.Count(e => e.Kind == "fallback" && e.ChannelId == ch && now - e.At <= Keep
                && string.Equals(e.Client, client, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The channels that switched back most in the last 7 days.</summary>
    /// <param name="now">Now.</param>
    /// <param name="count">How many.</param>
    /// <returns>Channels, worst first.</returns>
    public List<ChannelTotals> WorstChannels(DateTime now, int count)
    {
        lock (_lock)
        {
            return _events.Where(e => now - e.At <= Keep)
                .GroupBy(e => e.ChannelId)
                .Select(g => new ChannelTotals(g.Key, g.Count(e => e.Kind == "direct"), g.Count(e => e.Kind == "fallback")))
                .Where(t => t.Fallback > 0)
                .OrderByDescending(t => t.Fallback)
                .ThenBy(t => t.ChannelId, StringComparer.Ordinal)
                .Take(count)
                .ToList();
        }
    }

    /// <summary>Forget everything.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _events = new();
            SaveLocked();
        }
    }

    /// <summary>
    /// A normal (non-direct) start of a channel. Counts as a fallback when the same device started the same channel
    /// directly within <see cref="PairWindow"/> and no fallback was reported for it since.
    /// </summary>
    /// <param name="now">Now.</param>
    /// <param name="client">Client.</param>
    /// <param name="device">Device.</param>
    /// <param name="channelId">Channel.</param>
    public void NormalStart(DateTime now, string client, string device, string channelId)
    {
        var ch = Norm(channelId);
        lock (_lock)
        {
            var last = _events.LastOrDefault(e => e.Device == device && e.ChannelId == ch);
            if (last is { Kind: "direct" } && now - last.At <= PairWindow)
            {
                AddLocked(new StatEvent(now, client, device, ch, "fallback", "server saw a normal start"));
            }
        }
    }

    /// <summary>Totals per client for the last 7 days.</summary>
    /// <param name="now">Now.</param>
    /// <returns>Totals.</returns>
    public List<ClientTotals> Totals(DateTime now)
    {
        lock (_lock)
        {
            return _events.Where(e => now - e.At <= Keep)
                .GroupBy(e => e.Client)
                .Select(g => new ClientTotals(g.Key, g.Count(e => e.Kind == "direct"), g.Count(e => e.Kind == "fallback")))
                .OrderBy(t => t.Client, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>The latest events of the last 7 days, newest first.</summary>
    /// <param name="now">Now.</param>
    /// <param name="count">How many.</param>
    /// <returns>Events.</returns>
    public List<StatEvent> Latest(DateTime now, int count)
    {
        lock (_lock)
        {
            return _events.Where(e => now - e.At <= Keep).Reverse().Take(count).ToList();
        }
    }

    private static string Norm(string id) => Guid.TryParse(id, out var g) ? g.ToString("N") : id;

    private void Add(StatEvent e)
    {
        lock (_lock)
        {
            AddLocked(e);
        }
    }

    private void AddLocked(StatEvent e)
    {
        _events.Add(e);
        _events = _events.Where(x => e.At - x.At <= Keep).TakeLast(Max).ToList();
        SaveLocked();
    }

    private void SaveLocked()
    {
        try
        {
            if (_file != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                // write beside it and swap, so a crash half-way can't leave a broken file
                var temp = _file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_events));
                File.Move(temp, _file, overwrite: true);
            }
        }
        catch (Exception)
        {
            // stats are best effort
        }
    }
}
