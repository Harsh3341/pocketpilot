import { useEffect, useRef, useState } from 'react';
import { PanelRight, X } from 'lucide-react';
import { RightPanel } from './RightPanel';

const DESKTOP_QUERY = '(min-width: 1280px)';

/** Keeps the full changes/files inspector available on compact windows as a dismissible drawer. */
export function ResponsiveInspector() {
  const [isDesktop, setIsDesktop] = useState(() => window.matchMedia(DESKTOP_QUERY).matches);
  const [isOpen, setIsOpen] = useState(false);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const closeRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const media = window.matchMedia(DESKTOP_QUERY);
    const update = () => {
      setIsDesktop(media.matches);
      if (media.matches) setIsOpen(false);
    };
    media.addEventListener('change', update);
    return () => media.removeEventListener('change', update);
  }, []);

  useEffect(() => {
    if (!isOpen || isDesktop) return;
    closeRef.current?.focus();
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        setIsOpen(false);
        requestAnimationFrame(() => triggerRef.current?.focus());
      } else if (event.key === 'Tab') {
        const dialog = document.querySelector<HTMLElement>('[aria-label="Changes and files inspector"]');
        const focusable = dialog?.querySelectorAll<HTMLElement>(
          'button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])',
        );
        if (!focusable?.length) return;
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        if (event.shiftKey && document.activeElement === first) {
          event.preventDefault();
          last.focus();
        } else if (!event.shiftKey && document.activeElement === last) {
          event.preventDefault();
          first.focus();
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [isOpen, isDesktop]);

  if (isDesktop) return <RightPanel />;

  return (
    <>
      <button
        ref={triggerRef}
        type="button"
        onClick={() => setIsOpen(true)}
        aria-haspopup="dialog"
        aria-expanded={isOpen}
        className="fixed right-3 top-14 z-30 inline-flex items-center gap-1.5 rounded-full border border-zinc-700 bg-zinc-900/95 px-3 py-2 text-xs font-medium text-zinc-200 shadow-lg hover:border-indigo-400/60 hover:text-white xl:hidden"
      >
        <PanelRight className="h-3.5 w-3.5" />
        Changes & files
      </button>

      {isOpen && (
        <div
          className="fixed inset-0 z-50 flex justify-end bg-black/60 xl:hidden"
          onMouseDown={(event) => {
            if (event.target === event.currentTarget) {
              setIsOpen(false);
              requestAnimationFrame(() => triggerRef.current?.focus());
            }
          }}
        >
          <section
            role="dialog"
            aria-modal="true"
            aria-label="Changes and files inspector"
            className="flex h-full w-[min(92vw,460px)] flex-col border-l border-zinc-700 bg-zinc-950 shadow-2xl"
          >
            <div className="flex shrink-0 items-center justify-between border-b border-zinc-800 px-3 py-2">
              <span className="text-xs font-semibold text-zinc-200">Context inspector</span>
              <button
                ref={closeRef}
                type="button"
                onClick={() => {
                  setIsOpen(false);
                  requestAnimationFrame(() => triggerRef.current?.focus());
                }}
                aria-label="Close context inspector"
                className="rounded p-1.5 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="inspector-drawer-panel min-h-0 flex-1 overflow-hidden">
              <RightPanel />
            </div>
          </section>
        </div>
      )}
    </>
  );
}
