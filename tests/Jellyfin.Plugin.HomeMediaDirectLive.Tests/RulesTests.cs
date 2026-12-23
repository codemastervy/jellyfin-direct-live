using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Configuration;
using Xunit;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Tests;

public class RulesTests
{
    private static readonly M3uEntry Plain = Entry("https://cdn.example.invalid/a/master.m3u8", "NZ");
    private const string V = WebScript.Version;

    private static M3uEntry Entry(string url, string group, bool headers = false) =>
        new("Ch", url, new Dictionary<string, string> { ["group-title"] = group },
            headers ? new Dictionary<string, string> { ["User-Agent"] = "X" } : new Dictionary<string, string>());

    private static PluginConfiguration Config(params ClientRule[] clients) => new() { Enabled = true, Clients = clients.ToList() };

    private static ClientRule Web(bool on = true) => new() { Name = "Jellyfin Web", Enabled = on, WebPlayer = true };

    private static ClientRule Native(bool on = true) => new() { Name = "Swiftfin iOS", Enabled = on, WebPlayer = false };

    private static OfferRequest Req(string client, string? ready = V, bool fallback = false, bool https = false, bool injected = true) =>
        new(client, ready, fallback, https, injected);

    [Fact]
    public void Web_client_with_ready_header_is_offered()
    {
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(Config(Web()), Req("Jellyfin Web"), Plain, V));
    }

    [Fact]
    public void Web_client_without_ready_header_gets_stock_behaviour()
    {
        // no script, broken injection or unknown web version: the script never sends X-HMDL-Ready
        Assert.Equal(OfferResult.WebScriptNotReady, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", ready: null), Plain, V));
    }

    [Fact]
    public void Web_client_with_a_stale_script_version_gets_stock_behaviour()
    {
        Assert.Equal(OfferResult.WebScriptNotReady, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", ready: "0"), Plain, V));
    }

    [Fact]
    public void Web_client_gets_nothing_when_injection_failed_even_with_the_header()
    {
        Assert.Equal(OfferResult.WebInjectionUnavailable, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", injected: false), Plain, V));
    }

    [Fact]
    public void Native_client_does_not_need_the_ready_header()
    {
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(Config(Native()), Req("Swiftfin iOS", ready: null, injected: false), Plain, V));
    }

    [Theory]
    [InlineData("Jellyfin for Android TV")]
    [InlineData("Jellyfin for Android TV (debug)")]
    public void Tv_app_is_never_offered_even_if_listed_and_on(string client)
    {
        var config = Config(new ClientRule { Name = client, Enabled = true }, new ClientRule { Name = "Jellyfin for Android TV", Enabled = true });
        Assert.Equal(OfferResult.TvApp, OfferRules.Decide(config, Req(client, ready: V), Plain, V));
    }

    [Fact]
    public void Unknown_and_switched_off_clients_get_nothing()
    {
        Assert.Equal(OfferResult.ClientOff, OfferRules.Decide(Config(Web()), Req("Something Else"), Plain, V));
        Assert.Equal(OfferResult.ClientOff, OfferRules.Decide(Config(Web(on: false)), Req("Jellyfin Web"), Plain, V));
        Assert.Equal(OfferResult.ClientOff, OfferRules.Decide(Config(), Req("Jellyfin Web"), Plain, V));
        Assert.Equal(OfferResult.ClientOff, OfferRules.Decide(Config(Web()), Req(null!), Plain, V));
    }

    [Fact]
    public void Master_switch_off_offers_nothing()
    {
        var c = Config(Web(), Native());
        c.Enabled = false;
        Assert.Equal(OfferResult.PluginOff, OfferRules.Decide(c, Req("Jellyfin Web"), Plain, V));
        Assert.Equal(OfferResult.PluginOff, OfferRules.Decide(c, Req("Swiftfin iOS"), Plain, V));
    }

    [Fact]
    public void Fallback_header_suppresses_the_source()
    {
        Assert.Equal(OfferResult.Fallback, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", fallback: true), Plain, V));
    }

    [Fact]
    public void Https_page_never_gets_an_http_stream()
    {
        var http = Entry("http://plain.example.invalid/live/index.m3u8", "NZ");
        Assert.Equal(OfferResult.MixedContent, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", https: true), http, V));
        Assert.Equal(OfferResult.MixedContent, OfferRules.Decide(Config(Native()), Req("Swiftfin iOS", https: true), http, V));
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", https: true), Plain, V));
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(Config(Web()), Req("Jellyfin Web", https: false), http, V));
    }

    [Theory]
    [InlineData("https", null, true)]
    [InlineData("http", "https", true)]
    [InlineData("http", "https,http", true)]
    [InlineData("http", " HTTPS ", true)]
    [InlineData("http", "http", false)]
    [InlineData("http", null, false)]
    public void Https_is_detected_directly_and_behind_a_proxy(string scheme, string? forwarded, bool expected)
    {
        Assert.Equal(expected, RequestInfo.IsHttps(scheme, forwarded));
    }

    [Fact]
    public void Channels_needing_headers_only_when_the_client_allows_them()
    {
        var h = Entry("https://edge.example.invalid/desi/index.m3u8", "NZ", headers: true);
        Assert.Equal(OfferResult.NeedsHeaders, OfferRules.Decide(Config(Native()), Req("Swiftfin iOS"), h, V));
        var allow = Native();
        allow.AllowHeaderChannels = true;
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(Config(allow), Req("Swiftfin iOS"), h, V));
    }

    [Fact]
    public void Group_include_and_exclude()
    {
        Assert.True(OfferRules.GroupAllowed("NZ", "", ""));
        Assert.True(OfferRules.GroupAllowed("NZ", "nz\nWorld - UK", ""));
        Assert.False(OfferRules.GroupAllowed("India", "NZ", ""));
        Assert.False(OfferRules.GroupAllowed("NZ", "", " NZ \n"));
        Assert.False(OfferRules.GroupAllowed("NZ", "NZ", "NZ"));
        Assert.False(OfferRules.GroupAllowed(null, "NZ", ""));
        var c = Config(Web());
        c.ExcludeGroups = "NZ";
        Assert.Equal(OfferResult.GroupExcluded, OfferRules.Decide(c, Req("Jellyfin Web"), Plain, V));
    }

    [Theory]
    [InlineData("https://a.invalid/x/master.m3u8", "m3u8")]
    [InlineData("https://a.invalid/x/master.M3U8?token=1", "m3u8")]
    [InlineData("http://a.invalid/live.ts", "ts")]
    [InlineData("https://a.invalid/play?id=7", null)]
    [InlineData("rtsp://a.invalid/x.m3u8", null)]
    [InlineData("not a url", null)]
    public void Container_from_url(string url, string? expected)
    {
        Assert.Equal(expected, OfferRules.ContainerOf(url));
    }

    [Fact]
    public void Unknown_url_types_are_not_offered()
    {
        Assert.Equal(OfferResult.UnsupportedUrl, OfferRules.Decide(Config(Web()), Req("Jellyfin Web"), Entry("https://a.invalid/play?id=7", "NZ"), V));
    }

    [Fact]
    public void A_channel_that_keeps_failing_is_dropped_only_when_asked()
    {
        var c = Config(Web());
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(c, Req("Jellyfin Web"), Plain, V, recentFallbacks: 50));
        c.StopAfterFallbacks = 3;
        Assert.Equal(OfferResult.Offered, OfferRules.Decide(c, Req("Jellyfin Web"), Plain, V, recentFallbacks: 2));
        Assert.Equal(OfferResult.KeepsFailing, OfferRules.Decide(c, Req("Jellyfin Web"), Plain, V, recentFallbacks: 3));
    }

    [Fact]
    public void Coverage_counts_channels_per_reason()
    {
        var entries = new[]
        {
            Plain,
            Entry("http://a.invalid/x.m3u8", "NZ"),
            Entry("https://a.invalid/h.m3u8", "NZ", headers: true),
            Entry("https://a.invalid/play?id=7", "NZ"),
        };
        var c = OfferRules.Coverage(Config(Web()), Web(), entries, pageIsHttps: true, webInjectionActive: true, V);
        Assert.Equal(1, c[OfferResult.Offered]);
        Assert.Equal(1, c[OfferResult.MixedContent]);
        Assert.Equal(1, c[OfferResult.NeedsHeaders]);
        Assert.Equal(1, c[OfferResult.UnsupportedUrl]);
    }
}
