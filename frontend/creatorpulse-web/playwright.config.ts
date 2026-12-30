import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './e2e',
  testMatch: '**/*.e2e.ts',
  timeout: 600_000,
  expect: { timeout: 90_000 },
  use: {trace:'off',screenshot:'off',video:'off'},
  workers: 1,
  reporter: 'list'
});
