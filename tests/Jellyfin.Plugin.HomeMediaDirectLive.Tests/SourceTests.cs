using Jellyfin.Data.Enums;
using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Tests;

public class SourceTests
{
    private static M3uEntry Entry(string url, bool headers = false) =>
        new("NZ One", url, new Dictionary<string, string> { ["group-title"] = "NZ" },
            headers ? new Dictionary<string, string> { ["User-Agent"] = "Mozilla/5.0 (Example TV)", ["Referer"] = "https://p.invalid/" } : new Dictionary<string, string>());

    [Fact]
    public void Builds_a_direct_play_http_source_that_never_needs_opening_or_probing()
    {
        var s = DirectSourceBuilder.Build(Entry("https://cdn.example.invalid/nzone/master.m3u8"), "NZ One", includeHeaders: true);
        Assert.StartsWith("hmdl", s.Id);
        Assert.True(DirectSourceBuilder.IsOurs(s.Id));
        Assert.Equal("https://cdn.example.invalid/nzone/master.m3u8", s.Path);
        Assert.Equal(MediaProtocol.Http, s.Protocol);
        Assert.Equal("m3u8", s.Container);
        Assert.True(s.SupportsDirectPlay);
        Assert.False(s.SupportsDirectStream);
        Assert.False(s.SupportsTranscoding);
        Assert.False(s.RequiresOpening);
        Assert.False(s.SupportsProbing);
        Assert.True(s.IsRemote);
        Assert.True(s.IsInfiniteStream);
        Assert.Empty(s.RequiredHttpHeaders);
        Assert.Equal(new[] { "h264", "aac" }, s.MediaStreams.Select(m => m.Codec));
    }

    [Fact]
    public void Ts_urls_get_the_ts_container()
    {
        Assert.Equal("ts", DirectSourceBuilder.Build(Entry("https://uk.example.invalid/live.ts"), null, false).Container);
    }

    [Fact]
    public void Headers_are_passed_only_when_allowed()
    {
        var e = Entry("https://edge.example.invalid/desi/index.m3u8", headers: true);
        Assert.Empty(DirectSourceBuilder.Build(e, null, includeHeaders: false).RequiredHttpHeaders);
        var s = DirectSourceBuilder.Build(e, null, includeHeaders: true);
        Assert.Equal("Mozilla/5.0 (Example TV)", s.RequiredHttpHeaders["User-Agent"]);
        Assert.Equal("https://p.invalid/", s.RequiredHttpHeaders["Referer"]);
    }

    [Fact]
    public void Source_id_is_stable_per_url()
    {
        Assert.Equal(DirectSourceBuilder.SourceId("https://a.invalid/x.m3u8"), DirectSourceBuilder.SourceId("https://a.invalid/x.m3u8"));
        Assert.NotEqual(DirectSourceBuilder.SourceId("https://a.invalid/x.m3u8"), DirectSourceBuilder.SourceId("https://a.invalid/y.m3u8"));
    }

    // jellyfin-web's HLS direct-play profile, plus the codec-free m3u8 profile the web script adds
    private static DeviceProfile WebProfile(bool withScript) => new()
    {
        Name = "web",
        MaxStreamingBitrate = 120_000_000,
        DirectPlayProfiles = new[]
        {
            new DirectPlayProfile { Container = "mp4,m4v", Type = DlnaProfileType.Video, VideoCodec = "h264,hevc", AudioCodec = "aac,mp3" },
            new DirectPlayProfile { Container = "hls", Type = DlnaProfileType.Video, VideoCodec = "h264,hevc", AudioCodec = "aac,mp3" },
        }.Concat(withScript
            ? new[] { new DirectPlayProfile { Container = "m3u8", Type = DlnaProfileType.Video } }
            : Array.Empty<DirectPlayProfile>()).ToArray(),
        TranscodingProfiles = new[]
        {
            new TranscodingProfile { Container = "ts", Type = DlnaProfileType.Video, VideoCodec = "h264", AudioCodec = "aac", Context = EncodingContext.Streaming, Protocol = MediaStreamProtocol.hls },
        },
    };

    private static ListLogger? LastLog;

    private static StreamInfo? Decide(MediaSourceInfo source, DeviceProfile profile, bool enableDirectPlay = true)
    {
        var log = new ListLogger(); LastLog = log;
        var builder = new StreamBuilder(new FakeTranscoder(), log);
        return builder.GetOptimalVideoStream(new MediaOptions
        {
            ItemId = Guid.NewGuid(),
            MediaSources = new[] { source },
            Profile = profile,
            Context = EncodingContext.Streaming,
            MaxBitrate = 20_000_000,
            EnableDirectPlay = enableDirectPlay,
        });
    }

    [Fact]
    public void Jellyfins_stream_builder_direct_plays_our_source_for_the_web_profile_with_the_script()
    {
        var s = DirectSourceBuilder.Build(Entry("https://cdn.example.invalid/nzone/master.m3u8"), "NZ One", false);
        var r = Decide(s, WebProfile(withScript: true))!;
        Assert.True(r.PlayMethod == PlayMethod.DirectPlay, r.TranscodeReasons + "\n" + string.Join("\n", LastLog!.Lines));
    }

    [Fact]
    public void Without_the_scripts_profile_the_web_never_direct_plays_it()
    {
        var s = DirectSourceBuilder.Build(Entry("https://cdn.example.invalid/nzone/master.m3u8"), "NZ One", false);
        Assert.NotEqual(PlayMethod.DirectPlay, Decide(s, WebProfile(withScript: false))?.PlayMethod);
    }

    [Fact]
    public void An_hls_container_is_refused_by_jellyfin_12_4()
    {
        var s = DirectSourceBuilder.Build(Entry("https://cdn.example.invalid/nzone/master.m3u8"), "NZ One", false);
        s.Container = "hls";
        Assert.NotEqual(PlayMethod.DirectPlay, Decide(s, WebProfile(withScript: true))?.PlayMethod);
    }

    [Fact]
    public void Enable_direct_play_false_means_no_direct_play()
    {
        var s = DirectSourceBuilder.Build(Entry("https://cdn.example.invalid/nzone/master.m3u8"), "NZ One", false);
        Assert.NotEqual(PlayMethod.DirectPlay, Decide(s, WebProfile(withScript: true), enableDirectPlay: false)?.PlayMethod);
    }

    private sealed class FakeTranscoder : ITranscoderSupport
    {
        public bool CanEncodeToAudioCodec(string codec) => true;

        public bool CanEncodeToSubtitleCodec(string codec) => true;

        public bool CanExtractSubtitles(string codec) => true;
    }
}
