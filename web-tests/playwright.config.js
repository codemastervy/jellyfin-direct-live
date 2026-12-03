import { defineConfig } from '@playwright/test';

// Runs against the integration server (integration/run.py must have run first).
export default defineConfig({
    testDir: './e2e',
    timeout: 120_000,
    retries: 0,
    reporter: [['list'], ['json', { outputFile: 'e2e-results.json' }]],
    use: { trace: 'retain-on-failure', video: 'retain-on-failure' },
    projects: [
        // Google Chrome, not Playwright's Chromium: Chromium builds have no H.264/AAC.
        { name: 'chrome', use: { browserName: 'chromium', channel: 'chrome', launchOptions: { args: ['--autoplay-policy=no-user-gesture-required'] } } },
        { name: 'webkit', use: { browserName: 'webkit' } }
    ]
});
