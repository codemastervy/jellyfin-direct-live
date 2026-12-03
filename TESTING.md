# Manual test list

Use one channel that allows CORS and one that blocks it (check in the browser devtools console: a CORS error on
the .m3u8 means it blocks). Measure **time to first frame**: from pressing play until the picture moves
(stopwatch, or a screen recording). Do 3 starts per channel and write down the middle value.

## Before (plugin off, or app not added)
| App | Channel (CORS ok) | Channel (CORS blocked) | Channel 3 |
|---|---|---|---|
| Chrome (Mac) | | | |
| Safari (Mac) | | | |
| Jellyfin iOS | | | |
| Swiftfin | | | |
| Jellyfin Android | | | |

## After (plugin on, app added and on)
Same table. Expected:
- Chrome/Safari: CORS-ok channel starts direct. The CORS-blocked channel shows "Switching to server
  playback…" within about 8 s and plays; on the next start it goes straight to the server.
- Safari, and the Jellyfin iOS app's web player: CORS doesn't matter (native HLS).

## Checks
- [ ] Dashboard › Direct Live › Status: "Web script: injected"; the web version is shown as active.
- [ ] Dashboard › Activity / Sessions shows the direct-play session (Direct Play, channel name).
- [ ] Home Media TV app on the TV: channels start exactly as before (it is never offered the direct source).
- [ ] Over https (your reverse-proxy address): http:// channels are not direct-played and still play normally.
- [ ] Away from home (Tailscale or mobile data): direct play still works, or falls back.
- [ ] Untick **On** › Save: every app plays the normal way at the next start.
- [ ] Uninstall + restart: Jellyfin web loads normally, Live TV plays normally, and no Direct Live script is
  loaded (devtools › Network).
