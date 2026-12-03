# Home Media Direct Live – project rules

Jellyfin 12.4 plugin. Unofficial, not affiliated with the Jellyfin project. GPL-2.0.

## Invariants (never break these)
- HARD RULE: never contact a stream URL except when a user presses play. No probing, no warming, no prefetch,
  no background checks. (The server owner has a separate approval system that is the only thing allowed to check
  streams.) The plugin itself makes no HTTP calls at all; integration/run.py checks the stream log stays empty.
- No edits outside this plugin: never edit tv.m3u, guide.xml, Jellyfin's cache, jellyfin-web files on disk,
  other plugins' config, or Jellyfin settings outside this plugin's own config. The web script is added in memory
  through File Transformation only.
- No telemetry, no external calls. The web script only talks to this Jellyfin server.
- Web/web-player clients get the direct source only with the X-HMDL-Ready header of the current script version.
- "Jellyfin for Android TV" (the Home Media TV app) is never offered the direct source.
- https pages never get http:// streams.
- Turning the plugin off or uninstalling restores stock behaviour with no leftovers.
- Never throw at startup; any File Transformation problem turns web direct play off and shows a warning.

## Rules
- The repo stays free of personal details (names, home addresses, private server addresses). Use placeholders.
- Tests first for parsers and rules. Run before every commit:
    ~/.dotnet/dotnet test HomeMediaDirectLive.slnx
    (cd web-tests && npx vitest run)
    python3 -I tools/release/test_release_tools.py
- Small commits, as the repo owner only (no co-author trailers).
- Release only after CI (including the Docker integration and Playwright tests) is green.

## Toolchain
- .NET 10 SDK in ~/.dotnet; Jellyfin.Controller/Model 12.4.0; Node 24 for web-tests.
