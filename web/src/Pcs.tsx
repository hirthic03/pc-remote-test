import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { encode } from 'uqr';
import { ApiError, sayWhy, type Ask } from './api';
import { useAction } from './App';
import { phone } from './phone';
import { baseOf, hostOf, MOST_PCS, pcAt, useShell, type PcName } from './shell';

/** The PC whose page this is, and the way to the others. It is only there when he has more than one, and then on every page, so that he always sees which PC he speaks to. */
export function Which() {
  const { pcs, at, go } = useShell();
  const row = useRef<HTMLElement>(null);
  // With many PCs the row is wider than the phone. The one he works on is always in view.
  useEffect(() => { row.current?.querySelector('[aria-current]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' }); }, [at, pcs.length]);
  if (pcs.length < 2) return null;
  return <nav className="which" aria-label="Your PCs" ref={row}>{pcs.map((p) => <button key={p.base} aria-current={p.base === at ? 'true' : undefined} onClick={() => go(p.base)}>{p.name}</button>)}</nav>;
}

type Knock = 'looking' | 'on' | 'locked' | 'off' | 'new' | 'refused';
const WORDS: Record<Knock, string> = { looking: 'Looking…', on: 'On, unlocked', locked: 'On, locked', off: 'Off, or it does not answer this phone', new: 'Waits for its code', refused: 'It does not know this phone' };
async function knock(base: string): Promise<Knock> {
  try { const s = await pcAt(base).getState(); return s.step === 'in' ? 'on' : s.step === 'sign-in' ? 'locked' : 'new'; }
  catch (e) { return e instanceof ApiError && e.kind === 'refused' ? 'refused' : 'off'; }
}

export function PcList() {
  const { pcs, at, go, save } = useShell();
  const [state, setState] = useState<Record<string, Knock>>({});
  const [adding, setAdding] = useState(false);
  const [away, setAway] = useState<string | null>(null);
  const { busy, why, run } = useAction();
  useEffect(() => {
    let over = false;
    const look = () => { if (document.visibilityState === 'visible') for (const p of pcs) void knock(p.base).then((k) => { if (!over) setState((s) => ({ ...s, [p.base]: k })); }); };
    look(); const t = window.setInterval(look, 20_000);
    return () => { over = true; window.clearInterval(t); };
  }, [pcs]);
  const others = pcs.filter((p) => p.base !== '').map((p) => ({ host: hostOf(p.base), name: p.name }));
  return (
    <section>
      <h2>Your PCs</h2>
      <ul className="list">{pcs.map((p) => <li key={p.base}>
        <button className="item" aria-current={p.base === at ? 'true' : undefined} onClick={() => go(p.base)}><i className="lamp" data-state={state[p.base] ?? 'looking'} aria-hidden="true" /><span><b>{p.name}</b><span className="quiet">{p.base === at ? 'You are here' : WORDS[state[p.base] ?? 'looking']}</span></span></button>
        {p.base !== '' && <button className="small" aria-label={`Remove ${p.name} from the list`} onClick={() => setAway(away === p.base ? null : p.base)}>Remove</button>}
        {away === p.base && <div className="ask"><p>Take {p.name} off this list? The PC itself still knows this phone, until you run Remove phone there.</p><div className="keys"><button className="stop" disabled={busy} onClick={() => run(async () => { await save(others.filter((o) => baseOf(o.host) !== p.base)); setAway(null); if (at === p.base) go(''); })}>Take it off</button><button onClick={() => setAway(null)}>Keep it</button></div></div>}
      </li>)}</ul>
      {adding ? <AddPc others={others} onDone={() => setAdding(false)} /> : pcs.length <= MOST_PCS && <button className="small" onClick={() => setAdding(true)}>Add a PC or laptop</button>}
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}

/** Another PC: PC Remote is installed there and shows its code, and he types it here. */
function AddPc({ others, onDone }: { others: PcName[]; onDone: () => void }) {
  const { save, go } = useShell();
  const [net, setNet] = useState(network);
  const [found, setFound] = useState<{ host: string; name: string; state: Knock }[] | null>(null);
  const [host, setHost] = useState('');
  const [code, setCode] = useState('');
  const { busy, why, run } = useAction();
  const know = others.map((o) => o.host).join();
  useEffect(() => {
    let over = false;
    void (pcAt('').call('pcs') as Promise<{ network: string; found: { host: string; name: string; online: boolean }[] }>).then(async (r) => {
      if (over) return;
      setNet(r.network);
      const there = await Promise.all(r.found.filter((f) => f.online && !know.split(',').includes(f.host)).map(async (f) => ({ host: f.host, name: f.name, state: await knock(baseOf(f.host)) })));
      if (!over) { setFound(there); const one = there.filter((t) => t.state === 'new'); if (one.length === 1) setHost(one[0]!.host); }
    }).catch(() => { if (!over) setFound([]); });
    return () => { over = true; };
  }, [know]);
  const full = (() => { const h = host.trim().toLowerCase().replace(/^https:\/\//, '').replace(/\/.*$/, ''); return h && !h.includes('.') ? `${h}.${net}` : h; })();
  const add = (e: FormEvent) => { e.preventDefault(); void run(async () => {
    if (!full.endsWith(`.${net}`)) throw new ApiError('said', `That is no PC of your private network. Its name ends with .${net}.`);
    if (full === location.host || others.some((o) => o.host === full)) throw new ApiError('said', 'That PC is on your list already.');
    const pc = pcAt(baseOf(full));
    let name = full.split('.')[0]!;
    try { const s = await pc.getState(); name = s.name ?? name; if (s.step === 'setup') { await pc.addThisPhone(code); } else if (s.step !== 'sign-in' && s.step !== 'in') throw new ApiError('said', 'That PC belongs to another phone. Run New phone there.'); }
    catch (x) { throw x instanceof ApiError && x.kind === 'refused' ? new ApiError('said', 'That PC has no open code, or it knows another phone. Run New code there and try again.') : x instanceof ApiError && x.kind === 'away' ? new ApiError('said', 'That PC cannot be reached. Is it on, is Tailscale on there, and is PC Remote installed?') : x; }
    await save([...others, { host: full, name }]); onDone(); go(baseOf(full));
  }); };
  return <form className="work" onSubmit={add}>
    <p>Install PC Remote on that PC first. At the end it shows its name and a code.</p>
    {found === null ? <p className="quiet" role="status">Looking for your other PCs…</p> : found.length > 0 && <div className="keys">{found.map((f) => <button type="button" key={f.host} aria-pressed={full === f.host} onClick={() => setHost(f.host)}>{f.name}{f.state === 'new' ? ', ready' : ''}</button>)}</div>}
    <label htmlFor="pcname">Name of the PC</label><input id="pcname" className="plain-input" value={host} onChange={(e) => setHost(e.target.value)} autoComplete="off" autoCapitalize="off" autoCorrect="off" spellCheck={false} placeholder="laptop" />
    <label htmlFor="pccode">Its setup code</label><input id="pccode" className="plain-input" value={code} onChange={(e) => setCode(e.target.value.toUpperCase())} autoComplete="off" autoCapitalize="characters" autoCorrect="off" spellCheck={false} maxLength={20} placeholder="ABCD-EFGH-JKMN" />
    <div className="keys"><button className="main" disabled={busy || !host.trim() || code.replace(/[^A-Z0-9]/g, '').length !== 12}>{busy ? 'Waiting for you…' : 'Add it'}</button><button type="button" onClick={onDone}>Cancel</button></div>
    {why && <p className="bad" role="alert">{why}</p>}
  </form>;
}

// ------------------------------------------------------------------ to a new phone

const toText = (s: string) => btoa(s).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const fromText = (s: string) => atob(s.replace(/-/g, '+').replace(/_/g, '/'));

const network = () => location.host.slice(location.host.indexOf('.') + 1);
/** All of his PCs are in one private network, so the first part of the name is enough. That keeps the code easy to read for a camera. */
const short = (host: string) => host.endsWith(`.${network()}`) ? host.slice(0, -network().length - 1) : host;

/** A code to scan. White with a white frame, because that is what cameras read best. */
export function Scan({ text }: { text: string }) {
  const { data, size } = useMemo(() => encode(text, { ecc: 'M', border: 3 }), [text]);
  const path = useMemo(() => data.map((row, y) => row.map((on, x) => on ? `M${x} ${y}h1v1h-1z` : '').join('')).join(''), [data]);
  return <svg className="scan" viewBox={`0 0 ${size} ${size}`} role="img" aria-label="Code for the camera of the new phone" shapeRendering="crispEdges"><rect width={size} height={size} fill="#fff" /><path d={path} fill="#000" /></svg>;
}

interface Going { base: string; name: string; secret: string; phone: string | null; code: string | null; done: boolean; why: string | null }

/** The way to it, on the page of a PC. */
export function MoveButton() {
  const { startMove } = useShell();
  return <section><h2>New phone</h2><p className="quiet">Take your PCs over to a new phone in about a minute. This phone is locked out after that.</p><button className="small" onClick={startMove}>Move to a new phone</button></section>;
}

/** On the old phone: a code to scan, and one yes for each PC. It is a page of its own, because each PC stops answering this phone as soon as it has moved. */
export function MovePhone({ onBack }: { onBack: () => void }) {
  const { pcs } = useShell();
  const [going, setGoing] = useState<Going[] | null>(null);
  const [off, setOff] = useState<string[]>([]);
  const { busy, why, run } = useAction();
  const begin = () => run(async () => {
    const [open, missed]: [Going[], string[]] = [[], []];
    for (const p of pcs) {
      const pc = pcAt(p.base);
      try { let r; try { r = await pc.call('move/begin', {}); } catch (e) { if (!(e instanceof ApiError) || e.kind !== 'sign-in') throw e; await pc.signIn(); r = await pc.call('move/begin', {}); } open.push({ base: p.base, name: p.name, secret: (r as { secret: string }).secret, phone: null, code: null, done: false, why: null }); }
      catch (e) {
        if (e instanceof DOMException) throw e;
        // The new phone gets the app from the first PC. If that one only does not know this phone any more, it has been moved before, and that is fine.
        if (p.base === '' && !(e instanceof ApiError && e.kind === 'refused')) throw new ApiError('said', `${p.name} has to be on for this, because the app comes from there. ${sayWhy(e)}`);
        if (!(e instanceof ApiError && e.kind === 'refused')) missed.push(p.name);
      }
    }
    if (open.length === 0) throw new ApiError('away', 'None of your PCs could be reached.');
    setOff(missed); setGoing(open);
  });
  const change = (base: string, to: Partial<Going>) => setGoing((g) => g?.map((x) => x.base === base ? { ...x, ...to } : x) ?? null);
  // The first PC has an empty address, so the list is looked at as a list and not as a text.
  const waits = JSON.stringify(going?.filter((g) => !g.done && !g.why).map((g) => g.base) ?? []);
  useEffect(() => {
    const at = JSON.parse(waits) as string[];
    if (at.length === 0) return;
    let over = false;
    const t = window.setInterval(() => { for (const base of at) void (pcAt(base).call('move') as Promise<{ open: boolean; phone?: string; code?: string }>).then((r) => { if (!over) change(base, r.open ? { phone: r.phone ?? null, code: r.code ?? null } : { why: 'The ten minutes are over. Begin again.' }); }).catch(() => {}); }, 1500);
    return () => { over = true; window.clearInterval(t); };
  }, [waits]);
  const stop = () => { for (const g of going ?? []) if (!g.done) void pcAt(g.base).call('move/stop', {}).catch(() => {}); setGoing(null); };
  const yes = (g: Going) => run(async () => {
    const pc = pcAt(g.base), p = (await pc.call('move/plan', {})) as Pick<Ask, 'lines' | 'sign'> & { plan: string };
    await pc.signPlan('move/confirm', { id: p.plan, plan: p.plan, lines: p.lines, sign: p.sign, why: '', until: '' });
    change(g.base, { done: true, why: null });
  });
  const link = going && `https://${location.host}/#new=${toText(JSON.stringify(going.map((g) => [short(hostOf(g.base)), g.secret])))}`;
  const left = () => { stop(); onBack(); };
  if (!going) return <main className="plain"><h1>Move to a new phone</h1><ol><li>On the new phone, install Tailscale and sign in with the same account.</li><li>Show it the code that comes next.</li><li>Say yes on this phone.</li></ol>
    <button className="main" disabled={busy} onClick={begin}>{busy ? 'Waiting for you…' : 'Show the code'}</button><button className="small" onClick={onBack}>Back</button>{why && <p className="bad" role="alert">{why}</p>}</main>;
  const all = going.every((g) => g.done), scanned = going.some((g) => g.phone !== null || g.done);
  return <main className="plain move"><h1>{all ? 'Your new phone has taken over' : 'Move to a new phone'}</h1>
    {all && <p>This phone cannot get into {going.length > 1 ? 'these PCs' : going[0]!.name} any more. {off.length === 0 ? 'You can delete the app here.' : ''}</p>}
    {!all && !scanned && <><p>Point the camera of the new phone at this and open the link.</p><Scan text={link!} />
      <div className="keys">{typeof navigator.share === 'function' && <button onClick={() => run(async () => { await navigator.share({ url: link! }).catch(() => {}); })}>Send the link instead</button>}<button className="stop" onClick={left}>Stop</button></div><p className="quiet">It works once and for ten minutes. Show it to nobody else.</p></>}
    {!all && going.filter((g) => g.phone !== null || g.why || g.done).map((g) => <div key={g.base} className="ask"><p><b>{g.name}</b></p>{g.done ? <p>Moved.</p> : g.why ? <p className="bad">{g.why}</p> : <><p>“{g.phone}” wants to take over. Does it show this number?</p><p className="number">{g.code}</p><div className="keys"><button className="main" disabled={busy} onClick={() => yes(g)}>Yes, move it</button><button onClick={left}>No, stop</button></div></>}</div>)}
    {off.length > 0 && <p className="note" role="note">Not reached, so not moved: {off.join(', ')}. Do this again when it is on, before you give this phone away.</p>}
    {why && <p className="bad" role="alert">{why}</p>}
    {(all || going.some((g) => g.why)) && <button className="small" onClick={onBack}>Back</button>}
  </main>;
}

/** On the new phone, behind the link in the code. */
export function NewPhone({ text }: { text: string }) {
  const parts = useMemo(() => { try { const a: unknown = JSON.parse(fromText(text)); return Array.isArray(a) ? (a as unknown[]).filter((p): p is [string, string] => Array.isArray(p) && p.length === 2 && p.every((x) => typeof x === 'string')).map(([h, x]): [string, string] => [h.includes('.') ? h : `${h}.${network()}`, x]) : []; } catch { return []; } }, [text]);
  const [codes, setCodes] = useState<Record<string, string>>({});
  const [state, setState] = useState<Record<string, 'waiting' | 'moved' | 'over'>>({});
  const { busy, why, run } = useAction();
  const made = Object.keys(codes);
  // One tap for each key: phones let a page ask for the face only once for each tap.
  const next = parts.find(([h]) => !codes[h]);
  const claim = () => run(async () => { if (!next) return; const [host, secret] = next, r = await pcAt(baseOf(host)).newKey('move/claim', { secret }, 'move/finish') as { code: string }; setCodes((c) => ({ ...c, [host]: r.code })); });
  const open = made.filter((h) => state[h] !== 'moved').join();
  useEffect(() => {
    if (!open) return;
    const t = window.setInterval(() => { for (const h of open.split(',')) void (pcAt(baseOf(h)).call('move/wait') as Promise<{ state: 'waiting' | 'moved' | 'over' }>).then((r) => setState((s) => ({ ...s, [h]: r.state }))).catch((e: unknown) => { if (e instanceof ApiError && e.kind === 'refused') setState((s) => ({ ...s, [h]: 'over' })); }); }, 1500);
    return () => window.clearInterval(t);
  }, [open]);
  const enter = useCallback(() => { history.replaceState(null, '', '/'); location.reload(); }, []);
  const all = parts.length > 0 && parts.every(([h]) => state[h] === 'moved');
  // The code is used up. Opening the app again later must not bring it back.
  useEffect(() => { if (all) history.replaceState(null, '', '/'); }, [all]);
  return <main className="plain">
    <h1>{all ? 'This is your phone now' : 'Take over your PCs'}</h1>
    {parts.length === 0 ? <p className="bad">This link is not whole. Scan the code again.</p>
      : all ? <><p>{parts.length === 1 ? 'Your PC knows' : 'Your PCs know'} only this phone now.</p><HomeScreen /><button className="main" onClick={enter}>Open PC Remote</button></>
      : made.length === parts.length ? <><p>Now tap “Yes, move it” on your old phone. Both phones must show the same number.</p><ul className="numbers">{parts.map(([h]) => <li key={h}><span>{h.split('.')[0]}</span><b className="code">{codes[h]}</b><span className="quiet">{{ waiting: 'waits', moved: 'moved', over: 'too late' }[state[h] ?? 'waiting']}</span></li>)}</ul>{Object.values(state).includes('over') && <p className="bad" role="alert">The ten minutes are over, or you said no. Begin again on the old phone.</p>}</>
      : <><p>{parts.length === 1 ? `This phone gets a key of its own for ${parts[0]![0].split('.')[0]}.` : `This phone gets a key of its own for each of your ${parts.length} PCs.`} Use your face, finger or passcode.</p><button className="main" disabled={busy} onClick={claim}>{busy ? 'Waiting for you…' : parts.length > 1 ? `Make the key for ${next![0].split('.')[0]} (${made.length + 1} of ${parts.length})` : 'Make the key'}</button></>}
    {why && <p className="bad" role="alert">{why}</p>}
  </main>;
}

/** The app belongs on the Home Screen: without the lines of the browser, and on an iPhone also with alerts. The way there depends on the phone. */
export function HomeScreen() {
  if (phone.app) return null;
  return <div className="work"><p><b>Put it on your Home Screen</b></p>{phone.apple
    ? <ol><li>Tap the Share button of Safari.</li><li>Choose “Add to Home Screen”.</li><li>Open PC Remote from there.</li></ol>
    : phone.canInstall ? <button className="main" onClick={() => void phone.install()}>Add to Home Screen</button> : <ol><li>Open the menu of the browser.</li><li>Choose “Add to Home screen” or “Install app”.</li></ol>}</div>;
}

/** What this phone is and what the app does with it. */
export function ThisPhone() {
  const facts = phone.facts();
  return <section><details><summary>This phone <span className="quiet">{facts.name}</span></summary><ul className="facts">{facts.lines.map(([what, how]) => <li key={what}><span>{what}</span><span className="quiet">{how}</span></li>)}</ul></details><HomeScreen /></section>;
}
