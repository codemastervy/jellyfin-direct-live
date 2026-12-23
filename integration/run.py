#!/usr/bin/env python3
"""Integration test against Jellyfin 12.4 in Docker (see docker-compose.yml and .github/workflows/ci.yml).

Sets up a fresh server with an M3U tuner and the plugin, then checks:
  - HARD RULE: no request reaches the test streams while browsing, listing channels and asking for PlaybackInfo
  - web clients get the direct source only with the ready header of the current script
  - the TV app never gets it, a fallback header removes it, https pages never get http streams
  - header channels and excluded groups follow the settings; switching the plugin off restores stock behaviour
Writes integration/state.json for the Playwright test.
"""
import json
import os
import sys
import time
import urllib.error
import urllib.request

BASE = os.environ.get("JF", "http://127.0.0.1:8096")
HERE = os.path.dirname(os.path.abspath(__file__))
LOG = os.path.join(HERE, "logs", "access.log")
PLUGIN_ID = "ec7108a9-af5c-4e62-8b07-19a0a3ab6096"
USER, PASSWORD = "ci", "ci-password"
WEB_VERSION = "2"

failures = []


def auth_header(client, device_id, token=None):
    h = f'MediaBrowser Client="{client}", Device="CI", DeviceId="{device_id}", Version="12.4.0"'
    return h + (f', Token="{token}"' if token else "")


def call(method, path, body=None, client="Jellyfin Web", device="ci-web", token=None, headers=None, raw=False):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data, method=method)
    req.add_header("Authorization", auth_header(client, device, token))
    if data is not None:
        req.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    with urllib.request.urlopen(req, timeout=60) as r:
        text = r.read().decode()
        if raw:
            return text
        return json.loads(text) if text else None


def check(name, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + name + (f"  ({detail})" if detail and not ok else ""))
    if not ok:
        failures.append(name)


def wait_up():
    for _ in range(120):
        try:
            urllib.request.urlopen(BASE + "/System/Info/Public", timeout=3).read()
            return
        except Exception:
            time.sleep(2)
    sys.exit("Jellyfin did not start")


def setup():
    # Jellyfin answers 503 ("starting up") for a while after /System/Info/Public is up
    for _ in range(90):
        try:
            call("GET", "/Startup/Configuration")
            break
        except urllib.error.HTTPError as e:
            if e.code != 503:
                raise
            time.sleep(2)
    call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "NZ", "PreferredMetadataLanguage": "en"})
    call("GET", "/Startup/User")
    call("POST", "/Startup/User", {"Name": USER, "Password": PASSWORD})
    call("POST", "/Startup/Complete")


def login(client, device):
    r = call("POST", "/Users/AuthenticateByName", {"Username": USER, "Pw": PASSWORD}, client=client, device=device)
    return r["AccessToken"], r["User"]["Id"]


def stream_requests():
    if not os.path.exists(LOG):
        return []
    with open(LOG, encoding="utf-8") as f:
        return [line.strip() for line in f if line.strip()]


WEB_PROFILE = {
    "Name": "CI web",
    "MaxStreamingBitrate": 120000000,
    "DirectPlayProfiles": [
        {"Container": "hls", "Type": "Video", "VideoCodec": "h264", "AudioCodec": "aac"},
        {"Container": "m3u8", "Type": "Video"},
    ],
    "TranscodingProfiles": [
        {"Container": "ts", "Type": "Video", "VideoCodec": "h264", "AudioCodec": "aac", "Context": "Streaming", "Protocol": "hls"}
    ],
}


def playback_info(token, user_id, channel_id, client, device, headers=None, auto_open=False, enable_direct=True):
    body = {
        "UserId": user_id,
        "DeviceProfile": WEB_PROFILE,
        "IsPlayback": auto_open,
        "AutoOpenLiveStream": auto_open,
        "EnableDirectPlay": enable_direct,
        "MaxStreamingBitrate": 20000000,
    }
    return call("POST", f"/Items/{channel_id}/PlaybackInfo", body, client=client, device=device, token=token, headers=headers)


def first_source_is_ours(info):
    srcs = info.get("MediaSources") or []
    return bool(srcs) and srcs[0]["Id"].startswith("hmdl") and srcs[0]["SupportsDirectPlay"]


def has_ours(info):
    return any(s["Id"].startswith("hmdl") for s in info.get("MediaSources") or [])


def main():
    wait_up()
    setup()
    admin_token, user_id = login("Jellyfin Web", "ci-web")
    tv_token, _ = login("Jellyfin for Android TV", "ci-tv")
    native_token, _ = login("Swiftfin iOS", "ci-native")

    call("POST", "/LiveTv/TunerHosts", {"Type": "m3u", "Url": "/media/tv.m3u", "FriendlyName": "CI", "TunerCount": 0}, token=admin_token)
    tasks = call("GET", "/ScheduledTasks", token=admin_token)
    guide = next(t for t in tasks if t.get("Key") == "RefreshGuide")
    call("POST", f"/ScheduledTasks/Running/{guide['Id']}", token=admin_token)
    channels = []
    for _ in range(90):
        channels = call("GET", f"/LiveTv/Channels?UserId={user_id}", token=admin_token)["Items"]
        if len(channels) >= 5:
            break
        time.sleep(2)
    check("tuner channels loaded", len(channels) >= 5, f"{len(channels)} channels")
    by_name = {c["Name"]: c["Id"] for c in channels}

    config = call("GET", f"/Plugins/{PLUGIN_ID}/Configuration", token=admin_token)
    check("plugin loaded with no clients by default", config.get("Enabled") is True and config.get("Clients") == [], json.dumps(config))
    config["Clients"] = [
        {"Name": "Jellyfin Web", "Enabled": True, "WebPlayer": True, "AllowHeaderChannels": False},
        {"Name": "Swiftfin iOS", "Enabled": True, "WebPlayer": False, "AllowHeaderChannels": False},
        {"Name": "Jellyfin for Android TV", "Enabled": True, "WebPlayer": False, "AllowHeaderChannels": True},
    ]
    config["ExcludeGroups"] = "Excluded"
    call("POST", f"/Plugins/{PLUGIN_ID}/Configuration", config, token=admin_token)

    status = call("GET", "/HomeMediaDirectLive/Status", token=admin_token)
    injected = status["WebInjection"]
    print("web injection:", status["WebInjectionStatus"])
    coverage = {c["Client"]: c["Results"] for c in status["Coverage"]}
    check("status says what each app gets", coverage.get("Swiftfin iOS", {}).get("GroupExcluded", 0) >= 1
          and set(coverage.get("Jellyfin for Android TV", {})) == {"TvApp"}, json.dumps(coverage))
    call("POST", "/HomeMediaDirectLive/ResetFailures", token=admin_token)
    config = call("GET", f"/Plugins/{PLUGIN_ID}/Configuration", token=admin_token)
    check("reset keeps the settings and records the time", config["FailuresResetAt"] > 0 and len(config["Clients"]) == 3)
    ready = {"X-HMDL-Ready": WEB_VERSION}
    cors_ok = by_name["CORS Allowed"]

    # --- decisions (no auto-open: nothing may be contacted) ---
    if injected:
        info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", ready)
        check("web + ready header: direct source first", first_source_is_ours(info), json.dumps(info.get("MediaSources"))[:400])
        src = info["MediaSources"][0]
        check("direct source is the channel URL, m3u8, no headers", src["Path"] == "http://127.0.0.1:8081/live/index.m3u8"
              and src["Container"] == "m3u8" and not src.get("RequiredHttpHeaders") and src["RequiresOpening"] is False)
        check("normal tuner source still offered", any(not s["Id"].startswith("hmdl") for s in info["MediaSources"]))
    else:
        check("File Transformation injection active (needed for web tests)", False, status["WebInjectionStatus"])

    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web")
    check("web without ready header: stock (no direct source)", not has_ours(info))
    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", {"X-HMDL-Ready": "0"})
    check("web with a stale script version: stock", not has_ours(info))
    info = playback_info(tv_token, user_id, cors_ok, "Jellyfin for Android TV", "ci-tv", ready)
    check("Jellyfin for Android TV never gets the direct source", not has_ours(info))
    info = playback_info(native_token, user_id, cors_ok, "Swiftfin iOS", "ci-native")
    check("native client listed and on: direct source offered", has_ours(info))
    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", {**ready, "X-HMDL-Fallback": "1"})
    check("fallback header: no direct source", not has_ours(info))
    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", {**ready, "X-Forwarded-Proto": "https"})
    check("https page never gets an http stream", not has_ours(info))
    info = playback_info(native_token, user_id, by_name["Needs Headers"], "Swiftfin iOS", "ci-native")
    check("header channel not offered when the client may not get headers", not has_ours(info))
    info = playback_info(native_token, user_id, by_name["Excluded Group"], "Swiftfin iOS", "ci-native")
    check("excluded group not offered", not has_ours(info))
    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", ready, enable_direct=False)
    first = (info.get("MediaSources") or [{}])[0]
    check("EnableDirectPlay=false: our source is not first", not first.get("Id", "").startswith("hmdl"))

    html = call("GET", "/web/index.html", raw=True)
    check("index.html carries the web script", ("/HomeMediaDirectLive/web.js" in html) == injected)
    js = call("GET", "/HomeMediaDirectLive/web.js", raw=True)
    check("web.js served with version and tested list", "__HMDL_" not in js and "X-HMDL-Ready" in js)

    # --- HARD RULE: none of the above touched a stream ---
    hits = stream_requests()
    check("HARD RULE: no stream requests before anyone presses play", hits == [], "\n".join(hits[:10]))

    # --- fallback: auto-open with the fallback header opens the normal tuner stream (this is a play) ---
    info = playback_info(admin_token, user_id, cors_ok, "Jellyfin Web", "ci-web", {**ready, "X-HMDL-Fallback": "1"}, auto_open=True)
    src = (info.get("MediaSources") or [{}])[0]
    check("fallback play opens the normal tuner source", src.get("LiveStreamId") and not src["Id"].startswith("hmdl"), json.dumps(src)[:300])
    if src.get("LiveStreamId"):
        call("POST", "/LiveStreams/Close?liveStreamId=" + src["LiveStreamId"], token=admin_token)

    # --- plugin off: stock everywhere, page untouched ---
    config["Enabled"] = False
    call("POST", f"/Plugins/{PLUGIN_ID}/Configuration", config, token=admin_token)
    info = playback_info(native_token, user_id, cors_ok, "Swiftfin iOS", "ci-native")
    check("plugin off: no direct source", not has_ours(info))
    js = call("GET", "/HomeMediaDirectLive/web.js", raw=True)
    check("plugin off: web.js is inert", "X-HMDL-Ready" not in js)
    html = call("GET", "/web/index.html", raw=True)
    print("info: plugin off, index.html still has the tag:", "/HomeMediaDirectLive/web.js" in html, "(File Transformation may cache; the script is inert)")
    config["Enabled"] = True
    config["Clients"] = config["Clients"][:2]
    call("POST", f"/Plugins/{PLUGIN_ID}/Configuration", config, token=admin_token)

    with open(os.path.join(HERE, "state.json"), "w", encoding="utf-8") as f:
        json.dump({"base": BASE, "user": USER, "password": PASSWORD, "channels": by_name, "injected": injected}, f)

    print(f"\n{len(failures)} failure(s)")
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    try:
        main()
    except urllib.error.HTTPError as e:
        print("HTTP error", e.code, e.url, e.read().decode()[:500])
        sys.exit(1)
