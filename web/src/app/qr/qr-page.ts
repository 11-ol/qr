import { Component, DestroyRef, computed, effect, inject, signal } from '@angular/core';


type Format = 'png' | 'svg';
type Ecc = 'L' | 'M' | 'Q' | 'H';

interface Rendered {
  url: string;
  blob?: Blob;
  width: number | null;
  ecc: string | null;
}

export const SIZE_PRESETS = [
  { id: '256', label: 'Small', width: 256 },
  { id: '512', label: 'Medium', width: 512 },
  { id: '1024', label: 'Large', width: 1024 },
  { id: '2048', label: 'Print', width: 2048 },
] as const;

export const MIN_WIDTH = 64;
export const MAX_WIDTH = 4096;
export const MAX_LOGO_BYTES = 1024 * 1024;
/** True on phone-sized screens, where the option groups start folded so the code stays in view. */
function isNarrowScreen(): boolean {
  return (
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(max-width: 720px)').matches
  );
}

export const LOGO_TYPES = ['image/png', 'image/jpeg', 'image/svg+xml'];

@Component({
  selector: 'app-qr-page',
  imports: [],
  styleUrl: './qr-page.css',
  templateUrl: './qr-page.html',
})
export class QrPage {
  protected readonly presets = SIZE_PRESETS;
  protected readonly minWidth = MIN_WIDTH;
  protected readonly maxWidth = MAX_WIDTH;

  protected readonly text = signal('https://example.com');
  protected readonly format = signal<Format>('png');
  protected readonly preset = signal<string>('512'); // a preset id, or 'custom'
  protected readonly customWidth = signal(768);
  protected readonly dark = signal('#000000');
  protected readonly light = signal('#ffffff');
  protected readonly ecc = signal<Ecc>('M');

  protected readonly logo = signal<File | null>(null);
  protected readonly logoSize = signal(18);
  protected readonly logoBackground = signal(true);
  protected readonly logoError = signal<string | null>(null);

  protected readonly result = signal<Rendered | null>(null);
  protected readonly error = signal<string | null>(null);

  /** The requested output width in pixels. */
  protected readonly width = computed(() =>
    this.preset() === 'custom'
      ? Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, Math.round(this.customWidth() || MIN_WIDTH)))
      : Number(this.preset()),
  );

  /** True when the server had to raise the error correction to keep the logo scannable. */
  protected readonly eccRaised = computed(() => {
    const r = this.result();
    return !!this.logo() && !!r?.ecc && r.ecc !== this.ecc();
  });

  // Option groups start open on wide screens and folded on phones.
  protected readonly optionsOpenAtStart = !isNarrowScreen();

  /** Size label shown on the folded "Format and size" group. */
  protected readonly sizeSummary = computed(() => {
    const p = this.presets.find((x) => x.id === this.preset());
    return `${this.format().toUpperCase()} · ${p ? p.label : `${this.width()} px`}`;
  });

  /** The phone's share sheet, when the browser can share image files. */
  protected readonly canShare = computed(() => {
    const r = this.result();
    if (!r?.blob || typeof navigator === 'undefined' || typeof navigator.canShare !== 'function') {
      return false;
    }
    try {
      return navigator.canShare({ files: [this.shareFile(r.blob)] });
    } catch {
      return false;
    }
  });

  protected readonly fileName = computed(() => `qr-code.${this.format()}`);

  // Debounced copy of the text so we don't call the API on every keystroke.
  private readonly debouncedText = signal(this.text());
  private currentUrl: string | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.revoke());

    effect((onCleanup) => {
      const value = this.text();
      const handle = setTimeout(() => this.debouncedText.set(value), 300);
      onCleanup(() => clearTimeout(handle));
    });

    // Re-render whenever anything that affects the code changes.
    effect((onCleanup) => {
      const text = this.debouncedText();
      const format = this.format();
      const width = this.width();
      const dark = this.dark();
      const light = this.light();
      const ecc = this.ecc();
      const logo = this.logo();
      const logoSize = this.logoSize();
      const logoBackground = this.logoBackground();

      if (!text.trim()) {
        this.setResult(null);
        this.error.set(null);
        return;
      }

      const controller = new AbortController();
      onCleanup(() => controller.abort());
      void this.generate(controller.signal, { text, format, width, dark, light, ecc, logo, logoSize, logoBackground });
    });
  }

  private async generate(
    signal: AbortSignal,
    o: {
      text: string;
      format: Format;
      width: number;
      dark: string;
      light: string;
      ecc: Ecc;
      logo: File | null;
      logoSize: number;
      logoBackground: boolean;
    },
  ) {
    const fields: Record<string, string> = {
      text: o.text,
      format: o.format,
      width: String(o.width),
      dark: o.dark.replace('#', ''),
      light: o.light.replace('#', ''),
      ecc: o.ecc,
    };

    try {
      let res: Response;
      if (o.logo) {
        const body = new FormData();
        for (const [k, v] of Object.entries(fields)) body.set(k, v);
        body.set('logo', o.logo, o.logo.name);
        body.set('logoSize', String(o.logoSize));
        body.set('logoBackground', String(o.logoBackground));
        res = await fetch('/api/qr', { method: 'POST', body, signal });
      } else {
        res = await fetch(`/api/qr?${new URLSearchParams(fields).toString()}`, { signal });
      }

      if (!res.ok) {
        const body = await res.json().catch(() => null);
        if (signal.aborted) return;
        this.setResult(null);
        this.error.set(body?.error ?? 'Could not generate the QR code.');
        return;
      }

      const blob = await res.blob();
      if (signal.aborted) return;
      const width = Number(res.headers.get('X-Qr-Width'));
      this.setResult({
        url: URL.createObjectURL(blob),
        blob,
        width: Number.isFinite(width) && width > 0 ? width : null,
        ecc: res.headers.get('X-Qr-Ecc'),
      });
      this.error.set(null);
    } catch (e) {
      if (signal.aborted || (e instanceof DOMException && e.name === 'AbortError')) return;
      this.setResult(null);
      this.error.set('Could not reach the QR code service. Is the API running?');
    }
  }

  private setResult(next: Rendered | null) {
    this.revoke();
    this.currentUrl = next?.url ?? null;
    this.result.set(next);
  }

  private revoke() {
    if (this.currentUrl) URL.revokeObjectURL(this.currentUrl);
    this.currentUrl = null;
  }

  protected async share() {
    const blob = this.result()?.blob;
    if (!blob || !this.canShare()) return;
    try {
      await navigator.share({ files: [this.shareFile(blob)] });
    } catch {
      // The visitor closed the share sheet, or sharing failed; Download still works.
    }
  }

  private shareFile(blob: Blob): File {
    return new File([blob], this.fileName(), { type: blob.type || 'image/png' });
  }

  protected onInput(signalRef: { set(v: string): void }, event: Event) {
    signalRef.set((event.target as HTMLInputElement).value);
  }

  protected setPreset(event: Event) {
    this.preset.set((event.target as HTMLSelectElement).value);
  }

  protected setCustomWidth(event: Event) {
    this.customWidth.set(Number((event.target as HTMLInputElement).value));
  }

  protected setLogoSize(event: Event) {
    this.logoSize.set(Number((event.target as HTMLInputElement).value));
  }

  protected setLogoBackground(event: Event) {
    this.logoBackground.set((event.target as HTMLInputElement).checked);
  }

  protected onLogoChosen(event: Event) {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    if (!file) return;
    const problem = this.checkLogo(file);
    if (problem) {
      this.logoError.set(problem);
      input.value = '';
      return;
    }
    this.logoError.set(null);
    this.logo.set(file);
  }

  protected removeLogo(input: HTMLInputElement) {
    input.value = '';
    this.logo.set(null);
    this.logoError.set(null);
  }

  private checkLogo(file: File): string | null {
    const looksOk = LOGO_TYPES.includes(file.type) || /\.(png|jpe?g|svg)$/i.test(file.name);
    if (!looksOk) return 'Choose a PNG, JPG or SVG image.';
    if (file.size > MAX_LOGO_BYTES) return 'The logo must be 1 MB or smaller.';
    return null;
  }
}
