using Jellyfin.Plugin.HomeMediaDirectLive.Stats;
using Xunit;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Tests;

public class StatsTests
{
    private static readonly DateTime T = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
    private const string Ch = "0f8fad5bd9cb469fa16570867728950e";

    [Fact]
    public void Counts_direct_and_fallback_per_client()
    {
        var s = new StatsStore(null);
        s.Direct(T, "Jellyfin Web", "d1", Ch);
        s.Fallback(T.AddSeconds(5), "Jellyfin Web", "d1", Ch, "no first frame in 8 s");
        s.Direct(T, "Swiftfin iOS", "d2", Ch);
        var t = s.Totals(T.AddMinutes(1));
        Assert.Equal(new ClientTotals("Jellyfin Web", 1, 1), t[0]);
        Assert.Equal(new ClientTotals("Swiftfin iOS", 1, 0), t[1]);
    }

    [Fact]
    public void A_normal_start_soon_after_a_direct_start_counts_as_a_fallback_once()
    {
        var s = new StatsStore(null);
        s.Direct(T, "Swiftfin iOS", "d2", Ch);
        s.NormalStart(T.AddSeconds(20), "Swiftfin iOS", "d2", Ch);
        s.NormalStart(T.AddSeconds(25), "Swiftfin iOS", "d2", Ch);
        Assert.Equal(1, s.Totals(T.AddMinutes(1))[0].Fallback);
    }

    [Fact]
    public void A_reported_web_fallback_is_not_counted_again()
    {
        var s = new StatsStore(null);
        s.Direct(T, "Jellyfin Web", "d1", Ch);
        s.Fallback(T.AddSeconds(8), "Jellyfin Web", "d1", Ch, "player error");
        s.NormalStart(T.AddSeconds(10), "Jellyfin Web", "d1", Ch);
        Assert.Equal(1, s.Totals(T.AddMinutes(1))[0].Fallback);
    }

    [Fact]
    public void Late_or_unrelated_normal_starts_are_not_fallbacks()
    {
        var s = new StatsStore(null);
        s.Direct(T, "Swiftfin iOS", "d2", Ch);
        s.NormalStart(T.AddMinutes(5), "Swiftfin iOS", "d2", Ch);
        s.NormalStart(T.AddSeconds(5), "Swiftfin iOS", "other-device", Ch);
        Assert.Equal(0, s.Totals(T.AddMinutes(6))[0].Fallback);
    }

    [Fact]
    public void Keeps_seven_days_and_persists()
    {
        var file = Path.Combine(Path.GetTempPath(), "hmdl-" + Guid.NewGuid().ToString("N"), "stats.json");
        var s = new StatsStore(file);
        s.Direct(T.AddDays(-8), "Jellyfin Web", "d1", Ch);
        s.Direct(T, "Jellyfin Web", "d1", Ch);
        var reloaded = new StatsStore(file);
        Assert.Single(reloaded.Latest(T, 10));
        Assert.Equal(1, reloaded.Totals(T)[0].Direct);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    [Fact]
    public void The_same_failure_reported_twice_counts_once()
    {
        var s = new StatsStore(null);
        s.Direct(T, "Jellyfin Web", "d1", Ch);
        s.Fallback(T.AddSeconds(8), "Jellyfin Web", "d1", Ch, "no first frame in 8 s");
        s.Fallback(T.AddSeconds(9), "Jellyfin Web", "d1", Ch, "player error");
        s.Fallback(T.AddSeconds(9), "Jellyfin Web", "d2", Ch, "player error");
        Assert.Equal(2, s.RecentFallbacks(T.AddMinutes(1), "jellyfin web", Ch));
        Assert.Equal(0, s.RecentFallbacks(T.AddDays(8), "Jellyfin Web", Ch));
    }

    [Fact]
    public void Worst_channels_come_first_and_clearing_persists()
    {
        const string other = "7c9e6679742540de944be07fc1f90ae7";
        var file = Path.Combine(Path.GetTempPath(), "hmdl-" + Guid.NewGuid().ToString("N"), "stats.json");
        var s = new StatsStore(file);
        s.Fallback(T, "A", "d1", other, null);
        s.Fallback(T, "A", "d1", Ch, null);
        s.Fallback(T, "A", "d2", Ch, null);
        s.Direct(T, "A", "d3", "11111111111111111111111111111111");
        Assert.Equal(new[] { Ch, other }, s.WorstChannels(T, 10).Select(c => c.ChannelId));

        s.Clear();
        Assert.Empty(new StatsStore(file).Latest(T, 10));
        Assert.Equal(new[] { file }, Directory.GetFiles(Path.GetDirectoryName(file)!));
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    [Fact]
    public void Old_events_are_not_shown_as_latest()
    {
        var s = new StatsStore(null);
        s.Direct(T, "A", "d1", Ch);
        Assert.Empty(s.Latest(T.AddDays(8), 10));
    }
}
