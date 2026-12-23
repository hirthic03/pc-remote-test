import { ApiError } from './api';

/**
 * What this phone can do. Nothing here goes by the name of a phone or its maker: each thing is tried, so a phone that comes out next year is treated by what it can do.
 */
interface Lock { release(): Promise<void> }
type Turn = ScreenOrientation & { lock?: (to: string) => Promise<void> };

export const phone = {
  apple: /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1),
  /** Opened from the Home Screen, without the lines of the browser. */
  get app() { return window.matchMedia('(display-mode: standalone), (display-mode: fullscreen)').matches || (navigator as { standalone?: boolean }).standalone === true; },
  /** Dark, or light for the sun. Kept on this phone. */
  get look(): 'dark' | 'light' { try { return localStorage.getItem('look') === 'light' ? 'light' : 'dark'; } catch { return 'dark'; } },
  setLook(to: 'dark' | 'light') {
    try { localStorage.setItem('look', to); } catch { /* Then it is dark again next time. */ }
    document.documentElement.dataset.look = to;
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', to === 'light' ? '#e9effb' : '#060a18');
  },
  /** A short tap in the hand. iPhones have none for web apps. */
  tick() { try { navigator.vibrate?.(8); } catch { /* No matter. */ } },
  /** The phone must not go dark while somebody looks at the PC. */
  keepAwake(): () => void {
    let held: Lock | null = null, over = false;
    const wake = (navigator as { wakeLock?: { request(kind: 'screen'): Promise<Lock> } }).wakeLock;
    const hold = () => { if (!over && document.visibilityState === 'visible') wake?.request('screen').then((l) => { if (over) void l.release(); else held = l; }).catch(() => { /* For example when the battery is low. */ }); };
    hold();
    document.addEventListener('visibilitychange', hold);
    return () => { over = true; document.removeEventListener('visibilitychange', hold); void held?.release().catch(() => {}); };
  },
  /** Every point of the phone for the PC, where the phone allows it, and lying down, as the PC's screen does. */
  fullScreen(e: HTMLElement | null) {
    if (!e?.requestFullscreen || document.fullscreenElement) return;
    e.requestFullscreen({ navigationUI: 'hide' }).then(() => (screen.orientation as Turn | undefined)?.lock?.('landscape')).catch(() => { /* The page fills the window anyway. */ });
  },
  normalScreen() { if (document.fullscreenElement) document.exitFullscreen().catch(() => {}); try { screen.orientation?.unlock?.(); } catch { /* It was not held. */ } },
  /**
   * An app on the Home Screen of an iPhone cannot follow a download: it ends on a page without a way back, and only closing the app helps (WebKit fault 290847).
   * There the file is loaded into the app and handed over with the phone's own save sheet. What is too large for that goes through Safari.
   */
  get strands() { return this.apple && this.app; },
  largest: 200e6,
  /** The same address for Safari itself, which has a real download list. */
  safari(url: string) { return `x-safari-https://${location.host}${url}`; },
  canShare(file: File) { try { return typeof navigator.canShare === 'function' && navigator.canShare({ files: [file] }); } catch { return false; } },
  async share(file: File) {
    try { await navigator.share({ files: [file] }); return true; } catch (e) { if (e instanceof DOMException && e.name === 'AbortError') return false; throw e; }
  },
  /** Loads a file piece by piece. After a break it goes on where it was. */
  async load(url: string, name: string, size: number, tell: (part: number) => void, stop: AbortSignal): Promise<File> {
    const pieces: Blob[] = [], PIECE = 4_000_000;
    let have = 0, broken = 0, type = 'application/octet-stream';
    while (have < size) {
      stop.throwIfAborted();
      tell(have / size);
      try {
        const r = await fetch(url, { cache: 'no-store', headers: { Range: `bytes=${have}-${Math.min(have + PIECE, size) - 1}` }, signal: AbortSignal.any([stop, AbortSignal.timeout(90_000)]) });
        if (r.status === 410 || r.status === 416 || r.status === 404) throw new ApiError('said', 'That download is over. Start it again.');
        if (r.status !== 206) throw new Error(String(r.status));
        type = r.headers.get('content-type') ?? type;
        const b = await r.blob();
        if (b.size === 0 || have + b.size > size) throw new Error('size');
        pieces.push(b); have += b.size; broken = 0;
      } catch (e) {
        if (stop.aborted || e instanceof ApiError) throw e;
        if (++broken > 10) throw new ApiError('away', 'The line broke, or the file changed on the PC. Start it again.');
        await new Promise((r) => setTimeout(r, Math.min(700 * 1.5 ** broken, 12_000)));
      }
    }
    tell(1);
    return new File(pieces, name, { type });
  },
  /** Lets the phone fetch the file as from any website. */
  fetchFile(url: string, name: string) { const a = document.createElement('a'); a.href = url; a.download = name; document.body.append(a); a.click(); a.remove(); },
  copy(text: string) { return navigator.clipboard.writeText(text); },
};
