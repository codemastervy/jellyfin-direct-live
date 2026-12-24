using System.Reflection;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>The web script served at /HomeMediaDirectLive/web.js.</summary>
public static class WebScript
{
    /// <summary>
    /// Script version. Sent back by the script in X-HMDL-Ready; the server only offers web clients the direct source
    /// when it matches, so a stale cached script gets stock behaviour.
    /// </summary>
    public const string Version = "2";

    /// <summary>
    /// jellyfin-web versions this script was tested with (prefixes). Anything else: the script stays inactive.
    /// </summary>
    public static readonly string[] TestedWebVersions = { "12.4." };

    /// <summary>The script text with the version and tested list filled in.</summary>
    /// <param name="failuresResetAt">When remembered failures were last cleared (Unix milliseconds).</param>
    /// <returns>JavaScript.</returns>
    public static string Text(long failuresResetAt = 0)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(WebScript).Namespace + ".Web.web.js")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd()
            .Replace("__HMDL_VERSION__", Version, StringComparison.Ordinal)
            .Replace("__HMDL_RESET__", failuresResetAt.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__HMDL_TESTED__", System.Text.Json.JsonSerializer.Serialize(TestedWebVersions), StringComparison.Ordinal);
    }
}
