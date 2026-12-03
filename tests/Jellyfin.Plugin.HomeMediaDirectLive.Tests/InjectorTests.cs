using System.Reflection;
using Jellyfin.Plugin.HomeMediaDirectLive.Injection;
using Xunit;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Tests;

public class InjectorTests
{
    private const string Html = "<html><head></head><body><div id=\"reactRoot\"></div></body></html>";

    [Fact]
    public void Adds_the_script_before_body_end_when_on()
    {
        var r = WebInjector.Inject(Html, enabled: true);
        Assert.Contains(WebInjector.ScriptTag + "</body>", r);
    }

    [Fact]
    public void Leaves_the_page_untouched_when_off()
    {
        Assert.Equal(Html, WebInjector.Inject(Html, enabled: false));
    }

    [Fact]
    public void Never_adds_it_twice()
    {
        var once = WebInjector.Inject(Html, true);
        Assert.Equal(once, WebInjector.Inject(once, true));
    }

    [Fact]
    public void Missing_file_transformation_turns_web_off_without_throwing()
    {
        var (ok, status) = WebInjector.Register(new[] { typeof(InjectorTests).Assembly });
        Assert.False(ok);
        Assert.Contains("not found", status);
    }

    [Fact]
    public void Transform_callback_is_public_static_with_a_contents_payload()
    {
        // File Transformation finds the callback by name and builds its parameter from {"contents": ...}
        var m = typeof(WebInjector).GetMethod(nameof(WebInjector.Transform), BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(typeof(string), m.ReturnType);
        Assert.NotNull(m.GetParameters()[0].ParameterType.GetProperty("Contents"));
    }
}
