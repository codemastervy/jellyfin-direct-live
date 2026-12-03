using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.HomeMediaDirectLive.Stats;

/// <summary>Counts direct-play starts (and, for apps without the web script, likely fallbacks) from Jellyfin's own playback events.</summary>
public class PlaybackListener : IHostedService
{
    private readonly ISessionManager _sessions;
    private readonly StatsStore _stats;

    /// <summary>Initializes a new instance of the <see cref="PlaybackListener"/> class.</summary>
    /// <param name="sessions">Session manager.</param>
    /// <param name="stats">Stats.</param>
    public PlaybackListener(ISessionManager sessions, StatsStore stats)
    {
        _sessions = sessions;
        _stats = stats;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart += OnStart;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart -= OnStart;
        return Task.CompletedTask;
    }

    private void OnStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            Record(e);
        }
        catch (Exception)
        {
            // stats must never affect playback
        }
    }

    private void Record(PlaybackProgressEventArgs e)
    {
        if (e.Item is not LiveTvChannel channel)
        {
            return;
        }

        var client = e.ClientName ?? "unknown";
        var device = e.DeviceId ?? string.Empty;
        if (DirectSourceBuilder.IsOurs(e.MediaSourceId))
        {
            _stats.Direct(DateTime.UtcNow, client, device, channel.Id.ToString("N"));
        }
        else
        {
            _stats.NormalStart(DateTime.UtcNow, client, device, channel.Id.ToString("N"));
        }
    }
}
