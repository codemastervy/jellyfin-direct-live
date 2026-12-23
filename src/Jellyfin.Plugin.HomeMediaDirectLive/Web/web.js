/*
 * Home Media Direct Live: web fallback script (unofficial, not affiliated with the Jellyfin project).
 *
 * Served by the plugin and added to jellyfin-web's index.html in memory. It only talks to this Jellyfin server.
 * - Activates only on tested jellyfin-web versions. When active it sends X-HMDL-Ready on PlaybackInfo requests;
 *   without that header the server never offers web clients a direct source (stock Jellyfin behaviour).
 * - Watches a direct-play start: player error, no first frame in 8 s, or a stall over 8 s in the first 30 s means
 *   failure. On failure it shows "Switching to server playback…", remembers the channel in this browser for 7 days
 *   and lets jellyfin-web's own retry ask for the normal stream (X-HMDL-Fallback).
 */
(function (root) {
    'use strict';

    var VERSION = '__HMDL_VERSION__';
    var TESTED = (function () {
        try { return JSON.parse('__HMDL_TESTED__'); } catch (e) { return []; }
    })();

    // When the owner last pressed "Try failed channels again" (0 = never).
    var RESET_AT = Number('__HMDL_RESET__') || 0;

    var FIRST_FRAME_MS = 8000;
    var STALL_MS = 8000;
    var STALL_WINDOW_MS = 30000;
    var REMEMBER_MS = 7 * 24 * 3600 * 1000;
    var ID_PREFIX = 'hmdl';
    var PLAYBACK_INFO = /\/Items\/([0-9a-fA-F-]{32,36})\/PlaybackInfo(\?|$)/;

    // ---- pure rules (unit-tested) ----

    var rules = {
        FIRST_FRAME_MS: FIRST_FRAME_MS,
        STALL_MS: STALL_MS,
        STALL_WINDOW_MS: STALL_WINDOW_MS,
        REMEMBER_MS: REMEMBER_MS,

        isOurs: function (id) {
            return typeof id === 'string' && id.indexOf(ID_PREFIX) === 0;
        },

        isTestedVersion: function (version, tested) {
            if (!version) return false;
            return (tested || []).some(function (p) { return String(version).indexOf(p) === 0; });
        },

        /**
         * Whether videos play in this page's own <video> element, so this script can watch them and fall back.
         * The Jellyfin Android app uses its native ExoPlayer by default and the Jellyfin iOS app has an optional
         * native player; with those (or an unknown app shell) the script stays inactive = stock Jellyfin.
         */
        usesWebVideoPlayer: function (w) {
            try {
                if (!w.NativeShell) return true;
                if (w.NativePlayer && typeof w.NativePlayer.isEnabled === 'function') {
                    if (w.NativePlayer.isEnabled()) return false;
                    if (w.ExternalPlayer && typeof w.ExternalPlayer.isEnabled === 'function' && w.ExternalPlayer.isEnabled()) return false;
                    return true;
                }
                if (w.ExpoAppSettings && typeof w.ExpoAppSettings === 'object') {
                    return w.ExpoAppSettings.isNativeVideoPlayerEnabled === false;
                }
                return false;
            } catch (e) {
                return false;
            }
        },

        failKey: function (channelId) {
            return 'hmdl:fail:' + String(channelId).replace(/-/g, '').toLowerCase();
        },

        isRemembered: function (storage, channelId, now, resetAt) {
            try {
                var v = storage.getItem(rules.failKey(channelId));
                if (!v) return false;
                var rememberedAt = Number(v) - REMEMBER_MS;
                if (Number(v) > now && !(resetAt && rememberedAt <= resetAt)) return true;
                storage.removeItem(rules.failKey(channelId));
            } catch (e) { /* storage blocked */ }
            return false;
        },

        remember: function (storage, channelId, now) {
            try { storage.setItem(rules.failKey(channelId), String(now + REMEMBER_MS)); } catch (e) { /* ignore */ }
        },

        /**
         * Rewrite a PlaybackInfo request body. Returns the headers to add, the new body and whether this request is
         * jellyfin-web's retry after a failed direct attempt.
         */
        rewriteRequest: function (body, remembered, version) {
            var headers = { 'X-HMDL-Ready': version };
            var b = body ? JSON.parse(JSON.stringify(body)) : {};
            var retryAfterDirect = b.EnableDirectPlay === false && rules.isOurs(b.MediaSourceId);
            var fallback = remembered || b.EnableDirectPlay === false;
            if (fallback) {
                headers['X-HMDL-Fallback'] = '1';
                if (rules.isOurs(b.MediaSourceId)) {
                    delete b.MediaSourceId;
                    delete b.LiveStreamId;
                    b.AutoOpenLiveStream = true;
                }
            } else if (b.DeviceProfile && Array.isArray(b.DeviceProfile.DirectPlayProfiles)) {
                // Jellyfin 12.4 never direct plays the "hls" container, so the plugin labels its source "m3u8".
                // Its codecs are unknown (nothing is probed), so the profile has no codec limits: the player tries,
                // and this script switches to server playback if it can't play it.
                var hasHls = b.DeviceProfile.DirectPlayProfiles.some(function (p) {
                    return p && p.Type === 'Video' && String(p.Container).toLowerCase() === 'hls';
                });
                if (hasHls) b.DeviceProfile.DirectPlayProfiles.push({ Container: 'm3u8', Type: 'Video' });
            }
            return { headers: headers, body: b, fallback: fallback, retryAfterDirect: retryAfterDirect };
        },

        /** Show our source to the player as HLS and let jellyfin-web's own retry run if it fails. */
        rewriteResponse: function (json) {
            var direct = null;
            if (json && Array.isArray(json.MediaSources)) {
                json.MediaSources.forEach(function (s, i) {
                    if (!rules.isOurs(s.Id)) return;
                    if (String(s.Container).toLowerCase() === 'm3u8') s.Container = 'hls';
                    s.SupportsTranscoding = true;
                    if (i === 0 && s.SupportsDirectPlay) direct = s;
                });
            }
            return direct;
        },

        /**
         * Evaluate a watched start. state: { start, firstFrame, stallStart, error, gone, paused }.
         * Returns 'pending', 'ok' or 'fail:<reason>'.
         * Leaving the player or pausing isn't the stream's fault, so neither counts as a failure.
         */
        evaluate: function (state, now) {
            if (state.error) return 'fail:' + state.error;
            if (state.gone) return 'ok';
            if (state.paused) return 'pending';
            if (!state.firstFrame) {
                return now - state.start > FIRST_FRAME_MS ? 'fail:no first frame in 8 s' : 'pending';
            }
            if (state.stallStart && state.stallStart - state.start <= STALL_WINDOW_MS && now - state.stallStart > STALL_MS) {
                return 'fail:stalled over 8 s';
            }
            var lateOrNoStall = !state.stallStart || state.stallStart - state.start > STALL_WINDOW_MS;
            if (now - state.start > STALL_WINDOW_MS && lateOrNoStall) return 'ok';
            return 'pending';
        }
    };

    /** jellyfin-web's player element; other <video> elements (theme videos, trailers) aren't it. */
    rules.findVideo = function (doc) {
        return doc.querySelector('video.htmlvideoplayer') || doc.querySelector('video');
    };

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = rules;
        return;
    }

    // ---- browser runtime ----

    var win = root;
    var active = false;
    var watch = null;
    var toastEl = null;
    var retryGuard = null;
    // The start that has just failed, so jellyfin-web's own retry of it isn't reported as a second failure.
    var lastFail = null;
    var RETRY_WAIT_MS = 6000;

    function api() { return win.ApiClient; }

    function webVersion() {
        var c = api();
        if (!c) return null;
        try {
            // In the iOS/Android wrapper apps appVersion() is the app's version; their web UI comes from this server.
            if (win.NativeShell) return typeof c.serverVersion === 'function' ? c.serverVersion() : null;
            return typeof c.appVersion === 'function' ? c.appVersion() : null;
        } catch (e) { return null; }
    }

    function report(data) {
        var c = api();
        if (!c) return;
        try {
            var xhr = new OrigXHR();
            origOpen.call(xhr, 'POST', c.getUrl('HomeMediaDirectLive/Report'), true);
            xhr.setRequestHeader('Content-Type', 'application/json');
            xhr.setRequestHeader('Authorization', 'MediaBrowser Token="' + c.accessToken() + '"');
            origSend.call(xhr, JSON.stringify(data));
        } catch (e) { /* best effort */ }
    }

    function toast(text) {
        try {
            if (!toastEl) {
                toastEl = document.createElement('div');
                toastEl.setAttribute('role', 'status');
                toastEl.style.cssText = 'position:fixed;left:50%;bottom:12%;transform:translateX(-50%);z-index:99999;' +
                    'background:rgba(0,0,0,.8);color:#fff;padding:.6em 1.1em;border-radius:1em;font-size:14px;pointer-events:none';
                document.body.appendChild(toastEl);
            }
            toastEl.textContent = text;
            toastEl.style.display = 'block';
            clearTimeout(toastEl._t);
            toastEl._t = setTimeout(function () { toastEl.style.display = 'none'; }, 4000);
        } catch (e) { /* ignore */ }
    }

    function fail(channelId, reason, provoke) {
        if (watch && watch.failed) return;
        if (watch) watch.failed = true;
        if (lastFail && lastFail.channelId === channelId && Date.now() - lastFail.at < 2 * RETRY_WAIT_MS) return;
        lastFail = { channelId: channelId, at: Date.now() };
        rules.remember(win.localStorage, channelId, Date.now());
        toast('Switching to server playback…');
        report({ Result: 'fallback', ChannelId: channelId, Reason: reason });
        if (provoke && watch && watch.video) {
            // No error event for timeouts and stalls: make the element fail so jellyfin-web's own retry runs.
            try {
                var v = watch.video;
                v.pause();
                v.removeAttribute('src');
                v.src = 'data:video/x-hmdl-fallback;base64,AA==';
                v.load();
            } catch (e) { /* ignore */ }
        }
        if (provoke) {
            // If jellyfin-web doesn't retry on its own, the channel is already remembered: the next press of play
            // goes straight to normal server playback.
            clearTimeout(retryGuard);
            retryGuard = setTimeout(function () {
                toast('Press play again to watch through the server');
            }, RETRY_WAIT_MS);
        }
        stopWatch();
    }

    function stopWatch() {
        if (!watch) return;
        clearInterval(watch.timer);
        if (watch.video && watch.listeners) {
            Object.keys(watch.listeners).forEach(function (k) { watch.video.removeEventListener(k, watch.listeners[k]); });
        }
        watch = null;
    }

    function attach(w, video) {
        w.video = video;
        var lastTime = -1;
        w.listeners = {
            error: function () {
                // closing the player empties src, which also raises "error"
                if (video.getAttribute('src') !== '') w.state.error = 'player error';
            },
            pause: function () { w.pausedAt = w.pausedAt || Date.now(); },
            play: function () { resume(w); },
            playing: function () { resume(w); if (video.currentTime > 0) w.state.firstFrame = w.state.firstFrame || Date.now(); },
            timeupdate: function () {
                if (video.currentTime > lastTime && lastTime >= 0) {
                    w.state.firstFrame = w.state.firstFrame || Date.now();
                    w.state.stallStart = null;
                }
                lastTime = video.currentTime;
            },
            waiting: function () { if (w.state.firstFrame && !w.state.stallStart) w.state.stallStart = Date.now(); }
        };
        Object.keys(w.listeners).forEach(function (k) { video.addEventListener(k, w.listeners[k]); });
        if (typeof video.requestVideoFrameCallback === 'function') {
            video.requestVideoFrameCallback(function () { w.state.firstFrame = w.state.firstFrame || Date.now(); });
        }
    }

    /** Time spent paused doesn't count towards the limits. */
    function resume(w) {
        if (!w.pausedAt) return;
        var away = Date.now() - w.pausedAt;
        w.pausedAt = null;
        w.state.start += away;
        if (w.state.stallStart) w.state.stallStart += away;
    }

    function startWatch(channelId) {
        stopWatch();
        lastFail = null;
        var w = { channelId: channelId, state: { start: Date.now() }, failed: false };
        watch = w;
        w.timer = setInterval(function () {
            if (watch !== w) return;
            if (!w.video) {
                var v = rules.findVideo(document);
                if (v) attach(w, v);
            }
            w.state.gone = !!(w.video && !w.video.isConnected);
            w.state.paused = !!w.pausedAt;
            var r = rules.evaluate(w.state, Date.now());
            if (r === 'ok') stopWatch();
            else if (r.indexOf('fail:') === 0) fail(channelId, r.slice(5), true);
        }, 250);
    }

    // XHR (jellyfin-web's SDK uses axios over XMLHttpRequest)
    var OrigXHR = win.XMLHttpRequest;
    var origOpen = OrigXHR.prototype.open;
    var origSend = OrigXHR.prototype.send;
    var responseDesc = Object.getOwnPropertyDescriptor(OrigXHR.prototype, 'response');
    var responseTextDesc = Object.getOwnPropertyDescriptor(OrigXHR.prototype, 'responseText');

    function patch() {
        OrigXHR.prototype.open = function (method, url) {
            var m = active && typeof url === 'string' ? PLAYBACK_INFO.exec(url) : null;
            this._hmdl = m ? { channelId: m[1] } : null;
            var r = origOpen.apply(this, arguments);
            if (this._hmdl) {
                var xhr = this;
                xhr.addEventListener('readystatechange', function () {
                    if (xhr.readyState !== 4 || xhr.status !== 200 || !xhr._hmdl || xhr._hmdl.fallback) return;
                    try {
                        var json = xhr.responseType === 'json' ? responseDesc.get.call(xhr) : JSON.parse(responseTextDesc.get.call(xhr));
                        var direct = rules.rewriteResponse(json);
                        if (xhr.responseType === 'json') {
                            Object.defineProperty(xhr, 'response', { value: json, configurable: true });
                        } else {
                            var text = JSON.stringify(json);
                            Object.defineProperty(xhr, 'response', { value: text, configurable: true });
                            Object.defineProperty(xhr, 'responseText', { value: text, configurable: true });
                        }
                        if (direct && xhr._hmdl.isPlayback) startWatch(xhr._hmdl.channelId);
                    } catch (e) { /* leave the response alone */ }
                });
            }
            return r;
        };

        OrigXHR.prototype.send = function (body) {
            var h = this._hmdl;
            if (h && !rules.usesWebVideoPlayer(win)) {
                // this play goes to a native player we can't watch: leave it completely stock
                h = this._hmdl = null;
            }
            if (h) {
                clearTimeout(retryGuard);
                try {
                    var parsed = typeof body === 'string' && body ? JSON.parse(body) : {};
                    var out = rules.rewriteRequest(parsed, rules.isRemembered(win.localStorage, h.channelId, Date.now(), RESET_AT), VERSION);
                    h.fallback = out.fallback;
                    h.isPlayback = parsed.IsPlayback === true || parsed.AutoOpenLiveStream === true;
                    if (out.retryAfterDirect) fail(h.channelId, (watch && watch.state.error) || 'player error', false);
                    for (var k in out.headers) this.setRequestHeader(k, out.headers[k]);
                    body = JSON.stringify(out.body);
                } catch (e) { /* send unchanged */ }
            }
            return origSend.call(this, body);
        };
    }

    function boot(tries) {
        if (!api()) {
            if (tries < 120) setTimeout(function () { boot(tries + 1); }, 250);
            return;
        }
        var v = webVersion();
        active = rules.isTestedVersion(v, TESTED);
        if (active) patch();
        report({ Result: 'active', WebVersion: v || 'unknown', Active: active });
    }

    boot(0);
})(typeof window !== 'undefined' ? window : this);
