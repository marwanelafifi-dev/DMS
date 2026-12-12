import * as Dialog from '@radix-ui/react-dialog';
import { X } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Button } from '../ui';
import { preventModalOutsideDismiss } from '../ui/ModalOverlay';
import type { LiveGuideSection, GuideTarget } from './guideTypes';

interface Props {
  open: boolean; title: string; role: string; support: string; denied: boolean; loading: boolean;
  sections: LiveGuideSection[]; initialSection?: string; onClose: () => void;
  restore?: { buttonKey: string; scrollTop: number };
  onHighlight: (target: GuideTarget, label: string, button: HTMLElement | null) => void;
}
function formatted(text: string): ReactNode {
  return text.split(/(\*\*[^*]+\*\*)/g).map((part, index) => part.startsWith('**') && part.endsWith('**') ? <strong key={index}>{part.slice(2, -2)}</strong> : part);
}
function available(id: GuideTarget) {
  const element = document.querySelector<HTMLElement>(`[data-guide-target="${id}"]`);
  if (!element || !element.isConnected || !element.getClientRects().length || element.matches(':disabled') || element.closest('[inert], [aria-disabled="true"]')) return false;
  const style = window.getComputedStyle(element);
  if (style.visibility === 'hidden' || style.display === 'none') return false;
  const overlays = [...document.querySelectorAll<HTMLElement>('[data-modal-overlay="true"]')];
  const topOverlay = overlays.at(-1);
  return !topOverlay || topOverlay.contains(element);
}
export function PageGuideModal({ open, title, role, support, denied, loading, sections, initialSection, restore, onClose, onHighlight }: Props) {
  const [active, setActive] = useState(initialSection || sections[0]?.id || '');
  const scroller = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const id = initialSection && sections.some((s) => s.id === initialSection) ? initialSection : sections[0]?.id;
    if (id) { setActive(id); requestAnimationFrame(() => {
      if (restore && scroller.current) { scroller.current.scrollTop = restore.scrollTop; scroller.current.querySelector<HTMLElement>(`[data-guide-show="${restore.buttonKey}"]`)?.focus(); }
      else document.getElementById(`page-guide-section-${id}`)?.scrollIntoView?.({ block: 'start' });
    }); }
  }, [initialSection, loading]); // Sections change when the live page changes; preserve the reader's position.
  const go = (id: string) => {
    setActive(id);
    const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
    document.getElementById(`page-guide-section-${id}`)?.scrollIntoView?.({ behavior: reduced ? 'auto' : 'smooth', block: 'start' });
  };
  const syncScroll = () => {
    const top = scroller.current?.getBoundingClientRect().top ?? 0;
    const visible = sections.filter((s) => (document.getElementById(`page-guide-section-${s.id}`)?.getBoundingClientRect().top ?? Infinity) <= top + 60);
    if (visible.length) setActive(visible[visible.length - 1].id);
  };
  return <Dialog.Root open={open} onOpenChange={(next) => { if (!next) onClose(); }}>
    <Dialog.Portal><Dialog.Overlay className="fixed inset-0 z-[100] bg-slate-950/55" />
      <Dialog.Content data-page-guide-open onPointerDownOutside={preventModalOutsideDismiss} onInteractOutside={preventModalOutsideDismiss} onCloseAutoFocus={(event) => event.preventDefault()} className="fixed left-1/2 top-1/2 z-[101] flex max-h-[88vh] w-[calc(100%-2rem)] max-w-[900px] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[10px] border border-[#dbe2ec] bg-white shadow-2xl outline-none dark:border-white/10 dark:bg-slate-900">
        <div className="flex items-start justify-between gap-4 border-b border-[#e2e8f0] px-5 py-4 dark:border-white/10 sm:px-7">
          <div><Dialog.Title className="page-heading" style={{ color: 'inherit' }}>{title}</Dialog.Title><Dialog.Description className="page-subtitle">{denied ? 'Access information' : `Guidance for your access: ${role}`}</Dialog.Description></div>
          <Dialog.Close asChild><button type="button" aria-label="Close page guide" className="rounded-md p-2 text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800"><X className="h-5 w-5" /></button></Dialog.Close>
        </div>
        <div data-guide-scroll ref={scroller} onScroll={syncScroll} className="min-h-0 flex-1 overflow-y-auto"><div className="grid gap-6 px-5 py-5 sm:px-7 lg:grid-cols-[12.5rem_minmax(0,1fr)]">
          {!denied && <aside className="lg:sticky lg:top-0 lg:self-start"><p className="mb-2 text-xs font-semibold uppercase text-slate-500">On this page</p><select aria-label="On this page" className="w-full rounded border p-2 dark:bg-slate-800 lg:hidden" value={active} onChange={(e) => go(e.target.value)}>{sections.map((s) => <option key={s.id} value={s.id}>{s.title}</option>)}</select><nav aria-label="On this page" className="hidden flex-col gap-1 lg:flex">{sections.map((s) => <button key={s.id} type="button" aria-current={active === s.id ? 'true' : undefined} onClick={() => go(s.id)} className={`rounded px-3 py-2 text-left text-sm ${active === s.id ? 'bg-blue-100 font-semibold dark:bg-blue-950' : 'hover:bg-slate-100 dark:hover:bg-slate-800'}`}>{s.title}</button>)}</nav></aside>}
          <div className="min-w-0 space-y-8">{loading && <p>Loading guide…</p>}{sections.map((s) => <section id={`page-guide-section-${s.id}`} key={s.id} className="scroll-mt-6" onFocus={() => setActive(s.id)}>
            <h2 className="section-heading" style={{ color: 'inherit' }}>{s.title}</h2>
            {s.paragraphs?.map((p, i) => <p key={i} className="mt-2 leading-6 text-slate-700 dark:text-slate-200">{formatted(p)}</p>)}
            {s.steps && <ol className="mt-3 list-decimal space-y-3 pl-5">{s.steps.map((step, i) => <li key={i}>{formatted(step.text)} {step.target && (available(step.target) ? <button data-guide-show={`${s.id}-${i}`} type="button" className="font-semibold text-blue-700 underline dark:text-blue-300" onClick={(e) => onHighlight(step.target!, step.text.replace(/\*\*/g, ''), e.currentTarget)}>Show me</button> : step.hint && <span className="text-sm text-slate-500">{step.hint}</span>)}</li>)}</ol>}
            {s.bullets && <ul className="mt-3 list-disc space-y-2 pl-5">{s.bullets.map((b, i) => <li key={i}>{formatted(b)}</li>)}</ul>}
            {s.media?.map((m) => <figure key={m.src} className="mt-4"><img src={m.src} alt={m.alt} className="max-w-full rounded border" />{m.caption && <figcaption>{m.caption}</figcaption>}</figure>)}
            {s.actions && <div className="mt-3 flex flex-wrap gap-2">{s.actions.map((action) => <Button key={action.label} type="button" variant="secondary" onClick={() => { action.run(); onClose(); }}>{action.label}</Button>)}</div>}
          </section>)}</div>
        </div></div>
        <div className="flex items-center justify-between gap-3 border-t border-[#e2e8f0] bg-slate-50 px-5 py-3 dark:border-white/10 dark:bg-slate-950 sm:px-7">{!denied && <span className="text-sm">Still stuck? Ask the AI Assistant or contact {support}.</span>}<Button type="button" onClick={onClose}>Got it</Button></div>
      </Dialog.Content></Dialog.Portal>
  </Dialog.Root>;
}
