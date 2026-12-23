import { createRequire } from 'node:module';
import { describe, expect, it } from 'vitest';

const require = createRequire(import.meta.url);
const rules = require('../src/Jellyfin.Plugin.HomeMediaDirectLive/Web/web.js');

function memoryStorage() {
    const m = new Map();
    return {
        getItem: (k) => (m.has(k) ? m.get(k) : null),
        setItem: (k, v) => m.set(k, String(v)),
        removeItem: (k) => m.delete(k),
        size: () => m.size
    };
}

const webProfile = () => ({
    DirectPlayProfiles: [
        { Container: 'mp4', Type: 'Video', VideoCodec: 'h264' },
        { Container: 'hls', Type: 'Video', VideoCodec: 'h264', AudioCodec: 'aac' }
    ]
});

describe('version gate', () => {
    it('activates only on tested jellyfin-web versions', () => {
        expect(rules.isTestedVersion('12.4.0', ['12.4.'])).toBe(true);
        expect(rules.isTestedVersion('12.4.3', ['12.4.'])).toBe(true);
        expect(rules.isTestedVersion('12.5.0', ['12.4.'])).toBe(false);
        expect(rules.isTestedVersion('112.4.0', ['12.4.'])).toBe(false);
        expect(rules.isTestedVersion(null, ['12.4.'])).toBe(false);
        expect(rules.isTestedVersion('12.4.0', [])).toBe(false);
    });
});

describe('only with the web video player', () => {
    it('is used in a normal browser', () => {
        expect(rules.usesWebVideoPlayer({})).toBe(true);
    });

    it('Jellyfin Android: only when its native ExoPlayer and external player are off', () => {
        const on = { isEnabled: () => true };
        const off = { isEnabled: () => false };
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, NativePlayer: on })).toBe(false);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, NativePlayer: off, ExternalPlayer: on })).toBe(false);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, NativePlayer: off, ExternalPlayer: off })).toBe(true);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, NativePlayer: off })).toBe(true);
    });

    it('Jellyfin iOS: only when its native video player is off', () => {
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, ExpoAppSettings: { isNativeVideoPlayerEnabled: true } })).toBe(false);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, ExpoAppSettings: { isNativeVideoPlayerEnabled: false } })).toBe(true);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, ExpoAppSettings: {} })).toBe(false);
    });

    it('an unknown app shell, or one that throws, stays stock', () => {
        expect(rules.usesWebVideoPlayer({ NativeShell: {} })).toBe(false);
        expect(rules.usesWebVideoPlayer({ NativeShell: {}, NativePlayer: { isEnabled() { throw new Error('x'); } } })).toBe(false);
    });
});

describe('remembering failed channels', () => {
    it('remembers per channel for 7 days, then forgets', () => {
        const s = memoryStorage();
        const now = 1_000_000;
        rules.remember(s, 'ABCDEF01-2345-6789-abcd-ef0123456789', now);
        expect(rules.isRemembered(s, 'abcdef0123456789abcdef0123456789', now + 1000)).toBe(true);
        expect(rules.isRemembered(s, 'ffffffffffffffffffffffffffffffff', now + 1000)).toBe(false);
        expect(rules.isRemembered(s, 'abcdef0123456789abcdef0123456789', now + rules.REMEMBER_MS + 1)).toBe(false);
        expect(s.size()).toBe(0);
    });

    it('survives blocked storage', () => {
        const blocked = { getItem() { throw new Error('blocked'); }, setItem() { throw new Error('blocked'); }, removeItem() {} };
        expect(() => rules.remember(blocked, 'x', 1)).not.toThrow();
        expect(rules.isRemembered(blocked, 'x', 1)).toBe(false);
    });
});

describe('PlaybackInfo request rewriting', () => {
    it('always sends the ready header with the script version', () => {
        const r = rules.rewriteRequest({ DeviceProfile: webProfile() }, false, '1');
        expect(r.headers['X-HMDL-Ready']).toBe('1');
        expect(r.headers['X-HMDL-Fallback']).toBeUndefined();
    });

    it('adds a codec-free m3u8 profile next to the hls one', () => {
        const r = rules.rewriteRequest({ DeviceProfile: webProfile() }, false, '1');
        expect(r.body.DeviceProfile.DirectPlayProfiles).toContainEqual({ Container: 'm3u8', Type: 'Video' });
        expect(r.body.DeviceProfile.DirectPlayProfiles).toHaveLength(3);
    });

    it('adds no m3u8 profile when the browser has no HLS direct play', () => {
        const r = rules.rewriteRequest({ DeviceProfile: { DirectPlayProfiles: [{ Container: 'mp4', Type: 'Video' }] } }, false, '1');
        expect(r.body.DeviceProfile.DirectPlayProfiles).toHaveLength(1);
    });

    it('asks for the normal path for remembered channels', () => {
        const r = rules.rewriteRequest({ DeviceProfile: webProfile() }, true, '1');
        expect(r.headers['X-HMDL-Fallback']).toBe('1');
        expect(r.fallback).toBe(true);
        expect(r.body.DeviceProfile.DirectPlayProfiles).toHaveLength(2);
    });

    it("turns jellyfin-web's retry after a failed direct attempt into a normal start", () => {
        const r = rules.rewriteRequest({ EnableDirectPlay: false, MediaSourceId: 'hmdl123', LiveStreamId: 'x', DeviceProfile: webProfile() }, false, '1');
        expect(r.retryAfterDirect).toBe(true);
        expect(r.headers['X-HMDL-Fallback']).toBe('1');
        expect(r.body.MediaSourceId).toBeUndefined();
        expect(r.body.LiveStreamId).toBeUndefined();
        expect(r.body.AutoOpenLiveStream).toBe(true);
    });

    it('leaves other sources in a retry alone', () => {
        const r = rules.rewriteRequest({ EnableDirectPlay: false, MediaSourceId: 'abc' }, false, '1');
        expect(r.retryAfterDirect).toBe(false);
        expect(r.body.MediaSourceId).toBe('abc');
        expect(r.headers['X-HMDL-Fallback']).toBe('1');
    });

    it('does not change the caller\'s object', () => {
        const body = { DeviceProfile: webProfile() };
        rules.rewriteRequest(body, false, '1');
        expect(body.DeviceProfile.DirectPlayProfiles).toHaveLength(2);
    });
});

describe('PlaybackInfo response rewriting', () => {
    it('shows our source as hls with transcoding allowed so the web retry can run', () => {
        const json = { MediaSources: [{ Id: 'hmdlabc', Container: 'm3u8', SupportsDirectPlay: true, SupportsTranscoding: false }, { Id: 'normal', Container: 'hls' }] };
        const direct = rules.rewriteResponse(json);
        expect(direct.Id).toBe('hmdlabc');
        expect(json.MediaSources[0].Container).toBe('hls');
        expect(json.MediaSources[0].SupportsTranscoding).toBe(true);
        expect(json.MediaSources[1]).toEqual({ Id: 'normal', Container: 'hls' });
    });

    it('is not a direct start when our source is not first or not direct-playable', () => {
        expect(rules.rewriteResponse({ MediaSources: [{ Id: 'normal' }, { Id: 'hmdlabc', SupportsDirectPlay: true }] })).toBeNull();
        expect(rules.rewriteResponse({ MediaSources: [{ Id: 'hmdlabc', SupportsDirectPlay: false }] })).toBeNull();
        expect(rules.rewriteResponse({})).toBeNull();
    });
});

describe('failure rules', () => {
    const start = 100_000;

    it('fails on any player error', () => {
        expect(rules.evaluate({ start, error: 'player error' }, start + 10)).toBe('fail:player error');
    });

    it('fails without a first frame within 8 s', () => {
        expect(rules.evaluate({ start }, start + 7999)).toBe('pending');
        expect(rules.evaluate({ start }, start + 8001)).toBe('fail:no first frame in 8 s');
    });

    it('fails on a stall over 8 s in the first 30 s', () => {
        const s = { start, firstFrame: start + 2000, stallStart: start + 10_000 };
        expect(rules.evaluate(s, start + 17_000)).toBe('pending');
        expect(rules.evaluate(s, start + 18_001)).toBe('fail:stalled over 8 s');
    });

    it('ignores stalls that start after the first 30 s', () => {
        const s = { start, firstFrame: start + 2000, stallStart: start + 31_000 };
        expect(rules.evaluate(s, start + 45_000)).toBe('ok');
    });

    it('is ok after 30 s of playing without a stall', () => {
        expect(rules.evaluate({ start, firstFrame: start + 1500 }, start + 20_000)).toBe('pending');
        expect(rules.evaluate({ start, firstFrame: start + 1500 }, start + 30_001)).toBe('ok');
    });
});

describe('not the stream\'s fault', () => {
    const start = 100_000;

    it('leaving the player before the first frame is not a failure', () => {
        expect(rules.evaluate({ start, gone: true }, start + 9000)).toBe('ok');
        expect(rules.evaluate({ start, gone: true, error: 'player error' }, start + 10)).toBe('fail:player error');
    });

    it('a paused start waits', () => {
        expect(rules.evaluate({ start, paused: true }, start + 60_000)).toBe('pending');
    });
});

describe('try failed channels again', () => {
    const storage = () => {
        const m = new Map();
        return { getItem: (k) => m.get(k) ?? null, setItem: (k, v) => m.set(k, v), removeItem: (k) => m.delete(k) };
    };

    it('forgets failures from before the reset and keeps later ones', () => {
        const s = storage();
        rules.remember(s, 'a', 1000);
        rules.remember(s, 'b', 3000);
        expect(rules.isRemembered(s, 'a', 4000, 2000)).toBe(false);
        expect(rules.isRemembered(s, 'b', 4000, 2000)).toBe(true);
        expect(rules.isRemembered(s, 'b', 4000, 0)).toBe(true);
    });
});

describe('finding the player', () => {
    it('prefers the jellyfin-web player over other videos', () => {
        const doc = { querySelector: (q) => (q === 'video.htmlvideoplayer' ? 'player' : 'trailer') };
        expect(rules.findVideo(doc)).toBe('player');
        expect(rules.findVideo({ querySelector: (q) => (q === 'video' ? 'any' : null) })).toBe('any');
    });
});
