import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import { guideRoute, guideRoutes } from './guideRoutes';
import { reminderTargets } from './guideTypes';

describe('guide route inventory', () => {
  it('tracks every application route, with explicit exceptions and pending guides', () => {
    const app = readFileSync('src/App.tsx', 'utf8');
    const paths = [...app.matchAll(/<Route\s+path="([^"]+)"/g)].map((m) => m[1]);
    for (const path of paths) {
      // Login is outside the shared authenticated layout; * redirects to /.
      if (path === '/login' || path === '*') continue;
      // The legacy settings route displays the same Users screen as /admin/users.
      const route = guideRoute(path === '/settings/*' ? '/settings' : path);
      expect(route, `Missing route inventory: ${path}`).toBeDefined();
    }
    // These features are intentionally pending the review after the Reminders stage.
    expect(guideRoutes.filter((route) => !route.available).map((route) => route.path).sort()).toEqual([
      '/admin/audit-programme', '/audits', '/iso-readiness', '/iso-workspace', '/iso27001-readiness', '/reminders/policy', '/tasks/history',
    ].sort());
    expect(guideRoute('/settings/legacy')?.key).toBe('admin-users');
  });
  it('renders each reminder target once using its shared constant', () => {
    const page = readFileSync('src/components/pages/Reminders.tsx', 'utf8');
    for (const key of Object.keys(reminderTargets)) {
      const uses = page.match(new RegExp(`data-guide-target=\\{reminderTargets\\.${key}\\}`, 'g')) ?? [];
      expect(uses, `${key} must have one target`).toHaveLength(1);
    }
  });
});
