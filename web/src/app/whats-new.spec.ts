import { vi } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { WhatsNew, SHOW_FIRST, freshUpdates, sorted } from './whats-new';
import { UPDATES } from './whats-new-updates';

const KEY = '11ol.whatsNew.seen';

function stubReducedMotion() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('reduce'),
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {},
  }));
}

async function create() {
  const fixture = TestBed.createComponent(WhatsNew);
  fixture.detectChanges();
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, panel: () => el.querySelector('.wn') };
}

const newest = sorted(UPDATES)[0].id;

describe('freshUpdates', () => {
  const list = [
    { id: '2026-01-10.01', title: 'C', text: '' },
    { id: '2026-01-02.01', title: 'A', text: '' },
    { id: '2026-01-05.02', title: 'B', text: '' },
    { id: 'bad', title: 'X', text: '' },
  ];

  it('returns only updates newer than the last one seen, newest first', () => {
    expect(freshUpdates(list, '2026-01-02.01').map(u => u.title)).toEqual(['C', 'B']);
  });

  it('gives a first-time visitor only the last week', () => {
    expect(freshUpdates(list, null, Date.parse('2026-01-11T12:00:00Z')).map(u => u.title)).toEqual(['C', 'B']);
  });

  it('every shipped update has a valid id', () => {
    expect(sorted(UPDATES).length).toBe(UPDATES.length);
  });
});

describe('WhatsNew', () => {
  beforeEach(() => {
    localStorage.clear();
    stubReducedMotion();
  });

  afterEach(() => vi.unstubAllGlobals());

  it('shows a returning visitor what is new, up to the first few titles', async () => {
    localStorage.setItem(KEY, '0000-00-00.00');
    const { el, panel } = await create();
    expect(panel()).not.toBeNull();
    expect(el.querySelector('h2')?.textContent).toContain('New since your last visit');
    expect(el.querySelectorAll('li').length).toBe(Math.min(SHOW_FIRST, UPDATES.length));
  });

  it('shows nothing when everything has been seen', async () => {
    localStorage.setItem(KEY, newest);
    const { panel } = await create();
    expect(panel()).toBeNull();
  });

  it('opens the full list in place and remembers it was seen', async () => {
    localStorage.setItem(KEY, '0000-00-00.00');
    const { fixture, el } = await create();
    (el.querySelector('.more') as HTMLButtonElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(el.querySelector('.more')?.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelectorAll('li').length).toBe(UPDATES.length);
    expect(el.querySelector('.detail')).not.toBeNull();
    expect(localStorage.getItem(KEY)).toBe(newest);
  });

  it('goes away on Got it and stays away', async () => {
    localStorage.setItem(KEY, '0000-00-00.00');
    const { fixture, el, panel } = await create();
    (el.querySelector('.ok') as HTMLButtonElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(panel()).toBeNull();
    expect(localStorage.getItem(KEY)).toBe(newest);
    expect((await create()).panel()).toBeNull();
  });

  it('goes away on Escape', async () => {
    localStorage.setItem(KEY, '0000-00-00.00');
    const { fixture, panel } = await create();
    panel()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    await fixture.whenStable();
    expect(panel()).toBeNull();
  });

  it('ignores a stored value that is not an update id', async () => {
    localStorage.setItem(KEY, '<img src=x onerror=alert(1)>');
    const { el } = await create();
    expect(el.innerHTML).not.toContain('onerror');
  });
});
