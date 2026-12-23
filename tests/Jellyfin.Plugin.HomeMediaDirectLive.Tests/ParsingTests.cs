using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Xunit;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Tests;

public class ParsingTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Reads_channels_groups_and_vlc_headers()
    {
        var e = M3uReader.Parse(Fixture("header-channels.m3u"));
        Assert.Equal(5, e.Count);
        Assert.Equal("NZ", e[0].Group);
        Assert.False(e[0].NeedsHeaders);
        Assert.Equal("Mozilla/5.0 (Example TV)", e[1].Headers["User-Agent"]);
        Assert.Equal("https://player.example.invalid/", e[1].Headers["Referer"]);
        Assert.True(e[1].NeedsHeaders);
    }

    [Fact]
    public void Headers_only_belong_to_their_own_channel()
    {
        var e = M3uReader.Parse(Fixture("header-channels.m3u"));
        Assert.Empty(e[0].Headers);
        Assert.Empty(e[2].Headers);
    }

    [Fact]
    public void Kodi_pipe_headers_and_exthttp_are_read_and_unsafe_headers_dropped()
    {
        var e = M3uReader.Parse(Fixture("sample.m3u"));
        var au = e.Single(x => x.Name == "Aussie News");
        Assert.Equal("https://au.example.invalid/live/stream.m3u8", au.Url);
        Assert.Equal("AU Player", au.Headers["User-Agent"]);
        Assert.Equal("https://au.example.invalid/", au.Headers["Referer"]);
        Assert.False(au.Headers.ContainsKey("Cookie"));
        Assert.Equal("https://au.example.invalid/live/stream.m3u8|User-Agent=AU%20Player", au.RawLine);
    }

    [Fact]
    public void Index_uses_jellyfins_external_id_rule()
    {
        // M3UTunerHost: "m3u_" + md5(tuner url) + md5(url line), MD5 over UTF-16 like string.GetMD5()
        var text = Fixture("header-channels.m3u");
        var index = PlaylistIndex.Build(new[] { ("/data/livetv/tv.m3u", text) });
        var id = "m3u_" + PlaylistIndex.JellyfinMd5("/data/livetv/tv.m3u") + PlaylistIndex.JellyfinMd5("https://cdn.example.invalid/nzone/master.m3u8");
        Assert.Equal("NZ One", index.Find(id)!.Name);
        Assert.Null(index.Find("m3u_nothing"));
        Assert.Equal(new[] { "NZ", "Entertainment", "World - UK" }, index.Groups);
    }

    [Fact]
    public void Jellyfin_md5_matches_jellyfins_own_GetMD5()
    {
        foreach (var v in new[] { "abc", "/data/media/livetv/tv.m3u", "https://x.invalid/a.m3u8|User-Agent=A%20B" })
        {
            Assert.Equal(MediaBrowser.Common.Extensions.BaseExtensions.GetMD5(v).ToString("N"), PlaylistIndex.JellyfinMd5(v));
        }
    }

    [Theory]
    [InlineData("#EXTHTTP:[1]")]
    [InlineData("#EXTHTTP:\"text\"")]
    [InlineData("#EXTHTTP:{broken")]
    public void An_odd_exthttp_line_does_not_stop_the_playlist(string line)
    {
        var e = M3uReader.Parse("#EXTINF:-1,One\n" + line + "\nhttps://a.invalid/1.m3u8\n#EXTINF:-1,Two\nhttps://a.invalid/2.m3u8\n");
        Assert.Equal(new[] { "One", "Two" }, e.Select(x => x.Name));
    }

    [Fact]
    public void Header_values_with_line_breaks_are_dropped()
    {
        var e = M3uReader.Parse(
            "#EXTINF:-1,Kodi\nhttps://a.invalid/1.m3u8|User-Agent=ok%0d%0aCookie:%20x&Referer=https://a.invalid/\n"
            + "#EXTINF:-1,Json\n#EXTHTTP:{\"User-Agent\":\"ok\\r\\nCookie: x\"}\nhttps://a.invalid/2.m3u8\n");
        Assert.Equal(new[] { "Referer" }, e[0].Headers.Keys);
        Assert.Empty(e[1].Headers);
    }
}
