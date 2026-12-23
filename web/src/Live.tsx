import { useCallback, useEffect, useRef, useState, type PointerEvent as Touch } from 'react';
import { sayWhy } from './api';
import { usePc } from './pc';
import { useAction } from './App';
import { Icon } from './Icon';
import { fit, LiveLine, tame, toGlass, toScreen, type Lie, type LiveState, type PointerAt } from './line';
import { useOpenPc } from './Open';
import { phone } from './phone';
import { useShell } from './shell';

/** Before the screen: one tap and the face or finger. Then the whole phone is the screen. */
export function Screen({ fail, enter, onLeft, onFull }: { fail: (e: unknown) => boolean; enter: boolean; onLeft: () => void; onFull: (on: boolean) => void }) {
  const pc = usePc();
  const { pcs, showAll } = useShell();
  // He came from the page with several screens, where this one is open already.
  const [open, setOpen] = useState(enter);
  const [ready, setReady] = useState(false);
  const [why, setWhy] = useState<string | null>(null);
  const [looked, setLooked] = useState(false);
  const { busy, why: failed, ask } = useOpenPc(fail);
  // After the end, the PC knows best why. If it does not say, the word that the line ended with stays.
  const look = useCallback(async (ended: string | null = null) => { try { const s = await pc.liveState(); setReady(s.open); setWhy(s.why ?? ended); } catch (e) { if (!fail(e)) setWhy(sayWhy(e)); } setLooked(true); }, [fail]);
  useEffect(() => { void look(); }, [look]);
  useEffect(() => { onFull(open); return () => onFull(false); }, [open, onFull]);
  if (open) return <Glass onEnd={(w) => { setOpen(false); setWhy(w); void look(w); if (w) window.setTimeout(() => void look(w), 1500); onLeft(); }} />;
  return (
    <main className="before">
      <h1>Screen</h1>
      <div className="monitor" aria-hidden="true"><i /><i /><i /></div>
      <p>See your PC live and use it with your fingers. It also works on Windows’ permission windows and the sign-in screen.</p>
      {why && looked && <p className="note" role="note">{why}</p>}
      <button className="main wide" disabled={busy || !looked} onClick={() => { if (ready) setOpen(true); else void ask(() => setOpen(true)); }}>{busy ? 'Waiting for you…' : 'Open the screen'}</button>
      {pcs.length > 1 && <button className="small" onClick={showAll}>See your PCs together</button>}
      {ready && <button className="small" disabled={busy} onClick={() => { void pc.liveStop().catch(() => {}); setReady(false); }}>Close the PC again</button>}
      {failed && <p className="bad" role="alert">{failed}</p>}
      <p className="quiet">{ready ? 'The PC is open for this phone.' : 'Opens with your face or finger.'} What you type is not stored anywhere.</p>
    </main>
  );
}

type Mode = 'touch' | 'mouse';
type Sheet = 'none' | 'keys' | 'more' | 'text';
const TAP = 9, LONG = 420, DOUBLE = 330;
const HOLD = ['Ctrl', 'Alt', 'Shift', 'Win'] as const;
type Held = (typeof HOLD)[number];
const saved = (): Mode => { try { return localStorage.getItem('live-mode') === 'mouse' ? 'mouse' : 'touch'; } catch { return 'touch'; } };

function Glass({ onEnd }: { onEnd: (why: string | null) => void }) {
  const pc = usePc();
  const { pcs } = useShell();
  const stage = useRef<HTMLElement>(null), canvas = useRef<HTMLCanvasElement>(null), arrow = useRef<HTMLDivElement>(null), typing = useRef<HTMLTextAreaElement>(null);
  const line = useRef<LiveLine | null>(null);
  const [state, setState] = useState<LiveState | null>(null);
  const [mode, setMode] = useState<Mode>(saved);
  const [sheet, setSheet] = useState<Sheet>('none');
  const [bar, setBar] = useState(true);
  const [held, setHeld] = useState<Held[]>([]);
  const [word, setWord] = useState<string | null>(null);
  const [turned, setTurned] = useState(false);
  const lie = useRef<Lie>({ x: 0, y: 0, scale: 1, turned: false });
  const size = useRef({ w: 0, h: 0 });
  const room = useRef({ w: 1, h: 1 });
  const mouse = useRef<PointerAt>({ x: 0, y: 0, kind: 1 });
  const told = useRef(0);
  const { busy, why, run } = useAction();

  const place = useCallback((next: Lie) => {
    const l = tame(next, size.current.w || 1, size.current.h || 1, room.current);
    lie.current = l;
    const c = canvas.current, a = arrow.current;
    if (c) c.style.transform = l.turned ? `translate(${l.x + size.current.h * l.scale}px, ${l.y}px) rotate(90deg) scale(${l.scale})` : `translate(${l.x}px, ${l.y}px) scale(${l.scale})`;
    if (a) {
      const p = toGlass(l, size.current.h, mouse.current.x, mouse.current.y);
      a.style.transform = `translate(${p.x}px, ${p.y}px)${l.turned ? ' rotate(90deg)' : ''}`;
      a.hidden = mouse.current.kind === 0;
      a.dataset.kind = String(mouse.current.kind);
    }
    // The PC first makes that part exact which can be seen here.
    window.clearTimeout(told.current);
    told.current = window.setTimeout(() => {
      const [p, q] = [toScreen(l, size.current.h, 0, 0), toScreen(l, size.current.h, room.current.w, room.current.h)];
      if (size.current.w > 0) line.current?.send({ view: [Math.min(p.x, q.x), Math.min(p.y, q.y), Math.abs(q.x - p.x), Math.abs(q.y - p.y)] });
    }, 150);
  }, []);

  /** The room that is left when the phone's keyboard is open, or when the phone was turned. */
  const measure = useCallback((anew: boolean) => {
    const s = stage.current;
    if (!s) return;
    const v = window.visualViewport;
    const h = v ? Math.min(v.height, window.innerHeight) : window.innerHeight;
    s.style.height = `${h}px`;
    s.style.transform = v && v.offsetTop > 0 ? `translateY(${v.offsetTop}px)` : '';
    const before = room.current;
    room.current = { w: s.clientWidth, h: s.clientHeight };
    if (anew) { place(fit(size.current.w, size.current.h, room.current, lie.current.turned)); return; }
    const small = Math.abs(lie.current.scale - fit(size.current.w, size.current.h, before, lie.current.turned).scale) < 0.001;
    if (small && room.current.w !== before.w) { place(fit(size.current.w, size.current.h, room.current, lie.current.turned)); return; }
    // The keyboard came up: what he works on stays in view.
    const at = toGlass(lie.current, size.current.h, mouse.current.x, mouse.current.y);
    place(at.y > room.current.h - 60 ? { ...lie.current, y: lie.current.y - (at.y - room.current.h * 0.5) } : lie.current);
  }, [place]);

  useEffect(() => {
    const c = canvas.current;
    if (!c) return;
    const l = new LiveLine(pc.base, pc.liveState, c, (s) => {
      if (s.w !== size.current.w || s.h !== size.current.h) { size.current = { w: s.w, h: s.h }; mouse.current = { x: s.w / 2, y: s.h / 2, kind: 1 }; measure(true); }
      setState(s);
    });
    l.onPointer = (p) => { mouse.current = p; place(lie.current); };
    line.current = l;
    const release = phone.keepAwake();
    phone.fullScreen(stage.current);
    const fresh = () => measure(false);
    window.visualViewport?.addEventListener('resize', fresh); window.visualViewport?.addEventListener('scroll', fresh); window.addEventListener('resize', fresh); window.addEventListener('orientationchange', fresh);
    measure(true);
    return () => {
      window.visualViewport?.removeEventListener('resize', fresh); window.visualViewport?.removeEventListener('scroll', fresh); window.removeEventListener('resize', fresh); window.removeEventListener('orientationchange', fresh);
      release(); phone.normalScreen(); l.close(); line.current = null;
    };
  }, [measure, place]);
  useEffect(() => { if (state?.line === 'ended') onEnd(state.why); }, [state, onEnd]);
  useEffect(() => { try { localStorage.setItem('live-mode', mode); } catch { /* Not kept then. */ } }, [mode]);
  useEffect(() => { lie.current = { ...lie.current, turned }; measure(true); }, [turned, measure]);
  useEffect(() => { if (!word) return; const t = window.setTimeout(() => setWord(null), 3500); return () => window.clearTimeout(t); }, [word]);

  const send = (o: Record<string, unknown>) => { line.current?.send(o); };
  const spend = () => { const m = held.map((k) => k as string); if (m.length) setHeld([]); return m; };
  const key = (k: string, m: string[] = []) => { phone.tick(); send({ k, m: [...spend(), ...m] }); };

  // ---------------------------------------------------------------- fingers

  const fingers = useRef(new Map<number, { x: number; y: number }>());
  const g = useRef({ began: { x: 0, y: 0 }, at: 0, moved: false, down: false, most: 0, timer: 0, long: false, last: 0, lastAt: { x: 0, y: 0 }, spread: 0, mid: { x: 0, y: 0 }, wheel: { x: 0, y: 0 }, kind: 'none' as 'none' | 'zoom' | 'scroll' });
  const spot = (e: Touch) => { const r = e.currentTarget.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
  const pair = () => { const [a, b] = [...fingers.current.values()]; return a && b ? { mid: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }, spread: Math.hypot(a.x - b.x, a.y - b.y) } : null; };
  const point = (p: { x: number; y: number }) => { const s = toScreen(lie.current, size.current.h, p.x, p.y); return { x: Math.round(Math.min(Math.max(s.x, 0), size.current.w - 1)), y: Math.round(Math.min(Math.max(s.y, 0), size.current.h - 1)) }; };
  /** The arrow moves here at once. The PC's own word about it follows a moment later. */
  const moveTo = (x: number, y: number) => { mouse.current = { ...mouse.current, x, y, kind: mouse.current.kind || 1 }; send({ p: [x, y] }); place(lie.current); };
  const press = (b: number, times = 1) => { for (let i = 0; i < times; i++) { send({ b: [b, true] }); send({ b: [b, false] }); } };
  const wheel = (dx: number, dy: number) => {
    // Turned like the finger, collected to whole steps of Windows.
    const [ax, ay] = lie.current.turned ? [dy, -dx] : [dx, dy], w = g.current.wheel;
    w.x += ax * 3; w.y += ay * 3;
    const [sx, sy] = [Math.trunc(w.x / 30) * 30, Math.trunc(w.y / 30) * 30];
    if (sx || sy) { w.x -= sx; w.y -= sy; send({ w: [-sx, -sy] }); }
  };

  const down = (e: Touch<HTMLDivElement>) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    try { e.currentTarget.setPointerCapture(e.pointerId); } catch { /* It was lifted already. */ }
    const p = spot(e), s = g.current;
    fingers.current.set(e.pointerId, p);
    s.most = Math.max(s.most, fingers.current.size);
    if (fingers.current.size === 1) {
      Object.assign(s, { began: p, at: Date.now(), moved: false, long: false, most: 1, kind: 'none', wheel: { x: 0, y: 0 } });
      window.clearTimeout(s.timer);
      s.timer = window.setTimeout(() => {
        if (s.moved || fingers.current.size !== 1) return;
        s.long = true; phone.tick();
        // From now on the finger drags. If it is lifted without a move, it was a right click.
        if (mode === 'touch') { const t = point(s.began); moveTo(t.x, t.y); }
      }, LONG);
      // Tapped twice, and the second time held: that drags too.
      if (mode === 'mouse' && Date.now() - s.last < DOUBLE) { s.down = true; send({ b: [0, true] }); }
    } else {
      window.clearTimeout(s.timer);
      const two = pair();
      if (two) Object.assign(s, { spread: two.spread, mid: two.mid });
    }
  };
  const move = (e: Touch<HTMLDivElement>) => {
    const before = fingers.current.get(e.pointerId);
    if (!before) return;
    const p = spot(e), s = g.current;
    fingers.current.set(e.pointerId, p);
    const [dx, dy] = [p.x - before.x, p.y - before.y];
    if (!s.moved && Math.hypot(p.x - s.began.x, p.y - s.began.y) < TAP && fingers.current.size === 1) return;
    if (fingers.current.size === 1 && s.most === 1) {
      const first = !s.moved;
      s.moved = true;
      if (!s.long) window.clearTimeout(s.timer);
      if (mode === 'mouse') {
        // Slow is exact, quick goes far.
        const speed = Math.min(3.2, 0.9 + Math.hypot(dx, dy) / 9) / Math.max(lie.current.scale, 0.25) * 0.75;
        const [ax, ay] = lie.current.turned ? [dy, -dx] : [dx, dy];
        if (s.long && first && !s.down) { s.down = true; send({ b: [0, true] }); }
        moveTo(Math.round(Math.min(Math.max(mouse.current.x + ax * speed, 0), size.current.w - 1)), Math.round(Math.min(Math.max(mouse.current.y + ay * speed, 0), size.current.h - 1)));
        follow();
      } else if (s.long || s.down) {
        if (!s.down) { s.down = true; send({ b: [0, true] }); }
        const t = point(p); moveTo(t.x, t.y);
      } else {
        if (first) { const t = point(s.began); moveTo(t.x, t.y); }
        wheel(dx, dy);
      }
      return;
    }
    const two = pair();
    if (!two) return;
    s.moved = true;
    if (s.kind === 'none') {
      if (Math.abs(two.spread - s.spread) > 14) s.kind = 'zoom';
      else if (Math.hypot(two.mid.x - s.mid.x, two.mid.y - s.mid.y) > 10) s.kind = mode === 'mouse' ? 'scroll' : 'zoom';
      else return;
      Object.assign(s, { spread: two.spread, mid: two.mid });
      return;
    }
    if (s.kind === 'scroll') wheel(two.mid.x - s.mid.x, two.mid.y - s.mid.y);
    else {
      const l = lie.current, by = two.spread / Math.max(s.spread, 1), next = tame({ ...l, scale: l.scale * by }, size.current.w, size.current.h, room.current).scale / l.scale;
      place({ ...l, scale: l.scale * next, x: two.mid.x - (s.mid.x - l.x) * next, y: two.mid.y - (s.mid.y - l.y) * next });
    }
    Object.assign(s, { spread: two.spread, mid: two.mid });
  };
  /** In mouse mode the view goes with the arrow. */
  const follow = () => {
    const a = toGlass(lie.current, size.current.h, mouse.current.x, mouse.current.y), edge = 48;
    const [x, y] = [a.x < edge ? edge - a.x : a.x > room.current.w - edge ? room.current.w - edge - a.x : 0, a.y < edge ? edge - a.y : a.y > room.current.h - edge ? room.current.h - edge - a.y : 0];
    if (x || y) place({ ...lie.current, x: lie.current.x + x, y: lie.current.y + y });
  };
  const up = (e: Touch<HTMLDivElement>) => {
    if (!fingers.current.delete(e.pointerId)) return;
    const s = g.current;
    if (fingers.current.size > 0) { const two = pair(); if (two) Object.assign(s, { spread: two.spread, mid: two.mid }); return; }
    window.clearTimeout(s.timer);
    if (s.down) { s.down = false; send({ b: [0, false] }); if (!s.moved && mode === 'mouse') press(0); s.last = 0; return; }
    if (e.type === 'pointercancel' || s.moved) return;
    if (s.most === 2) { phone.tick(); press(1); return; }
    if (s.most > 2) return;
    if (s.long) { phone.tick(); press(1); return; }
    if (mode === 'touch') {
      // Two quick taps hit the same point, or Windows would not see a double click.
      const again = Date.now() - s.last < DOUBLE && Math.hypot(s.began.x - s.lastAt.x, s.began.y - s.lastAt.y) < 30;
      if (!again) { const t = point(s.began); moveTo(t.x, t.y); s.lastAt = s.began; }
    }
    press(0); s.last = Date.now();
  };

  // ---------------------------------------------------------------- the phone's keyboard

  // Some spaces stand in the field all the time, so that also "delete" is noticed. What is new or gone since the last look goes to the PC.
  const EMPTY = '        ';
  const was = useRef(EMPTY);
  const typed = () => {
    const f = typing.current;
    if (!f) return;
    const [old, now] = [was.current, f.value];
    let same = 0;
    while (same < old.length && same < now.length && old[same] === now[same]) same++;
    const gone = [...old.slice(same)].length, fresh = now.slice(same);
    for (let i = 0; i < gone; i++) send({ k: 'Backspace' });
    if (fresh) {
      const m = held.length && [...fresh].length === 1 ? spend() : [];
      if (m.length && /^[a-z0-9]$/i.test(fresh)) send({ k: fresh, m }); else send({ t: fresh });
    }
    was.current = now;
    if (now.length > 200 || now.length < EMPTY.length || now.includes('\n')) { f.value = was.current = EMPTY; f.setSelectionRange(EMPTY.length, EMPTY.length); }
  };
  const keyboard = () => {
    const f = typing.current;
    if (!f) return;
    if (document.activeElement === f) { f.blur(); return; }
    f.value = was.current = EMPTY; f.focus({ preventScroll: true }); f.setSelectionRange(EMPTY.length, EMPTY.length);
  };

  const s = state;
  const note = s?.line === 'broken' ? 'The line broke. Joining again…' : !s || s.line === 'joining' ? 'Joining…' : s.desk === 'none' ? 'The PC shows no picture just now' : s.slow ? 'The line is slow' : s.desk === 'secure' ? 'Windows asks for you: permission or sign-in' : null;
  const quick = (label: string, k: string, m: string[] = []) => <button key={label} onClick={() => key(k, m)}>{label}</button>;
  return (
    <main className="glass" ref={stage}>
      <div className="surface" role="application" aria-label="The screen of the PC" onPointerDown={down} onPointerMove={move} onPointerUp={up} onPointerCancel={up} onContextMenu={(e) => e.preventDefault()}>
        <canvas ref={canvas} className={s?.line === 'on' ? '' : 'dim'} />
        <div ref={arrow} className="arrow" hidden aria-hidden="true"><svg viewBox="0 0 24 24"><path d="M4 2 L4 19 L8.6 14.9 L11.6 21.6 L14.6 20.3 L11.7 13.8 L18 13.4 Z" /></svg></div>
      </div>
      <textarea ref={typing} className="typing" aria-label="Type on the PC" autoComplete="off" autoCorrect="off" autoCapitalize="off" spellCheck={false} onInput={typed} onKeyDown={(e) => { if (e.key === 'Tab' || e.key === 'Escape' || e.key.startsWith('Arrow')) { e.preventDefault(); key(e.key.replace('Arrow', '')); } }} />
      {pcs.length > 1 && <p className="whose">{pcs.find((p) => p.base === pc.base)?.name}</p>}
      {note && <p className="chip" role="status">{note}</p>}
      {word && <p className="chip" role="status">{word}</p>}
      {sheet !== 'none' && (
        <div className="sheet" role="group" aria-label={sheet === 'keys' ? 'Special keys' : sheet === 'more' ? 'More' : 'Send text'}>
          {sheet === 'keys' && <>
            <div className="keys">{HOLD.map((k) => <button key={k} aria-pressed={held.includes(k)} onClick={() => { phone.tick(); setHeld(held.includes(k) ? held.filter((x) => x !== k) : [...held, k]); }}>{k}</button>)}</div>
            <div className="keys">{quick('Esc', 'Escape')}{quick('Tab', 'Tab')}{quick('Enter', 'Enter')}{quick('Del', 'Delete')}</div>
            <div className="keys">{quick('Left', 'Left')}{quick('Up', 'Up')}{quick('Down', 'Down')}{quick('Right', 'Right')}</div>
            <div className="keys">{quick('Home', 'Home')}{quick('End', 'End')}{quick('Pg up', 'PageUp')}{quick('Pg dn', 'PageDown')}</div>
            <div className="keys">{quick('Back', 'Backspace')}{quick('Insert', 'Insert')}{quick('PrtSc', 'PrintScreen')}{quick('Menu', 'Menu')}</div>
            <div className="keys six">{Array.from({ length: 12 }, (_, i) => quick(`F${i + 1}`, `F${i + 1}`))}</div>
          </>}
          {sheet === 'more' && <>
            <div className="keys three">
              {quick('Copy', 'C', ['Ctrl'])}{quick('Paste', 'V', ['Ctrl'])}{quick('Cut', 'X', ['Ctrl'])}
              {quick('Undo', 'Z', ['Ctrl'])}{quick('Select all', 'A', ['Ctrl'])}{quick('Save', 'S', ['Ctrl'])}
            </div>
            <div className="keys three">
              {quick('Start menu', 'Win')}{quick('Next window', 'Tab', ['Alt'])}{quick('Desktop', 'D', ['Win'])}
              {quick('Close window', 'F4', ['Alt'])}{quick('Task Manager', 'Escape', ['Ctrl', 'Shift'])}{quick('Explorer', 'E', ['Win'])}
            </div>
            <div className="keys three">
              {quick('Quieter', 'VolumeDown')}{quick('Louder', 'VolumeUp')}{quick('Mute', 'VolumeMute')}
              <button disabled={busy} onClick={() => run(async () => { await pc.liveAttention(); setSheet('none'); })}>Ctrl+Alt+Del</button>
              <button onClick={() => { send({ lock: true }); setSheet('none'); }}>Lock the PC</button>
              <button onClick={() => { setTurned(!turned); setSheet('none'); }}>Turn picture</button>
            </div>
            <div className="keys two">
              <button onClick={() => setSheet('text')}>Send text to the PC</button>
              <button disabled={busy} onClick={() => run(async () => { const t = await line.current?.copy(); if (!t) { setWord('Nothing is copied on the PC'); return; } await phone.copy(t); setWord('Copied to your phone'); })}>Copy from the PC</button>
            </div>
            {(s?.screens.length ?? 0) > 1 && <div className="keys two">{s!.screens.map((m) => <button key={m.id} aria-pressed={m.id === s!.screen} onClick={() => { send({ monitor: m.id }); setSheet('none'); }}>{m.name}</button>)}</div>}
            {s && s.w > 0 && <p className="quiet">{s.w} × {s.h}, the full sharpness of this monitor</p>}
            {why && <p className="bad" role="alert">{why}</p>}
          </>}
          {sheet === 'text' && <SendText onSend={(t, type) => { if (type) { for (let i = 0; i < t.length; i += 4000) send({ t: t.slice(i, i + 4000) }); setWord('Typed on the PC'); } else { send({ paste: t }); window.setTimeout(() => send({ k: 'V', m: ['Ctrl'] }), 350); setWord('Pasted on the PC'); } setSheet('none'); }} />}
        </div>
      )}
      <div className={bar ? 'dock' : 'dock shut'} role="toolbar" aria-label="Screen tools">
        {bar && <>
          <button aria-label="Keyboard" onPointerDown={(e) => e.preventDefault()} onClick={keyboard}><Icon name="keyboard" /></button>
          <button aria-label="Special keys" aria-pressed={sheet === 'keys' || held.length > 0} onPointerDown={(e) => e.preventDefault()} onClick={() => setSheet(sheet === 'keys' ? 'none' : 'keys')}><Icon name="command" /></button>
          <button aria-label={mode === 'touch' ? 'Tap where you point. Change to mouse' : 'Finger moves the mouse. Change to touch'} onClick={() => { const m = mode === 'touch' ? 'mouse' : 'touch'; setMode(m); setWord(m === 'touch' ? 'Touch: tap where you want to click' : 'Mouse: slide to move the arrow, tap to click'); }}><Icon name={mode} /></button>
          <button aria-label="Whole picture" onClick={() => measure(true)}><Icon name="fit" /></button>
          <button aria-label="More" aria-pressed={sheet === 'more'} onClick={() => setSheet(sheet === 'more' ? 'none' : 'more')}><Icon name="more" /></button>
          <button className="end" aria-label="Close the screen" onClick={() => onEnd(null)}><Icon name="close" /></button>
        </>}
        <button aria-label={bar ? 'Hide the tools' : 'Show the tools'} onClick={() => { setBar(!bar); setSheet('none'); }}><Icon name={bar ? 'hide' : 'show'} /></button>
      </div>
    </main>
  );
}

function SendText({ onSend }: { onSend: (text: string, type: boolean) => void }) {
  const [text, setText] = useState('');
  return <form className="sendtext" onSubmit={(e) => { e.preventDefault(); if (text) onSend(text, false); }}>
    <label htmlFor="long">Text for the PC</label>
    <textarea id="long" rows={4} value={text} onChange={(e) => setText(e.target.value)} />
    <div className="keys"><button className="main" disabled={!text}>Paste it there</button><button type="button" disabled={!text} onClick={() => onSend(text, true)}>Type it letter by letter</button></div>
  </form>;
}
