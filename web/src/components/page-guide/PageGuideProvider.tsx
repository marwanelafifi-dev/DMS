import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useLocation } from 'react-router-dom';
import { useAuth } from '../../hooks/useAuth';
import { usePageAccess } from '../../hooks/usePageAccess';
import { roleLabel } from '../../utils/roleLabels';
import { guideRoute } from './guideRoutes';
import type { GuideSnapshot, GuideTarget } from './guideTypes';
import type { GuideDefinition, GuideSection } from './guideRegistry';

const PageGuideModal = lazy(() => import('./PageGuideModal').then((m) => ({ default: m.PageGuideModal })));
const GuideHighlight = lazy(() => import('./GuideHighlight').then((m) => ({ default: m.GuideHighlight })));
const STORAGE_PREFIX = 'dms.pageGuides.seen.';
const FEATURE_GUIDE_KEYS = new Set(['iso-workspace', 'iso-readiness', 'iso27001', 'audits', 'history', 'policy', 'programme']);
interface PageGuideContextValue {
  openCurrentGuide: (section?: string) => void;
  hasCurrentGuide: boolean;
  guideUpdated: boolean;
  publish: (snapshot: GuideSnapshot | null) => void;
  setSupportEmail: (email: string | undefined) => void;
}
const PageGuideContext = createContext<PageGuideContextValue | null>(null);
const noop = () => {};
const fallback: PageGuideContextValue = { openCurrentGuide: noop, hasCurrentGuide: false, guideUpdated: false, publish: noop, setSupportEmail: noop };

function readSeen(userId: string): Record<string, number> {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(STORAGE_PREFIX + userId) || '{}');
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
    return Object.fromEntries(Object.entries(parsed).filter(([, value]) => typeof value === 'number' && Number.isFinite(value)));
  } catch { return {}; }
}
function saveSeen(userId: string, key: string, version: number) {
  try { const seen = readSeen(userId); seen[key] = Math.max(seen[key] ?? 0, version); localStorage.setItem(STORAGE_PREFIX + userId, JSON.stringify(seen)); } catch { /* storage can be disabled */ }
}
export function supportContact(email?: string): string {
  const value = email?.trim() ?? '';
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value) && !/(^|@|\.)example\.(com|org|net)$/i.test(value) && !/placeholder|your.?email|test@/i.test(value) ? value : 'your DMS administrator';
}

export function PageGuideProvider({ children }: { children: ReactNode }) {
  const location = useLocation();
  const { user } = useAuth();
  const access = usePageAccess();
  const route = useMemo(() => guideRoute(location.pathname), [location.pathname]);
  const denied = !!route && access !== null && (!!route.access && !access[route.access] || !!route.additionalAccess && !access[route.additionalAccess]);
  const hasCurrentGuide = !!route && access !== null && (denied || !!route.available);
  const [snapshot, setSnapshot] = useState<GuideSnapshot | null>(null);
  const [email, setEmail] = useState<string>();
  const [open, setOpen] = useState(false);
  const [, setSeenRevision] = useState(0);
  const [section, setSection] = useState<string>();
  const [legacy, setLegacy] = useState<{ guide: GuideDefinition; sections: GuideSection[] } | null>(null);
  const [liveBuilder, setLiveBuilder] = useState<typeof import('./remindersGuide').remindersSections>();
  const [featureBuilder, setFeatureBuilder] = useState<typeof import('./featureGuides').featureSections>();
  const [highlight, setHighlight] = useState<{ target: GuideTarget; label: string; buttonKey: string; sectionId: string; scrollTop: number } | null>(null);
  const [restore, setRestore] = useState<{ buttonKey: string; scrollTop: number }>();
  const opener = useRef<HTMLElement | null>(null);
  const identity = useRef('');
  const support = supportContact(email);
  const publish = useCallback((next: GuideSnapshot | null) => setSnapshot(next), []);
  const setSupportEmail = useCallback((next: string | undefined) => setEmail(next), []);
  const seen = user && route ? readSeen(user.userId)[route.key] ?? 0 : 0;
  // Recompute after the guide is acknowledged without storing page state.
  const guideUpdated = !!route && seen > 0 && seen < route.version;

  useEffect(() => {
    setOpen(false); setHighlight(null); setSection(undefined); setLegacy(null); setLiveBuilder(undefined); setFeatureBuilder(undefined);
    if (!route || !route.available || denied || !user || access === null) return;
    const key = `${user.userId}:${route.key}`;
    if (identity.current === key) return;
    identity.current = key;
    if (!readSeen(user.userId)[route.key]) { opener.current = document.activeElement as HTMLElement; setOpen(true); }
  }, [location.pathname, route, user, access, denied]);

  useEffect(() => {
    if (!open || !route || denied) return;
    let cancelled = false;
    if (route.key === 'reminders') {
      import('./remindersGuide').then((module) => { if (!cancelled) setLiveBuilder(() => module.remindersSections); });
    } else if (FEATURE_GUIDE_KEYS.has(route.key)) {
      import('./featureGuides').then((module) => { if (!cancelled) setFeatureBuilder(() => module.featureSections); });
    } else {
      import('./guideRegistry').then((module) => {
        if (cancelled || !access) return;
        const guide = module.guideRegistry.find((item) => item.key === route.key);
        if (guide) setLegacy({ guide, sections: module.selectVisibleSections(guide, access) });
      });
    }
    return () => { cancelled = true; };
  }, [open, route, access, denied]);

  const openCurrentGuide = useCallback((targetSection?: string) => {
    if (!hasCurrentGuide) return;
    opener.current = document.activeElement as HTMLElement;
    setSection(targetSection); setOpen(true);
  }, [hasCurrentGuide]);
  const close = useCallback((restoreFocus = true) => {
    if (user && route && !denied) { saveSeen(user.userId, route.key, route.version); setSeenRevision((n) => n + 1); }
    setOpen(false); setHighlight(null);
    if (restoreFocus) window.setTimeout(() => opener.current?.focus(), 0);
  }, [user, route, denied]);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const element = event.target as HTMLElement | null;
      if (event.key !== '?' || event.ctrlKey || event.altKey || event.metaKey || element?.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(element?.tagName ?? '')) return;
      if (!open && !highlight && hasCurrentGuide) { event.preventDefault(); openCurrentGuide(); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, highlight, hasCurrentGuide, openCurrentGuide]);
  const value = useMemo(() => ({ openCurrentGuide, hasCurrentGuide, guideUpdated, publish, setSupportEmail }), [openCurrentGuide, hasCurrentGuide, guideUpdated, publish, setSupportEmail]);
  const liveSections = denied && route ? [{ id: 'denied', title: route.title, paragraphs: [`You do not have access to ${route.title}. Contact ${support}.`] }] : route && access && featureBuilder ? featureBuilder(route.key, snapshot, access, support) : liveBuilder?.(snapshot, support);
  const startHighlight = (target: GuideTarget, label: string, button: HTMLElement | null) => {
    const sectionId = button?.closest('section')?.id.replace('page-guide-section-', '') || 'right-now';
    setSection(sectionId);
    setHighlight({ target, label, buttonKey: button?.dataset.guideShow || '', sectionId, scrollTop: button?.closest('[data-guide-scroll]')?.scrollTop || 0 });
    setOpen(false);
  };
  return <PageGuideContext.Provider value={value}>
    {children}
    <Suspense fallback={null}>
      {open && route && <PageGuideModal open title={denied ? 'Access denied' : `${route.title} Guide`} role={roleLabel(user?.role ?? 'No Access')} support={support} denied={denied} sections={liveSections ?? legacy?.sections ?? []} loading={!denied && !liveSections && !legacy} restore={restore} initialSection={section ?? (snapshot?.page === 'reminders' && snapshot.state.dialog === 'create' ? 'create' : snapshot?.page === 'reminders' && snapshot.state.dialog === 'details' ? 'details' : snapshot?.page === 'reminders' && snapshot.state.total > 0 && snapshot.state.shown === 0 ? 'troubleshooting' : snapshot?.page === 'history' && snapshot.state.detailsOpen ? 'about-history' : snapshot?.page === 'audit-plan' && snapshot.state.recordOpen ? 'audit-records' : undefined)} onClose={() => { setRestore(undefined); close(); }} onHighlight={startHighlight} />}
      {highlight && <GuideHighlight target={highlight.target} label={highlight.label} onBack={() => { setRestore({ buttonKey: highlight.buttonKey, scrollTop: highlight.scrollTop }); setSection(highlight.sectionId); setHighlight(null); setOpen(true); }} onDone={(clicked) => close(!clicked)} />}
    </Suspense>
  </PageGuideContext.Provider>;
}
export function usePageGuide(): PageGuideContextValue { return useContext(PageGuideContext) ?? fallback; }
export function usePublishGuideState(snapshot: GuideSnapshot | null) {
  const { publish } = usePageGuide();
  useEffect(() => { if (!snapshot) return; publish(snapshot); return () => publish(null); }, [publish, snapshot]);
}
