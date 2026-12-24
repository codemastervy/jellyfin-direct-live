# Home Media Direct Live

**Unofficial, not affiliated with Jellyfin.** A Jellyfin 12.4 plugin that makes Live TV channels start faster.

> **Status: early.** It installs and loads on Jellyfin 12.4, and its fail-safes keep normal playback working.
> Direct play inside the Jellyfin iOS/iPadOS app is not verified yet: there the script has so far stayed
> inactive, so the app played the normal way. No release has been made yet.

Jellyfin normally plays an HLS (`.m3u8`) channel by opening it on the server, probing it, remuxing it with ffmpeg
and waiting for segments. This plugin also offers the apps you choose the channel's **own stream URL** for direct
play. If that doesn't work, playback goes back to the normal Jellyfin path.

- Works with M3U tuners (the playlist must be a file on the server).
- No changes to your playlist, guide, Jellyfin settings, jellyfin-web files or other plugins.
- No telemetry and no network calls from the plugin. Only the device that plays a channel contacts its stream,
  and only when someone presses play.

## Install

1. Dashboard › Plugins › Repositories › add
   `https://codemastervy.github.io/jellyfin-direct-live/manifest.json`
2. Catalog › **Home Media Direct Live** › Install, then restart Jellyfin.
3. For web direct play, the **File Transformation** plugin must also be installed. Without it, web direct play stays off.
4. Dashboard › **Direct Live**: add your apps (see Settings).

## Settings (Dashboard › Direct Live)

- **On**: the master switch. Off means normal Jellyfin playback everywhere.
- **Apps**: nothing gets direct play until you add an app by its exact name from Dashboard › Devices ("App"),
  for example `Jellyfin Web`. For each app:
  - **On**: offer direct play to this app.
  - **Web player**: tick this for browsers and for apps that play with the Jellyfin web player. These apps only
    get direct play while the plugin's web script is loaded, ready, and running on a tested jellyfin-web version
    (12.4.x). They switch back to server playback automatically.
  - **Channels that need headers**: channels with `#EXTVLCOPT` user-agent/referrer lines are normally never
    offered. Turning this on hands those headers to the app. The plugin can't control where a third-party app
    sends them; it may send them to other hosts too. Browsers can never direct play these channels.
- **Channel groups**: only these groups, or never these groups (by `group-title`).
- **Channels that keep failing**: optionally stop offering a channel to an app after a number of switch-backs in
  7 days (off by default). **Try failed channels again** clears the counts and makes browsers forget the channels
  they remembered as failed.
- **Status**: for each app, how many channels it would be offered and why the others aren't; whether the web script is injected, which jellyfin-web versions were seen and whether direct play
  is active there, and per app the direct starts and switch-backs of the last 7 days plus the latest events.

The **Home Media TV** app (it identifies as "Jellyfin for Android TV") is never offered the direct source. It has
its own fast start.

## How the fallback works

| App | Direct play needs | If the stream fails |
|---|---|---|
| Chrome, Edge, desktop Safari | The stream host must allow CORS (the web player uses hls.js) | Automatic: "Switching to server playback…", then the normal stream. The channel is remembered in that browser for 7 days, or until you press **Try failed channels again**. |
| iPhone/iPad Safari | Nothing extra (native HLS) | Automatic, same as above |
| Jellyfin iOS app, Jellyfin Android app | Must be set to play video with the **web player**. The Android app uses its own native player (ExoPlayer) by default; the iOS app has an optional native player. With a native player the script stays inactive and the app plays the normal way. | Automatic, same as above (web player only) |
| Swiftfin and other native apps | Depends on the app | **No automatic fallback.** The app shows its own error. Keep these off, or limit them with channel groups. |

Add the Jellyfin mobile apps with **Web player** ticked. Their names in Dashboard › Devices are, for example,
"Jellyfin for Android".

A failure is:
- any player error (including CORS and network errors);
- no picture within 8 s;
- a stall longer than 8 s during the first 30 s.

Leaving the player or pausing before the picture appears is not a failure.

On a failure, the web script asks Jellyfin again, the normal way (`EnableDirectPlay=false` plus its fallback
header), and the normal tuner stream starts. Playback is reported to Jellyfin either way. If jellyfin-web doesn't
retry by itself within 6 s, the script shows "Press play again to watch through the server". The channel is
already remembered, so the next press plays it the normal way.

Every failure on the plugin side ends in normal Jellyfin playback:
- The plugin can't read the playlist, or something throws: no direct source is added.
- File Transformation is missing or different: web direct play is off.
- The script isn't loaded, is out of date, or is running on an untested jellyfin-web version: the server gets no
  ready header, so no direct source is offered.
- The app is set to a native player: the script stays out of the way.
- The plugin is off or uninstalled: stock Jellyfin.

Notes:
- Nothing probes the stream, so the direct source states H.264 video and AAC audio (the usual for IPTV HLS).
  Jellyfin 12.4 refuses direct play when the codec is unknown. A stream with other codecs fails and falls back.
- Jellyfin 12.4 never direct plays the `hls` container, so the plugin labels the source `m3u8`. The web script
  adds a matching `m3u8` direct-play profile. Native apps usually have no such profile, so they may never get
  direct play on 12.4.
- If a user has the permission "Force remote source transcoding", Jellyfin turns direct play off for these
  sources for that user.
- A page served over **https** (for example behind Caddy) is never offered an `http://` stream, because browsers
  block mixed content.

## What changes on the network

With direct play, **the device connects straight to the stream host on its own connection**, not through your
server.
- Geo-blocks and the stream host's rules apply to **where the device is**. Away from home, over Tailscale or
  mobile data, a channel may behave differently than on your LAN.
- Your server can no longer see, limit or cache those connections. Jellyfin's bandwidth limits, transcoding
  settings and any server-side checks don't apply to them.
- The stream host sees the device's IP address, not the server's.

## Rollback

- **Quick:** Dashboard › Direct Live › untick **On** › Save. All apps go back to normal playback at the next
  start, and the web script becomes inert.
- **Remove:** Dashboard › Plugins › Home Media Direct Live › Uninstall, then restart Jellyfin.
  - The web script is added in memory only, so nothing is left in jellyfin-web.
  - Browsers may keep a few `hmdl:fail:*` localStorage entries; they are unused after removal.
  - The plugin's own folder and settings are removed by Jellyfin.

## Development

- `dotnet test HomeMediaDirectLive.slnx` runs the plugin unit tests, including Jellyfin's own StreamBuilder
  deciding on the source.
- `cd web-tests && npm ci && npx vitest run` runs the web script rules.
- `integration/` holds the CI-only setup: Jellyfin 12.4 in Docker, a live test stream served with and without
  CORS, an API test (`run.py`, which also checks that nothing contacts a stream before play) and a Playwright test
  (`web-tests/e2e`).
- Releases: tag `vX.Y.Z` after CI is green. The release workflow builds the zip and updates the manifest.

License: GPL-2.0. M3U parsing and the build/release setup are copied from the Home Media TV Companion plugin
(same author, same license). There is no runtime dependency on it.
