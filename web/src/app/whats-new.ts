import { Component, DestroyRef, inject, signal } from '@angular/core';
import { UPDATES, Update } from './whats-new-updates';

const KEY = '11ol.whatsNew.seen';
/** A browser that has never been here sees only updates this recent. */
const NEW_VISITOR_DAYS = 7;
/** Titles shown before Read more. */
export const SHOW_FIRST = 3;
const ID = /^\d{4}-\d{2}-\d{2}\.\d{2}$/;

function readSeen(): string | null {
  try {
    const v = localStorage.getItem(KEY);
    return v && ID.test(v) ? v : null;
  } catch {
    return null; // storage can be blocked (private mode): it simply shows again next time
  }
}

function writeSeen(id: string): void {
  try {
    localStorage.setItem(KEY, id);
  } catch {
    /* see readSeen */
  }
}

/** Valid updates, newest first. */
export function sorted(all: readonly Update[]): Update[] {
  return all.filter(u => ID.test(u.id)).sort((a, b) => (a.id < b.id ? 1 : -1));
}

/** What to show: everything newer than the last update this browser saw, or the last week's for a first visit. */
export function freshUpdates(all: readonly Update[], seen: string | null, now = Date.now()): Update[] {
  const list = sorted(all);
  if (seen) return list.filter(u => u.id > seen);
  const since = new Date(now - NEW_VISITOR_DAYS * 864e5).toISOString().slice(0, 10);
  return list.filter(u => u.id.slice(0, 10) >= since);
}

/**
 * "What's new": slides down from the top when there are updates since this browser's last visit.
 * Read more opens the full list in place. Got it, the X, Escape or a swipe up puts it away until
 * something new is added. Only the newest id it has shown is kept, in local storage; nothing is sent.
 */
@Component({
  selector: 'app-whats-new',
  template: `
    @if (visible()) {
      <section
        class="wn"
        [class.in]="shown()"
        [class.open]="open()"
        [class.drag]="dragY() !== null"
        [style.transform]="dragY() !== null ? 'translate(-50%, ' + dragY() + 'px)' : null"
        role="region"
        aria-labelledby="wn-title"
        (keydown.escape)="dismiss()"
        (pointerdown)="grab($event)"
        (pointermove)="drag($event)"
        (pointerup)="release()"
        (pointercancel)="release()"
      >
        <div class="grip" aria-hidden="true"></div>
        <div class="head">
          <h2 id="wn-title">{{ returning ? 'New since your last visit' : 'Recently added' }}</h2>
          <button type="button" class="close" aria-label="Dismiss what’s new" (click)="dismiss()">×</button>
        </div>
        <ul id="wn-list">
          @for (u of fresh; track u.id; let i = $index) {
            @if (open() || i < showFirst) {
              <li>
                <b>{{ u.title }}</b>
                @if (open()) {
                  <div class="detail">{{ u.text }} <time [attr.datetime]="u.id.slice(0, 10)">{{ day(u.id) }}</time></div>
                }
              </li>
            }
          }
        </ul>
        <div class="actions">
          @if (!open() && fresh.length > showFirst) {
            <span class="count" aria-hidden="true">+{{ fresh.length - showFirst }} more</span>
          }
          <button type="button" class="more" aria-controls="wn-list" [attr.aria-expanded]="open()" (click)="toggle()">
            {{ open() ? 'Show less' : 'Read more' }}
          </button>
          <button type="button" class="ok" (click)="dismiss()">Got it</button>
        </div>
      </section>
    }
  `,
  styles: `
    :host {
      --wn-bg: var(--surface, var(--card, #fff));
      --wn-text: var(--text, var(--ink, #1b1b1b));
      --wn-muted: var(--text-muted, var(--soft, #555));
      --wn-line: var(--border, var(--line, #ccc));
      --wn-accent: var(--primary, var(--accent, #2457d6));
    }
    .wn {
      position: fixed; z-index: 1000; top: calc(10px + env(safe-area-inset-top, 0px)); left: 50%;
      width: min(34rem, calc(100% - 20px)); max-height: calc(100dvh - 20px - env(safe-area-inset-top, 0px));
      display: flex; flex-direction: column; overflow: hidden; box-sizing: border-box;
      padding: 6px 18px 16px; color: var(--wn-text);
      /* Translucent, in the app's own colors: the page shows softly through it. */
      background: color-mix(in srgb, var(--wn-bg) 80%, transparent);
      -webkit-backdrop-filter: blur(14px) saturate(1.4); backdrop-filter: blur(14px) saturate(1.4);
      border: 1px solid var(--wn-line); border-top: 3px solid var(--wn-accent); border-radius: 14px;
      box-shadow: 0 18px 40px rgb(0 0 0 / 0.28); font-size: 16px; line-height: 1.45; touch-action: none;
      transform: translate(-50%, calc(-100% - 30px)); transition: transform 0.35s cubic-bezier(0.2, 0.8, 0.2, 1);
    }
    .wn.in { transform: translate(-50%, 0); }
    .wn.drag { transition: none; }
    .grip { width: 42px; height: 5px; margin: 2px auto 8px; border-radius: 3px; background: var(--wn-line); cursor: grab; }
    .head { display: flex; align-items: center; justify-content: space-between; gap: 12px; cursor: grab; }
    h2 { font-size: 18px; margin: 0; }
    button {
      font: inherit; color: var(--wn-text); background: none; border: 1px solid var(--wn-line);
      border-radius: 8px; min-height: 44px; padding: 0 16px; cursor: pointer;
    }
    button:focus-visible { outline: 2px solid var(--focus, var(--wn-accent)); outline-offset: 2px; }
    .close { border: 0; min-width: 44px; padding: 0; font-size: 26px; line-height: 1; color: var(--wn-muted); }
    ul { list-style: none; margin: 8px 0 0; padding: 0; overflow: auto; }
    li { padding: 6px 0; border-top: 1px solid var(--wn-line); }
    li:first-child { border-top: 0; }
    .open ul { touch-action: pan-y; overscroll-behavior: contain; }
    .detail { color: var(--wn-muted); font-size: 15px; margin-top: 2px; }
    time { white-space: nowrap; }
    .actions { display: flex; justify-content: flex-end; align-items: center; gap: 10px; margin-top: 12px; }
    .count { margin-right: auto; color: var(--wn-muted); font-size: 14px; }
    .ok { background: var(--wn-accent); border-color: var(--wn-accent); color: var(--on-primary, var(--on-accent, #fff)); }
    @supports not ((backdrop-filter: blur(1px)) or (-webkit-backdrop-filter: blur(1px))) {
      .wn { background: color-mix(in srgb, var(--wn-bg) 96%, transparent); }
    }
    @media (prefers-reduced-motion: reduce) { .wn { transition: none; } }
    @media (prefers-reduced-transparency: reduce) { .wn { background: var(--wn-bg); } }
  `,
})
export class WhatsNew {
  protected readonly showFirst = SHOW_FIRST;
  private readonly seen = readSeen();
  private readonly newest = sorted(UPDATES)[0]?.id ?? null;
  protected readonly returning = this.seen !== null;
  protected readonly fresh = freshUpdates(UPDATES, this.seen);
  private readonly reduce = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false;

  protected readonly visible = signal(this.fresh.length > 0);
  protected readonly shown = signal(false);
  protected readonly open = signal(false);
  protected readonly dragY = signal<number | null>(null);
  private startY = 0;
  private done = false;
  private readonly markSeen = () => { if (this.newest) writeSeen(this.newest); };

  constructor() {
    if (!this.fresh.length) {
      if (!this.seen) this.markSeen();
      return;
    }
    // Leaving the page while it shows counts as seen, so it does not keep coming back.
    window.addEventListener('pagehide', this.markSeen);
    inject(DestroyRef).onDestroy(() => window.removeEventListener('pagehide', this.markSeen));
    if (this.reduce) this.shown.set(true);
    else setTimeout(() => this.shown.set(true), 400);
  }

  protected day(id: string): string {
    return new Date(id.slice(0, 10) + 'T12:00:00').toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  }

  protected toggle(): void {
    this.open.update(o => !o);
    this.markSeen();
  }

  dismiss(): void {
    if (this.done) return;
    this.done = true;
    this.markSeen();
    this.shown.set(false);
    if (this.reduce) this.visible.set(false);
    else setTimeout(() => this.visible.set(false), 400);
  }

  // Swipe up to put it away. Buttons and the open list keep their own taps and scrolling.
  protected grab(e: PointerEvent): void {
    const target = e.target as Element;
    if (e.button > 0 || target.closest('button, a') || (this.open() && target.closest('ul'))) return;
    this.startY = e.clientY;
    this.dragY.set(0);
    (e.currentTarget as Element).setPointerCapture?.(e.pointerId);
  }

  protected drag(e: PointerEvent): void {
    if (this.dragY() !== null) this.dragY.set(Math.min(0, e.clientY - this.startY));
  }

  protected release(): void {
    const dy = this.dragY();
    this.dragY.set(null);
    if (dy !== null && dy < -40) this.dismiss();
  }
}
