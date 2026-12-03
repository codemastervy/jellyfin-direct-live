import { expect, test } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const state = JSON.parse(fs.readFileSync(path.join(import.meta.dirname, '..', '..', 'integration', 'state.json'), 'utf8'));
const base = state.base;
const timings = [];

async function login(page) {
    await page.goto(`${base}/web/#/login`);
    const name = page.locator('#txtManualName');
    // the page shows either the manual form or user cards with a "Manual Login" button; wait for one to render
    const manual = page.locator('button:visible', { hasText: /manual login/i });
    await name.or(manual).first().waitFor({ state: 'visible', timeout: 60_000 });
    if (!(await name.isVisible())) {
        await manual.first().click();
    }
    await name.waitFor({ state: 'visible' });
    await name.fill(state.user);
    await page.locator('#txtManualPassword').fill(state.password);
    await page.locator('.manualLoginForm .button-submit').click();
    await page.waitForURL(/#\/home/);
}

/** Press play on a channel and wait for moving video. Returns ms from click to first frame, and the stream hosts used. */
async function play(page, channelId) {
    const hosts = [];
    page.on('request', (r) => {
        const u = new URL(r.url());
        if (u.port === '8081' || u.port === '8082') hosts.push(u.port);
    });
    await page.goto(`${base}/web/#/details?id=${channelId}`);
    const btn = page.locator('.detailButton.btnPlay, button.btnPlay').first();
    await btn.waitFor({ state: 'visible' });
    const t0 = Date.now();
    await btn.click();
    await page.waitForFunction(() => {
        const v = document.querySelector('video');
        return v && v.currentTime > 0.5 && !v.paused;
    }, null, { timeout: 60_000 });
    return { ms: Date.now() - t0, hosts };
}

test.afterAll(async ({ browserName }) => {
    fs.writeFileSync(path.join(import.meta.dirname, '..', `timings-${browserName}.json`), JSON.stringify(timings, null, 2));
});

test.skip(!state.injected, 'File Transformation is not installed in the integration server');

test('a channel that allows CORS plays directly from the stream', async ({ page, browserName }) => {
    await login(page);
    const r = await play(page, state.channels['CORS Allowed']);
    timings.push({ browser: browserName, channel: 'CORS Allowed', ms: r.ms });
    expect(r.hosts).toContain('8081');
    await expect(page.getByText('Switching to server playback')).toHaveCount(0);
});

test('a channel that blocks CORS switches to server playback and is remembered', async ({ page, browserName }) => {
    await login(page);
    const r = await play(page, state.channels['CORS Blocked']);
    timings.push({ browser: browserName, channel: 'CORS Blocked (fallback)', ms: r.ms });
    expect(r.hosts).toContain('8082');
    const remembered = await page.evaluate(() => Object.keys(localStorage).filter((k) => k.startsWith('hmdl:fail:')));
    expect(remembered.length).toBe(1);

    // second time: straight to the server, the blocked stream is not even tried
    await page.goto(`${base}/web/#/home`);
    const again = await play(page, state.channels['CORS Blocked']);
    timings.push({ browser: browserName, channel: 'CORS Blocked (remembered)', ms: again.ms });
    expect(again.hosts).not.toContain('8082');
});
