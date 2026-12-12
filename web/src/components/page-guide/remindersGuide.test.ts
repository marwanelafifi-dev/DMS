import { describe, expect, it, vi } from 'vitest';
import { remindersSections } from './remindersGuide';
import { reminderTargets, type GuideSnapshot } from './guideTypes';

const base: GuideSnapshot = { page: 'reminders', state: { loading: false, total: 3, pending: 2, sent: 1, shown: 3, search: '', filter: 'all', canDelete: false, dialog: null, taskListFailed: false }, actions: [] };
const textOf = (snapshot: GuideSnapshot) => JSON.stringify(remindersSections(snapshot, 'support@company.com'));

describe('Reminders guide', () => {
  it('explains loading instead of showing misleading zero counts', () => {
    expect(textOf({ ...base, state: { ...base.state, loading: true, total: 0 } })).toContain('Loading reminders');
    const loadingAccess = textOf({ ...base, state: { ...base.state, canDelete: null } });
    expect(loadingAccess).toContain('Loading your reminder permissions');
    expect(loadingAccess).not.toContain('does not include Delete Reminders');
  });
  it('shows actual counts, role permissions and the recipient scope', () => {
    const text = textOf(base);
    expect(text).toContain('3 reminders: 2 pending, 1 sent');
    expect(text).toContain('addressed to you');
    expect(text).toContain('does not include Delete Reminders');
    expect(textOf({ ...base, state: { ...base.state, canDelete: true } })).toContain('You can create, send and delete reminders');
  });
  it('distinguishes an empty list from filters and provides only registered fixes', () => {
    const empty = textOf({ ...base, state: { ...base.state, total: 0, shown: 0 } });
    expect(empty).toContain('There are no reminders in your list');
    const action = { label: 'Clear search', run: vi.fn() };
    const sections = remindersSections({ ...base, state: { ...base.state, shown: 0, filter: 'pending', search: 'contract' }, actions: [action] }, 'support');
    expect(JSON.stringify(sections)).toContain('contract');
    expect(sections[0].actions).toEqual([action]);
  });
  it('documents recurring delivery and never asserts an existing item repeats', () => {
    const text = textOf(base);
    expect(text).toContain('adjusted to its last day');
    expect(text).toContain('attempted the one-time reminder');
    expect(text).toContain('does not confirm the person received it');
    expect(text).toContain('repeat setting is not shown');
  });
  it('uses known unique target IDs and avoids banned hedges', () => {
    const text = textOf(base);
    for (const phrase of ['may be available', 'can include', 'when available to', 'depending on your access', 'if available to your account']) expect(text.toLowerCase()).not.toContain(phrase);
    const ids = Object.values(reminderTargets);
    expect(new Set(ids).size).toBe(ids.length);
    for (const section of remindersSections(base, 'support')) for (const step of section.steps ?? []) if (step.target) expect(ids).toContain(step.target);
  });
});
