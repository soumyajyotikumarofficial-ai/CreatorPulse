import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    pool: 'vmThreads',
    fileParallelism: false,
    minWorkers: 1,
    maxWorkers: 1
  }
});
