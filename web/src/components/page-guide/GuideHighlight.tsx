import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import type { GuideTarget } from './guideTypes';

export function GuideHighlight({ target, label, onBack, onDone }: { target: GuideTarget; label: string; onBack: () => void; onDone: (clicked?: boolean) => void }) {
  const [rect, setRect] = useState<DOMRect | null>(null);
  const callout = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const element = document.querySelector<HTMLElement>(`[data-guide-target="${target}"]`);
    if (!element) { onBack(); return; }
    const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
    element.scrollIntoView?.({ behavior: reduced ? 'auto' : 'smooth', block: 'center' });
    const update = () => setRect(element.getBoundingClientRect());
    update();
    window.addEventListener('resize', update);
    window.addEventListener('scroll', update, true);
    const click = () => onDone(true);
    element.addEventListener('click', click, { once: true });
    const frame = requestAnimationFrame(() => callout.current?.focus());
    return () => { window.removeEventListener('resize', update); window.removeEventListener('scroll', update, true); element.removeEventListener('click', click); cancelAnimationFrame(frame); };
  }, [target]);
  useEffect(() => {
    const key = (event: KeyboardEvent) => { if (event.key === 'Escape') { event.preventDefault(); event.stopImmediatePropagation(); onBack(); } };
    window.addEventListener('keydown', key, true);
    return () => window.removeEventListener('keydown', key, true);
  }, [onBack]);
  if (!rect) return null;
  const top = Math.max(0, rect.top), left = Math.max(0, rect.left), bottom = Math.min(window.innerHeight, rect.bottom), right = Math.min(window.innerWidth, rect.right);
  const panels = [
    { top: 0, left: 0, width: '100%', height: top },
    { top, left: 0, width: left, height: Math.max(0, bottom - top) },
    { top, left: right, right: 0, height: Math.max(0, bottom - top) },
    { top: bottom, left: 0, width: '100%', bottom: 0 },
  ];
  const above = bottom + 180 > window.innerHeight;
  return createPortal(<div data-page-guide-highlight className="fixed inset-0 z-[110] pointer-events-none">
    {panels.map((style, i) => <div key={i} onClick={() => onDone()} className="pointer-events-auto absolute bg-slate-950/65" style={style} />)}
    <div aria-hidden="true" className="absolute rounded outline outline-4 outline-offset-2 outline-blue-500" style={{ top, left, width: right - left, height: bottom - top }} />
    <div ref={callout} tabIndex={-1} role="dialog" aria-label="Highlighted control" className="pointer-events-auto fixed bottom-0 left-0 right-0 rounded-t-lg bg-white p-4 text-slate-900 shadow-xl outline-none dark:bg-slate-800 dark:text-white sm:bottom-auto sm:right-auto sm:w-80 sm:rounded-lg" style={window.innerWidth >= 640 ? { top: above ? Math.max(8, top - 155) : bottom + 12, left: Math.max(8, Math.min(left, window.innerWidth - 328)) } : undefined}>
      <p className="font-semibold">Highlighted control</p><p className="mt-1 text-sm">{label}</p>
      <div className="mt-3 flex gap-3"><button type="button" className="rounded bg-blue-700 px-3 py-2 text-white" onClick={onBack}>Back to guide</button><button type="button" className="rounded border px-3 py-2" onClick={() => onDone()}>Done</button></div>
    </div><div className="sr-only" aria-live="polite">Highlighted: {label}</div>
  </div>, document.body);
}
