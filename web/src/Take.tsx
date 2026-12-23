import { useCallback, useState } from 'react';
import type { Fetched } from './api';
import { phone } from './phone';

export const size = (n: number) => n < 1000 ? `${n} ${n === 1 ? 'byte' : 'bytes'}` : n < 1e6 ? `${Math.round(n / 1e3)} KB` : n < 1e9 ? `${(n / 1e6).toFixed(n < 1e7 ? 1 : 0)} MB` : `${(n / 1e9).toFixed(1)} GB`;
export interface Work { name: string; part: number | null; note: string; stop: () => void }

/** Brings a file from the PC to this phone, in the way that this phone can do it. */
export function useTake() {
  const [work, setWork] = useState<Work | null>(null);
  const [ready, setReady] = useState<Fetched | null>(null);
  const offer = useCallback(async (d: Fetched) => {
    setWork(null);
    if (!phone.strands) { setReady(d); phone.fetchFile(d.url, d.name); return; }
    if (d.size > phone.largest || d.size === 0) { setReady(d); return; }
    const stop = new AbortController();
    try { const file = await phone.load(d.url, d.name, d.size, (part) => setWork({ name: d.name, part, note: size(d.size), stop: () => stop.abort() }), stop.signal); setReady({ ...d, ...(phone.canShare(file) ? { file } : {}) }); }
    catch (e) { if (!stop.signal.aborted) { setReady(d); throw e; } }
    finally { setWork(null); }
  }, []);
  return { work, setWork, ready, setReady, offer };
}

export function Loading({ w }: { w: Work }) {
  return <div className="work" role="status"><p className="wrap"><b>{w.name}</b> {w.note}{w.part !== null && `, ${Math.round(w.part * 100)}%`}</p>{w.part !== null && <div className="track"><i style={{ width: `${w.part * 100}%` }} /></div>}<button className="small" onClick={w.stop}>Stop</button></div>;
}

type Run = (work: () => Promise<void>, off?: (e: unknown) => boolean) => Promise<void>;
export function Ready({ d, busy, run, off, onSaid, onDone }: { d: Fetched; busy: boolean; run: Run; off: (e: unknown) => boolean; onSaid: (s: string) => void; onDone: () => void }) {
  return <div className="work ready"><p className="wrap"><b>{d.name}</b> {size(d.size)}</p>
    {d.left ? <p className="bad">{d.left} {d.left === 1 ? 'thing' : 'things'} could not be packed. The list is inside, in “NOT IN THIS ZIP.txt”.</p> : null}
    {d.file ? <p className="quiet">It is here. Save it now: choose “Save to Files”, or “Save Image” for a picture.</p> : phone.strands ? <p className="quiet">{d.size > phone.largest ? 'This one is large, so Safari fetches it. It goes on by itself after a break.' : 'Safari fetches it.'}</p> : <p className="quiet">It is in the downloads of your phone. If nothing came, tap Download.</p>}
    <div className="keys">
      {d.file && <button className="main" disabled={busy} onClick={() => run(async () => { if (await phone.share(d.file!)) { onSaid(`${d.name} was handed over.`); onDone(); } }, off)}>Save to this phone</button>}
      {phone.strands ? <><a className="button" href={phone.safari(d.url)}>Download in Safari</a><button onClick={() => run(async () => { await phone.copy(location.origin + d.url); onSaid('Copied. Paste it into the address line of Safari.'); }, off)}>Copy the link</button></> : <a className="button" href={d.url} download={d.name}>Download</a>}
      <button onClick={onDone}>Done</button>
    </div></div>;
}
