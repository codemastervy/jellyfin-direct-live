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
    public void Fallback(DateTime now, string client, string device, string channelId, string? reason) =>
        Add(new StatEvent(now, client, device, Norm(channelId), "fallback", reason));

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

    /// <summary>The latest events, newest first.</summary>
    /// <param name="count">How many.</param>
    /// <returns>Events.</returns>
    public List<StatEvent> Latest(int count)
    {
        lock (_lock)
        {
            return _events.AsEnumerable().Reverse().Take(count).ToList();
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
        try
        {
            if (_file != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllText(_file, JsonSerializer.Serialize(_events));
            }
        }
        catch (Exception)
        {
            // stats are best effort
        }
    }
}
