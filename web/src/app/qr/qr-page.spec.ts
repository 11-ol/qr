import { TestBed } from '@angular/core/testing';
import { QrPage } from './qr-page';

describe('QrPage (QR generator)', () => {
  let fetchMock: ReturnType<typeof vi.fn>;
  let nextHeaders: Record<string, string>;
  let nextStatus: number;
  let nextBody: BodyInit | null;

  beforeEach(() => {
    localStorage.clear();
    vi.useFakeTimers();
    vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }));

    nextHeaders = { 'X-Qr-Width': '510', 'X-Qr-Ecc': 'M' };
    nextStatus = 200;
    nextBody = 'qr-bytes';
    fetchMock = vi.fn(async () => new Response(nextBody, { status: nextStatus, headers: nextHeaders }));
    vi.stubGlobal('fetch', fetchMock);

    let n = 0;
    URL.createObjectURL = vi.fn(() => `blob:qr-${++n}`);
    URL.revokeObjectURL = vi.fn();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  async function settle(f: { detectChanges(): void }, ms = 350) {
    await vi.advanceTimersByTimeAsync(ms);
    f.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    f.detectChanges();
  }

  async function setup() {
    const fixture = TestBed.createComponent(QrPage);
    fixture.detectChanges();
    await settle(fixture);
    return fixture;
  }

  const root = (f: { nativeElement: HTMLElement }) => f.nativeElement;
  const img = (f: { nativeElement: HTMLElement }) => root(f).querySelector('img[alt="Generated QR code"]');
  const download = (f: { nativeElement: HTMLElement }) => root(f).querySelector('a.download');
  const lastCall = () => fetchMock.mock.calls.at(-1)!;
  const lastQuery = () => new URL(lastCall()[0] as string, 'http://x').searchParams;

  function chooseFile(f: { nativeElement: HTMLElement }, file: File) {
    const input = root(f).querySelector('input[type="file"]') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
  }

  const png = (name = 'logo.png', size = 100) =>
    new File([new Uint8Array(size)], name, { type: 'image/png' });

  it('shows the brand name', async () => {
    const f = await setup();
    expect(root(f).querySelector('h1')?.textContent).toContain('11-OL QR');
  });

  it('asks for the default code with a simple GET', async () => {
    await setup();
    const [url, init] = lastCall();
    expect((url as string).startsWith('/api/qr?')).toBe(true);
    expect(init?.method).toBeUndefined();
    const q = lastQuery();
    expect(q.get('text')).toBe('https://example.com');
    expect(q.get('format')).toBe('png');
    expect(q.get('width')).toBe('512');
    expect(q.get('dark')).toBe('000000');
    expect(q.get('light')).toBe('ffffff');
    expect(q.get('ecc')).toBe('M');
    expect(q.has('download')).toBe(false);
  });

  it('shows the code with its real size and offers a download', async () => {
    const f = await setup();
    expect(img(f)?.getAttribute('src')).toMatch(/^blob:qr-/);
    expect(root(f).textContent).toContain('510 × 510 px');
    const link = download(f)!;
    expect(link.getAttribute('href')).toMatch(/^blob:qr-/);
    expect(link.getAttribute('download')).toBe('qr-code.png');
    expect(link.textContent).toContain('Download PNG');
  });

  it('names the download after the chosen format', async () => {
    const f = await setup();
    const select = root(f).querySelectorAll('select')[0] as HTMLSelectElement;
    select.value = 'svg';
    select.dispatchEvent(new Event('change'));
    await settle(f, 0);
    expect(lastQuery().get('format')).toBe('svg');
    expect(download(f)?.getAttribute('download')).toBe('qr-code.svg');
  });

  it('waits for typing to pause before asking again', async () => {
    const f = await setup();
    const calls = fetchMock.mock.calls.length;
    const textarea = root(f).querySelector('textarea') as HTMLTextAreaElement;

    textarea.value = 'hello world & more';
    textarea.dispatchEvent(new Event('input'));
    f.detectChanges();
    await settle(f, 100);
    expect(fetchMock.mock.calls.length).toBe(calls);

    await settle(f, 300);
    expect(lastQuery().get('text')).toBe('hello world & more');
  });

  it('shows no QR code and makes no request for blank text', async () => {
    const f = await setup();
    const calls = fetchMock.mock.calls.length;
    const textarea = root(f).querySelector('textarea') as HTMLTextAreaElement;

    textarea.value = '   ';
    textarea.dispatchEvent(new Event('input'));
    await settle(f);

    expect(fetchMock.mock.calls.length).toBe(calls);
    expect(img(f)).toBeNull();
    expect(download(f)).toBeNull();
  });

  // ---- sizes ---------------------------------------------------------------------

  it('offers the four size presets plus a custom width', async () => {
    const f = await setup();
    const options = Array.from(root(f).querySelectorAll('select')[2].querySelectorAll('option')).map((o) => o.textContent!.trim());
    expect(options).toEqual(['Small (256 px)', 'Medium (512 px)', 'Large (1024 px)', 'Print (2048 px)', 'Custom width']);
  });

  it('shows the Medium preset as selected to match what is requested', async () => {
    const f = await setup();
    const select = root(f).querySelectorAll('select')[2] as HTMLSelectElement;
    expect(select.selectedOptions[0].textContent!.trim()).toBe('Medium (512 px)');
  });

  it('asks for the preset width that was chosen', async () => {
    const f = await setup();
    const select = root(f).querySelectorAll('select')[2] as HTMLSelectElement;
    select.value = '2048';
    select.dispatchEvent(new Event('change'));
    await settle(f, 0);
    expect(lastQuery().get('width')).toBe('2048');
  });

  it('accepts a custom width and keeps it within the allowed range', async () => {
    const f = await setup();
    const select = root(f).querySelectorAll('select')[2] as HTMLSelectElement;
    select.value = 'custom';
    select.dispatchEvent(new Event('change'));
    f.detectChanges();

    const input = root(f).querySelector('input[type="number"]') as HTMLInputElement;
    input.value = '900';
    input.dispatchEvent(new Event('input'));
    await settle(f, 0);
    expect(lastQuery().get('width')).toBe('900');

    input.value = '99999';
    input.dispatchEvent(new Event('input'));
    await settle(f, 0);
    expect(lastQuery().get('width')).toBe('4096');

    input.value = '3';
    input.dispatchEvent(new Event('input'));
    await settle(f, 0);
    expect(lastQuery().get('width')).toBe('64');
  });

  // ---- logo ----------------------------------------------------------------------

  it('has no logo controls until a logo is chosen', async () => {
    const f = await setup();
    expect(root(f).querySelector('input[type="file"]')).not.toBeNull();
    expect(root(f).textContent).not.toContain('Remove logo');
    expect(root(f).textContent).not.toContain('Logo size');
  });

  it('sends the logo with a POST form once one is chosen', async () => {
    const f = await setup();
    chooseFile(f, png('acme.png'));
    await settle(f, 0);

    const [url, init] = lastCall();
    expect(url).toBe('/api/qr');
    expect(init.method).toBe('POST');
    const body = init.body as FormData;
    expect(body.get('text')).toBe('https://example.com');
    expect(body.get('width')).toBe('512');
    expect((body.get('logo') as File).name).toBe('acme.png');
    expect(body.get('logoSize')).toBe('18');
    expect(body.get('logoBackground')).toBe('true');
    expect(root(f).textContent).toContain('Using acme.png');
  });

  it('lets the logo size and backing be changed', async () => {
    const f = await setup();
    chooseFile(f, png());
    await settle(f, 0);

    const slider = root(f).querySelector('fieldset input[type="range"]') as HTMLInputElement;
    slider.value = '12';
    slider.dispatchEvent(new Event('input'));
    const box = root(f).querySelector('fieldset input[type="checkbox"]') as HTMLInputElement;
    box.checked = false;
    box.dispatchEvent(new Event('change'));
    await settle(f, 0);

    const body = lastCall()[1].body as FormData;
    expect(body.get('logoSize')).toBe('12');
    expect(body.get('logoBackground')).toBe('false');
  });

  it('goes back to a simple GET when the logo is removed', async () => {
    const f = await setup();
    chooseFile(f, png());
    await settle(f, 0);

    const remove = Array.from(root(f).querySelectorAll('button')).find((b) => b.textContent?.includes('Remove logo'))!;
    remove.click();
    await settle(f, 0);

    expect((lastCall()[0] as string).startsWith('/api/qr?')).toBe(true);
    expect(lastCall()[1]?.method).toBeUndefined();
    expect(root(f).textContent).not.toContain('Remove logo');
  });

  it('refuses a file that is not an image without calling the service', async () => {
    const f = await setup();
    const calls = fetchMock.mock.calls.length;
    chooseFile(f, new File(['hello'], 'notes.txt', { type: 'text/plain' }));
    await settle(f, 0);

    expect(root(f).querySelector('[role="alert"]')?.textContent).toContain('PNG, JPG or SVG');
    expect(fetchMock.mock.calls.length).toBe(calls);
  });

  it('refuses a logo over 1 MB without calling the service', async () => {
    const f = await setup();
    const calls = fetchMock.mock.calls.length;
    chooseFile(f, png('big.png', 1024 * 1024 + 1));
    await settle(f, 0);

    expect(root(f).querySelector('[role="alert"]')?.textContent).toContain('1 MB');
    expect(fetchMock.mock.calls.length).toBe(calls);
  });

  it('explains when error correction was raised to fit the logo', async () => {
    const f = await setup();
    nextHeaders = { 'X-Qr-Width': '510', 'X-Qr-Ecc': 'H' };
    chooseFile(f, png());
    await settle(f, 0);

    expect(root(f).textContent).toContain('Error correction was raised to H');
  });

  it('does not mention raised error correction when nothing changed', async () => {
    const f = await setup();
    chooseFile(f, png());
    await settle(f, 0); // header says M, user chose M
    expect(root(f).textContent).not.toContain('was raised');
  });

  // ---- errors --------------------------------------------------------------------

  it('shows the message from the service when it refuses a request', async () => {
    nextStatus = 400;
    nextBody = JSON.stringify({ error: 'SVG logos can only be used with SVG output.' });
    nextHeaders = { 'Content-Type': 'application/json' };
    const f = await setup();

    expect(root(f).querySelector('.error')?.textContent).toContain('SVG logos can only be used with SVG output.');
    expect(img(f)).toBeNull();
    expect(download(f)).toBeNull();
  });

  it('says so when the service cannot be reached', async () => {
    fetchMock.mockRejectedValue(new TypeError('network down'));
    const f = await setup();
    expect(root(f).querySelector('.error')?.textContent).toContain('Could not reach');
  });

  it('frees the previous image when a new one arrives', async () => {
    const f = await setup();
    const textarea = root(f).querySelector('textarea') as HTMLTextAreaElement;
    textarea.value = 'another';
    textarea.dispatchEvent(new Event('input'));
    await settle(f);
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:qr-1');
  });
  // ---- phone layout and sharing ---------------------------------------------------

  it('puts the code before the options, so phones show the result first', async () => {
    const f = await setup();
    const preview = root(f).querySelector('.preview')!;
    const textarea = root(f).querySelector('textarea')!;
    expect(preview.compareDocumentPosition(textarea) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('opens the option groups on wide screens and folds them on phones', async () => {
    let f = await setup();
    expect(Array.from(root(f).querySelectorAll('details')).every((d) => d.open)).toBe(true);

    vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: () => {}, removeEventListener: () => {} }));
    f = await setup();
    expect(Array.from(root(f).querySelectorAll('details')).some((d) => d.open)).toBe(false);
  });

  it('shows Share only where the browser can share files, and shares the code', async () => {
    let f = await setup();
    expect(root(f).querySelector('button.share')).toBeNull();

    const shareMock = vi.fn(async () => {});
    Object.defineProperty(navigator, 'canShare', { value: () => true, configurable: true });
    Object.defineProperty(navigator, 'share', { value: shareMock, configurable: true });
    try {
      f = await setup();
      const button = root(f).querySelector('button.share') as HTMLButtonElement;
      expect(button).not.toBeNull();
      button.click();
      await settle(f, 0);
      const files = (shareMock.mock.calls[0] as unknown as [{ files: File[] }])[0].files;
      expect(files[0].name).toBe('qr-code.png');
    } finally {
      delete (navigator as unknown as Record<string, unknown>)['canShare'];
      delete (navigator as unknown as Record<string, unknown>)['share'];
    }
  });
});
