import { useEffect, useRef, useState } from 'react';
import { ApiError, sayWhy } from './api';
import { useAction } from './App';
import { LiveLine, type LiveState } from './line';
import { openPc } from './Open';
import { PcHere, usePc } from './pc';
import { phone } from './phone';
import { MOST_SCREENS, pcAt, useShell, type Known } from './shell';

/** The live screens of several PCs next to each other. One tap makes one of them large, and then the fingers work there and nowhere else. */
export function Wall({ onBack, onEnter }: { onBack: () => void; onEnter: (base: string) => void }) {
  const { pcs } = useShell();
  const [seen, setSeen] = useState(() => pcs.slice(0, MOST_SCREENS).map((p) => p.base));
  useEffect(() => phone.keepAwake(), []);
  const change = (base: string) => setSeen((s) => s.includes(base) ? s.filter((b) => b !== base) : [...s, base]);
  return (
    <main className="wall">
      <header><h1>Your PCs</h1><button className="small" onClick={onBack}>Back</button></header>
      {pcs.length > MOST_SCREENS && <div className="keys" role="group" aria-label={`Choose up to ${MOST_SCREENS}`}>{pcs.map((p) => <button key={p.base} aria-pressed={seen.includes(p.base)} disabled={!seen.includes(p.base) && seen.length >= MOST_SCREENS} onClick={() => change(p.base)}>{p.name}</button>)}</div>}
      <div className="tiles">{pcs.filter((p) => seen.includes(p.base)).map((p) => <PcHere.Provider key={p.base} value={pcAt(p.base)}><Tile pc={p} onEnter={() => onEnter(p.base)} /></PcHere.Provider>)}</div>
      <p className="quiet">Tap a screen to work on that PC.</p>
    </main>
  );
}

function Tile({ pc: known, onEnter }: { pc: Known; onEnter: () => void }) {
  const pc = usePc();
  const canvas = useRef<HTMLCanvasElement>(null);
  const [open, setOpen] = useState(false);
  const [state, setState] = useState<LiveState | null>(null);
  const [word, setWord] = useState<string | null>('Knocking…');
  const [round, setRound] = useState(0);
  const { busy, why, run } = useAction();
  useEffect(() => {
    let over = false;
    pc.liveState().then((s) => { if (!over) { setOpen(s.open); setWord(s.open ? null : s.why ?? 'Closed.'); } })
      .catch((e: unknown) => { if (!over) setWord(e instanceof ApiError && e.kind === 'sign-in' ? 'Locked.' : sayWhy(e)); });
    return () => { over = true; };
  }, [pc, round]);
  useEffect(() => {
    if (!open || !canvas.current) return;
    const l = new LiveLine(pc.base, pc.liveState, canvas.current, (s) => { setState(s); if (s.line === 'ended') { setOpen(false); setWord(s.why ?? 'Closed.'); } }, true);
    return () => l.close();
  }, [pc, open]);
  const says = open ? (state?.line !== 'on' ? 'Joining…' : state.slow ? 'The line is slow.' : 'Live') : word;
  return (
    <section className="tile" aria-label={known.name}>
      <button className="pane" disabled={!open} aria-label={`Work on ${known.name}`} onClick={onEnter}><canvas ref={canvas} hidden={!open} /></button>
      <div><b>{known.name}</b><span className="quiet" role="status">{says}</span>
        {!open && <button className="small" disabled={busy} onClick={() => run(async () => { await openPc(pc); setOpen(true); setWord(null); })}>{busy ? 'Waiting for you…' : 'Open'}</button>}
        {!open && <button className="plainly" onClick={() => setRound(round + 1)}>Look again</button>}</div>
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}
