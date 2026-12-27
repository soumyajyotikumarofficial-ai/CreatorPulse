import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './e2e',
  testMatch: '**/*.e2e.ts',
  timeout: 180_000,
  expect: { timeout: 35_000 },
  use: {
    baseURL: 'http://localhost:14200',
    browserName: 'chromium',
    channel: process.env['PLAYWRIGHT_CHANNEL'] || 'chrome',
    headless: true,
    trace: 'off',
    screenshot: 'off',
    video: 'off'
  },
  workers: 1,
  reporter: 'list'
});
