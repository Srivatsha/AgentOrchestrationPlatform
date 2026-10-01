// File: setupTests.ts
// Vitest global setup: registers @testing-library/jest-dom's DOM matchers (toBeDisabled,
// toHaveTextContent, etc.) once for the whole suite, per vite.config.ts's own `setupFiles` entry.
// Also explicitly unmounts and clears the DOM after every test (@testing-library/react's own
// auto-cleanup relies on a GLOBAL `afterEach` existing on `globalThis`, which vitest only injects
// when `test.globals: true` is set - this project deliberately keeps globals off, matching
// frontend/console's own vite.config.ts, so cleanup is registered explicitly here instead).
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';
import '@testing-library/jest-dom/vitest';

afterEach(() => {
  cleanup();
});
