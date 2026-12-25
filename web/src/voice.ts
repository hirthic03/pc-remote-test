/** Listens to the owner, cuts what he says at his pauses, and lets his own PC write it down. Nothing goes to anybody else. */
export const RATE = 16000;
const FRAME = 320; // 20 ms

/** Brings the sound from whatever the phone records down to 16000 a second, without the whistling that plain leaving out would make. */
export class Down {
  private last = new Float32Array(0); private at = 0;
  private readonly step: number; private readonly half: number; private readonly table: Float32Array;
  constructor(rate: number) {
    this.step = rate / RATE; this.half = Math.ceil(16 * Math.max(1, this.step));
    // A window of sinc, 64 places between two samples.
    const cut = 0.92 / Math.max(1, this.step); this.table = new Float32Array((2 * this.half + 1) * 64 + 1);
    for (let i = 0; i < this.table.length; i++) { const x = i / 64 - this.half, w = 0.5 + 0.5 * Math.cos(Math.PI * Math.max(-1, Math.min(1, x / this.half))); this.table[i] = (x === 0 ? cut : Math.sin(Math.PI * cut * x) / (Math.PI * x)) * w; }
  }
  push(more: Float32Array): Float32Array {
    if (this.step === 1) return more;
    const all = new Float32Array(this.last.length + more.length); all.set(this.last); all.set(more, this.last.length);
    const out: number[] = [];
    while (Math.floor(this.at) + this.half + 1 < all.length) {
      const mid = Math.floor(this.at), part = this.at - mid; let sum = 0;
      for (let k = -this.half + 1; k <= this.half; k++) { const i = mid + k; if (i >= 0) sum += all[i]! * this.table[Math.round((k - part + this.half) * 64)]!; }
      out.push(sum); this.at += this.step;
    }
    const drop = Math.max(0, Math.floor(this.at) - this.half); this.last = all.slice(drop); this.at -= drop;
    return Float32Array.from(out);
  }
}

/**
 * Hears where he speaks and where he pauses. A piece is cut in a pause once it is long enough, and at the latest after 24 seconds, there at the quietest place of the last five.
 * So the first words are written down while he still speaks, and no word is cut in two.
 * What comes out is everything he said: only what is surely the quiet room before, after and between is left out. Whether there were words in it, the PC decides, and not these few lines.
 */
export class Cutter {
  private sound: Float32Array[] = []; private power: number[] = []; private rest = new Float32Array(0);
  /** The last eight seconds, each point the mean of 60 ms. Their lowest is the room. */
  private smooth: number[] = []; private three: number[] = []; private run: number[] = []; private half: number[] = []; private top = 0; private before = 0; private high = 0;
  private spoke = false; private alive = 0; private clock = 0; private bursts: number[] = [];
  /** Frames since the last voice, and whether there was any at all. */
  silent = 0; heard = false; level = 0;
  /** Grows with every moment of voice, so that one can see whether he has said more. */
  voiced = 0;
  constructor(private readonly onPiece: (pcm: Int16Array) => void) {}
  push(s: Float32Array): void {
    const all = new Float32Array(this.rest.length + s.length); all.set(this.rest); all.set(s, this.rest.length);
    let i = 0; for (; i + FRAME <= all.length; i += FRAME) this.frame(all.slice(i, i + FRAME));
    this.rest = all.slice(i);
  }
  private frame(f: Float32Array): void {
    // Without the rumble below a voice: steps, wind, a car.
    let e = 0; for (const x of f) { const y = x - this.before + 0.94 * this.high; this.before = x; this.high = y; e += y * y; }
    const p = Math.sqrt(e / FRAME);
    this.three.push(p); if (this.three.length > 5) this.three.shift();
    const near = this.three.slice(-3), mean = near.reduce((x, y) => x + y, 0) / near.length, middle = [...this.three].sort((x, y) => x - y)[this.three.length >> 1]!;
    // A microphone that is just being switched on gives nothing at first, and that is not the room.
    if (this.alive < 15) { if (p > 0) this.alive++; } else { this.smooth.push(mean); if (this.smooth.length > 400) this.smooth.shift(); }
    const room = this.room();
    // How loud he is, by the middle one of five, so that a bang or a click does not count.
    this.top = Math.max(this.top * 0.999, middle);
    this.level = Math.max(this.level * 0.85, Math.min(1, Math.max(0, (Math.log10(p + 1e-6) + 3) / 2.2)));
    // Phones differ by a hundred times in loudness, so a voice is what stands out from its own room, and not what is louder than a fixed number. What is nearly as loud as he was is always him.
    const voice = p > Math.max(QUIET, room * 1.5, Math.min(room * 3, this.top * 0.2), this.top * 0.03);
    // He spoke from the first moment on, so the quietest that was ever heard is his own voice, and only its loud parts stand out. But they come and go, three times in three seconds. A fan does not.
    this.clock++; if (!voice && this.run.length >= 5 && Math.max(...this.run.slice(1, -1)) > 1.9 * room) this.bursts.push(this.clock);
    this.bursts = this.bursts.filter((c) => this.clock - c < 150);
    if (!voice) this.run = []; else { this.run.push(p); if (this.run.length > 25) this.run.shift(); }
    // A click is no voice, 100 ms are. And a voice goes up and down, while a fan stays as loud as it is.
    const inside = this.run.slice(1, -1);
    // Once he has begun, whatever is nearly as loud as he was and goes up and down is still him, also if he never pauses. To stop him in the middle would be worse than to wait too long.
    this.half.push(p); if (this.half.length > 25) this.half.shift();
    const on = this.heard && p > Math.max(QUIET, this.top * 0.2) && Math.max(...this.half) > 1.4 * Math.min(...this.half);
    if (on || inside.length >= 3 && (Math.max(...inside) > 1.5 * Math.min(...inside) || this.bursts.length >= 3)) { this.spoke = true; this.heard = true; this.silent = 0; this.voiced++; } else this.silent++;
    this.sound.push(f); this.power.push(p); const n = this.sound.length;
    if (this.spoke && this.silent >= 40 && n >= 250) this.cut(n - 20);
    else if (n >= 1200) { let best = n - 250; for (let k = n - 250; k < n - 5; k++) if (this.around(k) < this.around(best)) best = k; this.cut(best); }
  }
  private room(): number { return this.smooth.length ? Math.min(...this.smooth) * 1.2 : 0; }
  private around(k: number): number { return this.power[k - 1]! + this.power[k]! + this.power[k + 1]!; }
  private cut(at: number): void {
    const piece = this.sound.slice(0, at), power = this.power.slice(0, at); this.sound = this.sound.slice(at); this.power = this.power.slice(at); this.spoke = false;
    this.give(piece, power);
  }
  /** What would go out if he were done now. */
  peek(): Int16Array | null { return this.packed(this.sound, this.power); }
  private give(frames: Float32Array[], power: number[]): void { const pcm = this.packed(frames, power); if (pcm) { this.given++; this.onPiece(pcm); } }
  private packed(frames: Float32Array[], power: number[]): Int16Array | null {
    const over = Math.max(QUIET / 2, this.room() * 1.6), maybe = power.flatMap((p, k) => p > over ? [k] : []);
    // Less than a tenth of a second that is not the room: nobody can say a word in that.
    if (maybe.length < 5) return null;
    frames = frames.slice(Math.max(0, maybe[0]! - 16), maybe.at(-1)! + 17);
    const pcm = new Int16Array(frames.length * FRAME);
    frames.forEach((f, i) => { for (let k = 0; k < FRAME; k++) pcm[i * FRAME + k] = Math.max(-32768, Math.min(32767, Math.round(f[k]! * 32767))); });
    return pcm;
  }
  /** How many pieces went out. */
  given = 0;
  /** He is done: what is left goes out too. */
  end(): void {
    if (this.rest.length) { const last = new Float32Array(FRAME); last.set(this.rest); this.rest = new Float32Array(0); this.frame(last); }
    this.give(this.sound, this.power); this.sound = []; this.power = []; this.spoke = false;
  }
}
/** Below this there is nothing at all: a microphone that is switched off, or a phone that takes the room out by itself. */
const QUIET = 0.0002;

export type Tongue = 'auto' | 'en' | 'ms' | 'ta';
interface Piece { pcm: Int16Array; early?: Promise<Said | null> }
export interface Said { text: string; language: string | null; sure: number }
/** asking: for the microphone. busy: he is done, and the last words are being written down. away: the PC could not be reached, and what he said is kept. */
export interface Hearing { state: 'asking' | 'listening' | 'busy' | 'away'; level: number; text: string; seconds: number; left: number | null }
export type Why = 'none' | 'blocked' | 'taken' | 'silence' | 'broken';
export const WHY: Record<Why, string> = {
  none: 'This phone gives no microphone to web apps. Use the microphone on its keyboard instead.',
  blocked: 'The microphone is not allowed. Allow it for this app in the settings of your phone, then tap again.',
  taken: 'The microphone cannot be used now. Another app or a call may hold it.',
  silence: 'I heard nothing. Speak a little louder, or closer to the phone.',
  broken: 'The microphone stopped.',
};

/** Four seconds of silence after he has spoken mean that he is done. Nobody has to tap. */
const DONE = 200, NOTHING = 600, LONGEST = 5 * 60;
/** Milliseconds: how long a microphone may take to wake up before he is told to speak anyway, and how long it may give nothing at all. */
const WAKING = 1500, DEAD = 4000;

export class Voice {
  private stream: MediaStream | null = null; private audio: AudioContext | null = null; private node: AudioNode | null = null; private lock: { release(): Promise<void> } | null = null;
  private readonly cutter = new Cutter((pcm) => {
    // Nothing was said since the PC began with it: then it is that very sound, and it is not sent a second time.
    const same = this.early?.voiced === this.cutter.voiced ? this.early.said : undefined; if (same) this.early = null;
    this.pieces.push(same ? { pcm, early: same } : { pcm }); void this.work();
  });
  private readonly pieces: Piece[] = [];
  /** He has paused for a second and may be done. The PC writes it down already, and if he says no more, those words count. */
  private early: { voiced: number; said: Promise<Said | null>; back: boolean } | null = null; private readonly texts: Said[] = [];
  private over = false; private ended = false; private working = false; private away = false; private began = 0; private first = 0; private last = 0; private looked = 0; private timer = 0; private language: Tongue;
  constructor(
    private readonly hear: (pcm: Int16Array, language: Tongue) => Promise<Said>, tongue: Tongue,
    private readonly show: (h: Hearing) => void, private readonly done: (text: string, sure: number, language: string | null) => void, private readonly failed: (why: Why | Error) => void,
  ) { this.language = tongue; }

  async start(): Promise<void> {
    this.tell('asking');
    if (!navigator.mediaDevices?.getUserMedia || typeof AudioWorkletNode === 'undefined') return this.fail('none');
    // Made at once, in his tap. Later the iPhone does not let it sound.
    const audio = this.audio = new AudioContext();
    // Closed again before it ever ran, because he said no: Safari calls that an error, and it is none.
    audio.resume().catch(() => undefined);
    try { this.stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } }); }
    catch (e) { return this.fail(e instanceof DOMException && (e.name === 'NotAllowedError' || e.name === 'SecurityError') ? 'blocked' : e instanceof DOMException && e.name === 'NotFoundError' ? 'none' : 'taken'); }
    if (this.over) { this.close(); return; }
    try {
      await audio.audioWorklet.addModule('/ear.js'); await audio.resume();
      if (this.over) { this.close(); return; }
      const down = new Down(audio.sampleRate), ear = new AudioWorkletNode(audio, 'ear', { numberOfInputs: 1, numberOfOutputs: 1 });
      ear.port.onmessage = (e: MessageEvent<Float32Array>) => {
        if (this.ended) return;
        this.last = Date.now(); this.first ||= this.last;
        // A phone needs a moment until its microphone gives sound. "Listening" before that, and his first word would be lost.
        if (!this.began && (e.data.some((x) => x !== 0) || this.last - this.first > WAKING)) this.began = this.last;
        this.cutter.push(down.push(e.data));
      };
      // Without a way to the end, some phones do not run it at all. It gives out nothing.
      const mute = audio.createGain(); mute.gain.value = 0;
      audio.createMediaStreamSource(this.stream).connect(ear); ear.connect(mute); mute.connect(audio.destination); this.node = ear;
    } catch { return this.fail('broken'); }
    // A call comes in, the phone is locked, or he takes the right away: what was said until then still counts.
    this.stream.getAudioTracks().forEach((t) => { t.onended = () => { if (!this.ended) { if (this.some()) this.finish(); else this.fail('broken'); } }; });
    document.addEventListener('visibilitychange', this.hidden);
    const wake = (navigator as { wakeLock?: { request(kind: 'screen'): Promise<{ release(): Promise<void> }> } }).wakeLock;
    wake?.request('screen').then((l) => { if (this.over) void l.release(); else this.lock = l; }).catch(() => undefined);
    this.last = Date.now(); this.timer = window.setInterval(() => this.look(), 100);
  }
  /** Was there anything but the quiet room? In the first second it is not yet sure that it was a voice. When the microphone is taken away then, the PC decides, and no word is thrown away. */
  private some(): boolean { return this.cutter.heard || this.cutter.peek() !== null; }
  private readonly hidden = () => { if (document.visibilityState === 'hidden' && !this.ended) { if (this.some()) this.finish(); else this.cancel(); } };

  private look(): void {
    if (this.ended) return;
    // Another app or a call took the microphone, and some phones say nothing about it. What he said until then still counts.
    // When the page itself stood still for a moment, the sound of that time is still on its way.
    const stood = Date.now() - this.looked > 1000; this.looked = Date.now(); if (stood) return;
    if (Date.now() - this.last > DEAD) return this.some() ? this.finish() : this.fail('taken');
    if (!this.began) return;
    // The PC listens to it once more before he is told that there was nothing.
    if (!this.cutter.heard && this.cutter.silent > NOTHING) return this.finish();
    if (this.cutter.heard && this.cutter.silent > DONE || Date.now() - this.began > LONGEST * 1000) return this.finish();
    if (this.cutter.heard && this.cutter.silent > 50 && (!this.early || this.early.back && this.early.voiced !== this.cutter.voiced) && this.pieces.length === 0 && !this.working) {
      const pcm = this.cutter.peek();
      if (pcm) { const e = { voiced: this.cutter.voiced, said: this.hear(pcm, this.language).catch(() => null), back: false }; this.early = e; void e.said.then(() => { e.back = true; }); }
    }
    this.tell('listening');
  }
  private tell(state: Hearing['state']): void {
    if (this.over && state !== 'away') return;
    const left = this.cutter.heard && this.cutter.silent > 75 ? Math.ceil((DONE - this.cutter.silent) / 50) : null;
    this.show({ state, level: this.cutter.level, text: this.text(), seconds: this.began ? Math.floor((Date.now() - this.began) / 1000) : 0, left: state === 'listening' ? left : null });
  }
  private text(): string { return this.texts.map((t) => t.text).filter(Boolean).join(' '); }

  /** He is done speaking. */
  finish(): void { if (this.ended || this.over) return; this.ended = true; this.cutter.end(); this.close(); if (this.cutter.given === 0) return this.fail('silence'); this.tell('busy'); void this.work(); }
  cancel(): void { this.over = true; this.ended = true; this.close(); }
  /** After the PC could not be reached. */
  again(): void { this.away = false; this.tell('busy'); void this.work(); }
  private fail(why: Why | Error): void { if (this.over) return; this.cancel(); this.failed(why); }

  /** One piece after the other, in the order in which he said them. */
  private async work(): Promise<void> {
    if (this.working || this.away) return;
    this.working = true;
    try {
      while (this.pieces.length > 0 && !this.over) {
        const piece = this.pieces[0]!; let said: Said | null = piece.early ? await piece.early : null;
        if (this.over) return;
        for (let tries = 1; !said; tries++) {
          try { said = await this.hear(piece.pcm, this.language); }
          catch (e) {
            if (this.over) return;
            if (!(e instanceof Error && 'kind' in e && e.kind === 'away')) return this.fail(e instanceof Error ? e : new Error('That did not work.'));
            // A dead spot in the network. Nothing that he said is thrown away.
            if (tries >= 4) { if (this.ended) { this.away = true; this.show({ state: 'away', level: 0, text: this.text(), seconds: 0, left: null }); return; } tries = 3; }
            await new Promise((r) => setTimeout(r, 1500));
            if (this.over) return;
          }
        }
        this.pieces.shift(); this.texts.push(said);
        // What the first words were in, the others are in as well. That saves a second each time.
        if (said.text && said.language && this.language === 'auto') this.language = said.language as Tongue;
        this.tell(this.ended ? 'busy' : 'listening');
      }
      if (this.ended && !this.over && this.pieces.length === 0) {
        this.over = true; const words = this.texts.filter((t) => t.text);
        if (words.length === 0) { this.failed('silence'); return; }
        this.done(this.text(), Math.min(...words.map((t) => t.sure)), words[0]!.language);
      }
    } finally { this.working = false; }
  }

  private close(): void {
    window.clearInterval(this.timer); document.removeEventListener('visibilitychange', this.hidden);
    this.stream?.getTracks().forEach((t) => { t.onended = null; t.stop(); }); this.node?.disconnect(); void this.audio?.close().catch(() => undefined); void this.lock?.release().catch(() => undefined);
    this.stream = null; this.audio = null; this.node = null; this.lock = null;
  }
}
