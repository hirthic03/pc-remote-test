import { ApiError } from './api';

export interface ScreenInfo { id: number; name: string; w: number; h: number }
export interface LiveState { line: 'joining' | 'on' | 'broken' | 'ended'; desk: 'open' | 'secure' | 'none'; w: number; h: number; screen: number; screens: ScreenInfo[]; why: string | null; slow: boolean }
export interface PointerAt { x: number; y: number; kind: number }

const HELLO = 1, FRAME = 2, STATE = 3, CURSOR = 4, CLIP = 5;

/**
 * The line to the screen of the PC. It draws what comes, piece by piece and in order, and tells the PC when it is drawn. So the PC never sends more than this phone and its line can take.
 * When the line breaks, for example in a lift or between Wi-Fi and mobile data, it is opened again by itself, and the whole picture comes anew.
 */
export class LiveLine {
  private socket: WebSocket | null = null;
  private drawn = Promise.resolve();
  private tries = 0;
  private timer = 0;
  private closed = false;
  private lastWord = 0;
  private readonly pen: CanvasRenderingContext2D;
  readonly state: LiveState = { line: 'joining', desk: 'open', w: 0, h: 0, screen: 1, screens: [], why: null, slow: false };
  onPointer: (p: PointerAt) => void = () => {};
  private onCopy: ((text: string) => void) | null = null;

  /** @param ask Whether the PC is still open for this phone. A line that broke because somebody at the PC ended the screen is not joined again. */
  constructor(private readonly base: string, private readonly ask: () => Promise<{ open: boolean; why: string | null }>, private readonly canvas: HTMLCanvasElement, private readonly tell: (s: LiveState) => void, private readonly calm = false) {
    const pen = canvas.getContext('2d', { alpha: false, desynchronized: true });
    if (!pen) throw new Error('This browser cannot draw.');
    this.pen = pen;
    document.addEventListener('visibilitychange', this.wake);
    window.addEventListener('online', this.wake);
    this.timer = window.setInterval(this.watch, 1000);
    this.join();
  }

  private say(change: Partial<LiveState>) { Object.assign(this.state, change); this.tell({ ...this.state }); }
  private readonly wake = () => { if (document.visibilityState === 'visible' && !this.closed && this.socket?.readyState !== WebSocket.OPEN) { this.tries = 0; this.join(); } };
  /** A line can be dead without a word. The PC speaks at least when it is asked. */
  private readonly watch = () => {
    if (this.closed || this.socket?.readyState !== WebSocket.OPEN || document.visibilityState !== 'visible') return;
    const quiet = Date.now() - this.lastWord;
    if (quiet > 3000) this.send({ ping: 1 });
    if (quiet > 10_000) this.socket.close();
    if (this.state.slow !== quiet > 5000) this.say({ slow: quiet > 5000 });
  };

  private join() {
    if (this.closed) return;
    const old = this.socket;
    if (old) { old.onclose = old.onmessage = null; old.close(); }
    const s = new WebSocket(`${this.base ? this.base.replace('https:', 'wss:') : `wss://${location.host}`}/api/live/line`);
    s.binaryType = 'arraybuffer';
    this.socket = s;
    this.say({ line: this.tries ? 'broken' : 'joining' });
    const late = window.setTimeout(() => s.close(), 12_000);
    s.onopen = () => { window.clearTimeout(late); this.lastWord = Date.now(); };
    s.onmessage = (e) => { this.lastWord = Date.now(); if (e.data instanceof ArrayBuffer) this.hear(e.data, s); };
    s.onclose = (e) => {
      window.clearTimeout(late);
      if (this.socket !== s || this.closed) return;
      if (e.code === 1000 && e.reason) { this.say({ line: 'ended', why: e.reason }); return; }
      // Quick at first, then slower. The PC waits a minute for the phone to come back.
      this.tries++;
      if (this.tries > 14) { this.say({ line: 'ended', why: 'The PC could not be reached any more.' }); return; }
      this.say({ line: 'broken' });
      if (this.tries < 4 || this.tries % 4 === 0) this.ask().then((r) => { if (!r.open && !this.closed && this.state.line !== 'on') this.say({ line: 'ended', why: r.why ?? 'The live screen has ended.' }); }).catch(() => { /* The PC cannot be reached just now. The line goes on trying. */ });
      window.setTimeout(() => { if (this.socket === s && document.visibilityState === 'visible') this.join(); }, Math.min(400 * 1.6 ** this.tries, 6000));
    };
  }

  private hear(data: ArrayBuffer, from: WebSocket) {
    const v = new DataView(data), kind = v.getUint8(0);
    const text = () => new TextDecoder().decode(new Uint8Array(data, 1));
    if (kind === CURSOR) { this.onPointer({ kind: v.getUint8(1), x: v.getInt16(2, true), y: v.getInt16(4, true) }); return; }
    if (kind === CLIP) { this.onCopy?.(text()); this.onCopy = null; return; }
    // Everything that touches the picture waits for its turn.
    this.drawn = this.drawn.then(async () => {
      if (this.socket !== from) return;
      if (kind === HELLO) {
        const h = JSON.parse(text()) as { w: number; h: number; monitor: number; state: LiveState['desk']; monitors: ScreenInfo[] };
        if (this.canvas.width !== h.w || this.canvas.height !== h.h) { this.canvas.width = h.w; this.canvas.height = h.h; }
        this.tries = 0;
        this.say({ line: 'on', desk: h.state, w: h.w, h: h.h, screen: h.monitor, screens: h.monitors, why: null, slow: false });
      } else if (kind === STATE) this.say({ desk: (JSON.parse(text()) as { state: LiveState['desk'] }).state });
      else if (kind === FRAME) {
        await this.draw(v, data);
        // A small picture among others needs no more than a few new ones in a second. The PC waits for this word.
        if (this.calm) await new Promise((r) => window.setTimeout(r, 400));
        if (from.readyState === WebSocket.OPEN) from.send(JSON.stringify({ ack: v.getUint32(1, true) }));
      }
    }).catch(() => { /* One damaged piece must not stop the rest. The PC is asked for the whole picture again. */ this.send({ again: true }); });
  }

  private async draw(v: DataView, data: ArrayBuffer) {
    const parts: Promise<[ImageBitmap, number, number, number, number]>[] = [];
    for (let i = 0, at = 7; i < v.getUint16(5, true); i++) {
      const [x, y, w, h] = [v.getUint16(at, true), v.getUint16(at + 2, true), v.getUint16(at + 4, true), v.getUint16(at + 6, true)];
      const length = v.getInt32(at + 9, true);
      const blob = new Blob([new Uint8Array(data, at + 13, length)], { type: v.getUint8(at + 8) === 0 ? 'image/png' : 'image/jpeg' });
      parts.push(createImageBitmap(blob).then((b) => [b, x, y, w, h]));
      at += 13 + length;
    }
    // Drawn together, so that no half picture is ever seen.
    for (const [b, x, y, w, h] of await Promise.all(parts)) { this.pen.drawImage(b, x, y, w, h); b.close(); }
  }

  send(order: Record<string, unknown>): boolean {
    if (this.socket?.readyState !== WebSocket.OPEN) return false;
    this.socket.send(JSON.stringify(order));
    return true;
  }
  /** What stands in the PC's clipboard. */
  copy(): Promise<string> {
    return new Promise((done, no) => {
      const t = window.setTimeout(() => { this.onCopy = null; no(new ApiError('said', 'The PC gave nothing. Try again.')); }, 5000);
      this.onCopy = (s) => { window.clearTimeout(t); done(s); };
      if (!this.send({ copy: true })) { window.clearTimeout(t); no(new ApiError('said', 'The line is broken. Wait a moment.')); }
    });
  }
  close() {
    this.closed = true;
    window.clearInterval(this.timer);
    document.removeEventListener('visibilitychange', this.wake);
    window.removeEventListener('online', this.wake);
    this.socket?.close();
  }
}

/** Where the picture lies on the glass: moved, made larger or smaller, and turned by a quarter if the phone may not turn by itself. */
export interface Lie { x: number; y: number; scale: number; turned: boolean }

/** The picture as large as it fits. */
export function fit(w: number, h: number, room: { w: number; h: number }, turned: boolean): Lie {
  const [pw, ph] = turned ? [h, w] : [w, h];
  const scale = Math.min(room.w / pw, room.h / ph) || 1;
  return { x: (room.w - pw * scale) / 2, y: (room.h - ph * scale) / 2, scale, turned };
}
/** From a place on the glass to a point of the PC's screen. */
export function toScreen(l: Lie, h: number, gx: number, gy: number): { x: number; y: number } {
  const [u, v] = [(gx - l.x) / l.scale, (gy - l.y) / l.scale];
  return l.turned ? { x: v, y: h - u } : { x: u, y: v };
}
export function toGlass(l: Lie, h: number, x: number, y: number): { x: number; y: number } {
  const [u, v] = l.turned ? [h - y, x] : [x, y];
  return { x: l.x + u * l.scale, y: l.y + v * l.scale };
}
/** Never so far that the picture is lost. */
export function tame(l: Lie, w: number, h: number, room: { w: number; h: number }): Lie {
  const least = fit(w, h, room, l.turned).scale;
  const scale = Math.min(Math.max(l.scale, least), Math.max(4, least * 4));
  const [pw, ph] = l.turned ? [h * scale, w * scale] : [w * scale, h * scale];
  const hold = (at: number, size: number, space: number) => size <= space ? (space - size) / 2 : Math.min(0, Math.max(space - size, at));
  return { ...l, scale, x: hold(l.x, pw, room.w), y: hold(l.y, ph, room.h) };
}
