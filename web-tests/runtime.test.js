import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

// Runs the whole script against a small fake of the page: no browser, no server.
const source = fs.readFileSync(path.join(import.meta.dirname, '../src/Jellyfin.Plugin.HomeMediaDirectLive/Web/web.js'), 'utf8')
    .replace('__HMDL_VERSION__', '2')
    .replace('__HMDL_TESTED__', '["12.4."]')
    .replace('__HMDL_RESET__', '0');

const CHANNEL = '0f8fad5bd9cb469fa16570867728950e';
const direct = { MediaSources: [{ Id: 'hmdlabc', Container: 'm3u8', SupportsDirectPlay: true }] };

function page() {
    const sent = [];
    const stored = new Map();
    let video = null;

    class FakeXHR {
        constructor() { this.headers = {}; this.handlers = []; this.responseType = ''; }
        open(method, url) { this.url = url; }
        setRequestHeader(k, v) { this.headers[k] = v; }
        addEventListener(_, h) { this.handlers.push(h); }
        send(body) { this.body = body; sent.push(this); }
        get response() { return this.text; }
        get responseText() { return this.text; }
        answer(json) {
            this.text = JSON.stringify(json);
            this.readyState = 4;
            this.status = 200;
            this.handlers.forEach((h) => h());
        }
    }

    const w = {
        XMLHttpRequest: FakeXHR,
        ApiClient: { appVersion: () => '12.4.0', getUrl: (p) => 'http://jf/' + p, accessToken: () => 't' },
        localStorage: { getItem: (k) => stored.get(k) ?? null, setItem: (k, v) => stored.set(k, v), removeItem: (k) => stored.delete(k) },
    };
    const document = {
        querySelector: () => video,
        createElement: () => ({ style: {}, setAttribute() {} }),
        body: { appendChild() {} },
    };
    vm.runInNewContext(source, {
        window: w, document, setInterval, clearInterval, setTimeout, clearTimeout, Date, JSON, Object, Number, String, Array,
    });

    return {
        stored,
        reports: () => sent.filter((x) => x.url.endsWith('/Report')).map((x) => JSON.parse(x.body)).filter((r) => r.Result === 'fallback'),
        request(body) {
            const x = new w.XMLHttpRequest();
            x.open('POST', `http://jf/Items/${CHANNEL}/PlaybackInfo?x=1`);
            x.send(JSON.stringify(body));
            return x;
        },
        showVideo() {
            const on = {};
            video = {
                isConnected: true, currentTime: 0, on,
                addEventListener: (k, h) => { on[k] = h; },
                removeEventListener: (k) => { delete on[k]; },
                getAttribute: () => 'blob:x', removeAttribute() {}, pause() {}, load() {},
            };
            return video;
        },
    };
}

describe('the script in a page', () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    function start(p) {
        const x = p.request({ IsPlayback: true, AutoOpenLiveStream: true });
        expect(x.headers['X-HMDL-Ready']).toBe('2');
        x.answer(direct);
        return p.showVideo();
    }

    it('counts one failure when a timeout is followed by the retry of jellyfin-web', () => {
        const p = page();
        start(p);
        vi.advanceTimersByTime(8500);
        expect(p.reports()).toHaveLength(1);
        const retry = p.request({ EnableDirectPlay: false, MediaSourceId: 'hmdlabc' });
        expect(retry.headers['X-HMDL-Fallback']).toBe('1');
        expect(p.reports()).toHaveLength(1);
        expect(p.reports()[0].Reason).toBe('no first frame in 8 s');
    });

    it('does not blame the channel when the viewer leaves early', () => {
        const p = page();
        const v = start(p);
        vi.advanceTimersByTime(2000);
        v.isConnected = false;
        vi.advanceTimersByTime(20_000);
        expect(p.reports()).toHaveLength(0);
        expect(p.stored.size).toBe(0);
    });

    it('does not count time spent paused', () => {
        const p = page();
        const v = start(p);
        vi.advanceTimersByTime(2000);
        v.on.pause();
        vi.advanceTimersByTime(60_000);
        expect(p.reports()).toHaveLength(0);
        v.on.play();
        vi.advanceTimersByTime(5000);
        expect(p.reports()).toHaveLength(0);
        vi.advanceTimersByTime(2000);
        expect(p.reports()).toHaveLength(1);
    });

    it('goes straight to the server for a remembered channel', () => {
        const p = page();
        start(p);
        vi.advanceTimersByTime(8500);
        const again = p.request({ IsPlayback: true });
        expect(again.headers['X-HMDL-Fallback']).toBe('1');
    });
});
