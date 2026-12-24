import { defineConfig } from 'vitest/config';

// Tests for core/ and robotCheck.ts. They need no browser.
export default defineConfig({
  test: {
    include: ['tests/**/*.test.ts'],
    environment: 'node',
  },
});
