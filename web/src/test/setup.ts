import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

// Recent Node versions expose an experimental storage global that can leave
// jsdom's window storage undefined. Supply browser-like storage in that case.
for (const name of ['localStorage', 'sessionStorage'] as const) {
  if (!window[name]) {
    const values = new Map<string, string>();
    Object.defineProperty(window, name, {
      configurable: true,
      value: {
        get length() { return values.size; },
        clear: () => values.clear(),
        getItem: (key: string) => values.get(String(key)) ?? null,
        key: (index: number) => [...values.keys()][index] ?? null,
        removeItem: (key: string) => { values.delete(String(key)); },
        setItem: (key: string, value: string) => { values.set(String(key), String(value)); },
      } satisfies Storage,
    });
  }
}

if (!URL.createObjectURL) {
  Object.defineProperty(URL, 'createObjectURL', { configurable: true, value: vi.fn(() => `blob:test-${Math.random()}`) });
}
if (!URL.revokeObjectURL) {
  Object.defineProperty(URL, 'revokeObjectURL', { configurable: true, value: vi.fn() });
}

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});
