import { MailAccounts, Reminders } from './Desk';
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { ApiError, sayWhy, type BrainPart, type BrainView, type ThinkView, type AlertState, type LogReply, type PcStatus, type Recipe, type Step } from './api';
import { PcHere, usePc } from './pc';
import { MoveButton, MovePhone, NewPhone, PcList, ThisPhone, Which } from './Pcs';
import { baseOf, hostOf, keepNames, keepPcs, kept, keptNames, pcAt, ShellHere, useShell, type PcName, type Shell } from './shell';
import { Wall } from './Wall';
import { checkLog, keep, lastMark } from './log';
import { Chat, remember } from './Chat';
import { Files } from './Files';
import { Icon } from './Icon';
import { phone } from './phone';
import { Screen } from './Live';

type View = { at: 'loading' } | { at: Step } | { at: 'away'; why: string } | { at: 'refused' } | { at: 'closed' };
type Tab = 'chat' | 'screen' | 'files' | 'pc';

export function App() {
  const [scanned, setScanned] = useState(() => /^#new=([\w-]+)$/.exec(location.hash)?.[1]);
  // The camera may open the link in an app that is open already. Then only this part of the address changes.
  useEffect(() => { const look = () => { const n = /^#new=([\w-]+)$/.exec(location.hash)?.[1]; if (n) setScanned(n); }; window.addEventListener('hashchange', look); return () => window.removeEventListener('hashchange', look); }, []);
  return scanned ? <NewPhone key={scanned} text={scanned} /> : <AllPcs />;
}

const LAST_PC = 'pcr.at';
/** The frame around the PCs: which ones there are, and whose page is shown. Each PC has its own pages, connection and memory, so nothing goes from one to another. */
function AllPcs() {
  const [list, setList] = useState(() => kept().list);
  const [names, setNames] = useState(keptNames);
  const [chosen, setChosen] = useState<string>(() => { const h = /^#at=([a-z0-9.-]+)$/.exec(location.hash)?.[1]; if (h) history.replaceState(null, '', '/'); try { return h ? baseOf(h) : localStorage.getItem(LAST_PC) ?? ''; } catch { return ''; } });
  const [tab, setTab] = useState<Tab>('chat');
  const [wall, setWall] = useState(false);
  const [moving, setMoving] = useState(false);
  const [enter, setEnter] = useState<string | null>(null);
  const pcs = useMemo(() => {
    const all = [{ base: '', name: names[''] ?? 'My PC' }, ...list.map((p) => ({ base: baseOf(p.host), name: names[baseOf(p.host)] ?? p.name }))];
    // Two PCs of the same name must never look the same.
    return all.map((p) => all.filter((o) => o.name === p.name).length > 1 ? { ...p, name: `${hostOf(p.base).split('.')[0]} (${p.name})` } : p);
  }, [list, names]);
  const at = pcs.some((p) => p.base === chosen) ? chosen : '';
  const go = useCallback((base: string) => { setChosen(base); setWall(false); setEnter(null); try { localStorage.setItem(LAST_PC, base); } catch { /* Then it starts with the first one next time. */ } }, []);
  const named = useCallback((base: string, name: string) => setNames((n) => { if (n[base] === name) return n; const all = { ...n, [base]: name }; keepNames(all); return all; }), []);
  /** The first PC keeps the list, so that it is there on a new phone too. */
  const tell = useCallback(async (l: PcName[]) => { try { await pcAt('').call('pcs', { list: l }); keepPcs(l, false); } catch { keepPcs(l, true); } }, []);
  const save = useCallback(async (l: PcName[]) => {
    for (const gone of list.filter((p) => !l.some((n) => n.host === p.host))) void pcAt(baseOf(gone.host)).alertsForget();
    keepPcs(l, true); setList(l); await tell(l);
  }, [list, tell]);
  const inside = useCallback(async (base: string) => {
    if (base !== '') return;
    const mine = kept();
    if (mine.fresh) { await tell(mine.list); return; }
    try { const l = ((await pcAt('').call('pcs')) as { list: PcName[] }).list; keepPcs(l, false); setList((old) => JSON.stringify(old) === JSON.stringify(l) ? old : l); } catch { /* The list from before stays. */ }
  }, [tell]);
  // An alert of one PC opens the page of that PC.
  useEffect(() => {
    const hear = (e: MessageEvent) => { const h = (e.data as { at?: unknown } | null)?.at; if (typeof h === 'string') { go(baseOf(h)); setTab('chat'); } };
    navigator.serviceWorker?.addEventListener('message', hear);
    return () => navigator.serviceWorker?.removeEventListener('message', hear);
  }, [go]);
  const shell = useMemo<Shell>(() => ({ pcs, at, go, save, named, inside, showAll: () => setWall(true), startMove: () => setMoving(true) }), [pcs, at, go, save, named, inside]);
  return (
    <ShellHere.Provider value={shell}>
      {moving ? <MovePhone onBack={() => setMoving(false)} /> : wall && pcs.length > 1
        ? <Wall onBack={() => setWall(false)} onEnter={(base) => { go(base); setTab('screen'); setEnter(base); }} />
        : <PcHere.Provider key={at} value={pcAt(at)}><OnePc tab={tab} setTab={setTab} enter={enter === at} onLeft={() => { if (enter !== null) { setEnter(null); setWall(true); } }} /></PcHere.Provider>}
    </ShellHere.Provider>
  );
}

interface OnePcProps { tab: Tab; setTab: (t: Tab) => void; enter: boolean; onLeft: () => void }
function OnePc(props: OnePcProps) {
  const pc = usePc();
  const { pcs, named, inside } = useShell();
  const [view, setView] = useState<View>({ at: 'loading' });
  const start = useCallback(async () => {
    setView({ at: 'loading' });
    try { const s = await pc.getState(); if (s.name) named(pc.base, s.name); setView({ at: s.step }); }
    catch (e) { setView(e instanceof ApiError && e.kind === 'refused' ? { at: 'refused' } : { at: 'away', why: sayWhy(e) }); }
  }, [pc, named]);
  useEffect(() => { void start(); }, [start]);
  useEffect(() => { if (view.at === 'in') void inside(pc.base); }, [view.at, pc, inside]);
  const fail = useCallback((e: unknown) => {
    if (e instanceof ApiError && e.kind === 'sign-in') setView({ at: 'sign-in' });
    else if (e instanceof ApiError && e.kind === 'refused') setView({ at: 'refused' });
    else return false;
    return true;
  }, []);
  const name = pcs.length > 1 ? pcs.find((p) => p.base === pc.base)?.name : undefined;
  const page = () => {
    switch (view.at) {
      case 'loading': return <Plain title="Knocking…" />;
      case 'setup': return <Setup onDone={() => { void start(); }} />;
      case 'new-phone': return <Plain title="Scan the code" text="Your old phone shows a code for this. Point the camera of this phone at it and open the link." action={<button className="main" onClick={start}>Try again</button>} />;
      case 'sign-in': return <SignIn name={name} onDone={() => setView({ at: 'in' })} />;
      case 'in': return <Inside {...props} fail={fail} onSignedOut={() => setView({ at: 'sign-in' })} onClosed={() => setView({ at: 'closed' })} />;
      case 'closed': return <Plain title="The door is closed" text="Nobody can get in now, this phone included. To open it again, run Open door in the pc-remote folder at the PC." />;
      case 'refused': return <Plain title="The PC refused this phone" text="The door is closed, the setup code ran out, or this phone is not the one that was added. All three are settled at the PC." action={<button className="main" onClick={start}>Try again</button>} />;
      case 'away': return <Plain title={name ? `Can’t reach ${name}` : 'Can’t reach the PC'} text={`${view.why} Check that Tailscale is on, on this phone, and that the PC is on.${pc.base ? ' It also stays silent when its door is closed or when it knows another phone.' : ''}`} action={<button className="main" onClick={start}>Try again</button>} />;
    }
  };
  return name ? <div className="many"><Which />{page()}</div> : page();
}

function Plain({ title, text, action }: { title: string; text?: string; action?: ReactNode }) {
  return <main className="plain"><h1>{title}</h1>{text && <p>{text}</p>}{action}</main>;
}

/** Runs one action at a time and shows why it failed. */
export function useAction() {
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  const [why, setWhy] = useState<string | null>(null);
  /** `fail` gets the first word on a fault: it knows when the phone must sign in again. */
  const run = async (work: () => Promise<void>, fail?: (e: unknown) => boolean) => {
    if (running.current) return;
    running.current = true; setBusy(true); setWhy(null);
    try { await work(); } catch (e) { if (!fail?.(e)) setWhy(sayWhy(e)); } finally { running.current = false; setBusy(false); }
  };
  return { busy, why, run };
}

function Setup({ onDone }: { onDone: () => void }) {
  const pc = usePc();
  const { busy, why, run } = useAction();
  const [code, setCode] = useState('');
  const submit = (e: FormEvent) => { e.preventDefault(); void run(async () => { await pc.addThisPhone(code); onDone(); }); };
  return (
    <main className="plain">
      <h1>Add this phone</h1>
      <p>Type the 12 letters and numbers shown on the PC. Then Face ID or your fingerprint becomes the key.</p>
      <form onSubmit={submit}>
        <label htmlFor="code">Setup code</label>
        <input id="code" value={code} onChange={(e) => setCode(e.target.value.toUpperCase())} autoComplete="off" autoCapitalize="characters" autoCorrect="off" spellCheck={false} maxLength={20} placeholder="ABCD-EFGH-JKMN" />
        <button className="main" disabled={busy || code.replace(/[^A-Z0-9]/g, '').length !== 12}>{busy ? 'Waiting for you…' : 'Add this phone'}</button>
      </form>
      {why && <p className="bad" role="alert">{why}</p>}
    </main>
  );
}

function SignIn({ name, onDone }: { name: string | undefined; onDone: () => void }) {
  const pc = usePc();
  const { busy, why, run } = useAction();
  return (
    <main className="plain">
      <h1>{name ?? 'PC Remote'}</h1>
      <p>Only this phone, with your face, finger or passcode.</p>
      <button className="main" disabled={busy} onClick={() => run(async () => { await pc.signIn(); onDone(); })}>{busy ? 'Waiting for you…' : 'Unlock'}</button>
      {why && <p className="bad" role="alert">{why}</p>}
    </main>
  );
}

interface InsideProps { fail: (e: unknown) => boolean; onSignedOut: () => void; onClosed: () => void }

const TABS = [['chat', 'Chat'], ['screen', 'Screen'], ['files', 'Files'], ['pc', 'PC']] as const;

function Inside({ tab, setTab, enter, onLeft, ...props }: InsideProps & OnePcProps) {
  // The screen of the PC gets the whole phone.
  const [full, setFull] = useState(false);
  return (
    <>
      {tab === 'chat' ? <Chat fail={props.fail} /> : tab === 'screen' ? <Screen fail={props.fail} enter={enter} onLeft={onLeft} onFull={setFull} /> : tab === 'files' ? <Files fail={props.fail} /> : <Home {...props} onChat={() => setTab('chat')} />}
      {!full && <nav className="tabs" aria-label="Pages">{TABS.map(([id, name]) => (
        <button key={id} aria-current={tab === id ? 'page' : undefined} onClick={() => setTab(id)}><Icon name={id} />{name}</button>))}
      </nav>}
    </>
  );
}

function Home({ fail, onSignedOut, onClosed, onChat }: InsideProps & { onChat: () => void }) {
  const pc = usePc();
  const { pcs } = useShell();
  const [status, setStatus] = useState<PcStatus | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [log, setLog] = useState<LogReply | null>(null);
  const [logProblem, setLogProblem] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [look, setLook] = useState(phone.look);
  const { busy, why, run } = useAction();

  useEffect(() => {
    let stopped = false;
    let looking = false;
    let timer: number | undefined;
    // One look at a time, five seconds apart, and none at all while the phone is locked or shows another app.
    const look = async () => {
      window.clearTimeout(timer);
      if (stopped || looking || document.visibilityState !== 'visible') return;
      looking = true;
      try {
        const s = await pc.getStatus();
        if (!stopped) { setStatus(s); setProblem(null); }
      } catch (e) {
        if (stopped || fail(e)) return;
        setProblem(sayWhy(e));
      } finally { looking = false; }
      if (!stopped) timer = window.setTimeout(look, 5000);
    };
    const wake = () => void look();
    document.addEventListener('visibilitychange', wake);
    void look();
    return () => { stopped = true; window.clearTimeout(timer); document.removeEventListener('visibilitychange', wake); };
  }, [pc, fail]);

  const loadLog = useCallback(async () => {
    try {
      const mark = lastMark(pc.base);
      const reply = await pc.getLog(mark.n);
      setLogProblem(await checkLog(pc.base, reply, mark));
      setLog(reply);
    } catch (e) { fail(e); }
  }, [pc, fail]);
  useEffect(() => { void loadLog(); }, [loadLog]);

  return (
    <main className="home">
      <header><h1>{pcs.length > 1 ? pcs.find((p) => p.base === pc.base)?.name : 'My PC'}</h1><p className={problem ? 'bad' : 'quiet'}>{problem ?? (status ? `Live, ${clock(status.at)}` : 'Reading…')}</p></header>
      {logProblem && (
        <div className="alarm" role="alert">
          <p><b>{logProblem}</b></p>
          <p>If this was not you, close the door below.</p>
          {log?.problem
            ? <p>If you know why, run <b>New log</b> at the PC.</p>
            : <button className="small" onClick={() => { if (log) { keep(pc.base, { n: log.count, hash: log.head }); setLogProblem(null); } }}>It was me, trust it from now</button>}
        </div>
      )}
      {status?.notices.map((n) => <div key={n} className="alarm" role="note"><p>{n}</p></div>)}
      <Buttons fail={fail} onChat={onChat} />
      <Reminders fail={fail} />
      {status && <Status s={status} old={problem !== null} />}
      <Brains fail={fail} />
      <AskSwitch fail={fail} />
      <AlertSwitch fail={fail} />
      <MailAccounts fail={fail} />
      <PcList />
      <MoveButton />
      <ThisPhone />
      <section>
        <details>
          <summary>Log{log && !logProblem ? <span className="quiet"> whole, {log.count} lines</span> : null}</summary>
          <button className="small" onClick={loadLog}>Refresh</button>
          <ol className="log">{log?.entries.slice().reverse().map((e) => <li key={e.n}><time>{when(e.at)}</time><b>{e.event}</b> {e.detail}</li>)}</ol>
        </details>
      </section>
      <footer>
        <button className="small" disabled={busy} onClick={() => run(async () => { await pc.signOut(); onSignedOut(); })}>Lock</button>
        <button className="small" onClick={() => { const to = look === 'dark' ? 'light' : 'dark'; phone.setLook(to); setLook(to); }}>{look === 'dark' ? 'Light look' : 'Dark look'}</button>
        {!asking && <button className="stop" onClick={() => setAsking(true)}>Close the door</button>}
        {asking && (
          <div className="ask" role="alertdialog" aria-label="Close the door">
            <p><b>Close the door?</b> Nobody can get in after this, you included, until someone opens it at the PC. Nothing running on the PC is stopped.</p>
            <button className="stop" disabled={busy} onClick={() => run(async () => { await pc.closeDoor(); onClosed(); })}>Yes, close it</button>
            <button className="small" onClick={() => setAsking(false)}>Keep it open</button>
          </div>
        )}
        {why && <p className="bad" role="alert">{why}</p>}
      </footer>
    </main>
  );
}

/** The heart of the PC at one look: how hot it is in the middle, and how much of the processor, the memory and the graphics card is in use around it. */
function Core({ temp, arcs }: { temp: number | null; arcs: { name: string; part: number | null }[] }) {
  const hot = temp !== null && temp >= 83, warm = temp !== null && temp >= 70;
  return (
    <div className={hot ? 'core hot' : warm ? 'core warm' : 'core'}>
      <svg viewBox="0 0 200 200" aria-hidden="true">{arcs.map((a, i) => {
        const r = 92 - i * 14, all = 2 * Math.PI * r, open = all * 0.78;
        return <g key={a.name} className={`arc a${i}`}><circle cx="100" cy="100" r={r} strokeDasharray={`${open} ${all}`} /><circle className="fill" cx="100" cy="100" r={r} strokeDasharray={`${open * Math.min(1, Math.max(0, a.part ?? 0))} ${all}`} /></g>;
      })}</svg>
      <p className={hot ? 'big bad' : 'big'}>{temp !== null ? `${Math.round(temp)}°C` : 'No reading'}</p>
    </div>
  );
}

function Status({ s, old }: { s: PcStatus; old: boolean }) {
  const memoryUsed = s.memoryTotalBytes && s.memoryFreeBytes !== null ? 1 - s.memoryFreeBytes / s.memoryTotalBytes : null;
  const temp = s.gpu?.tempC ?? null;
  const row = (kind: string, name: string, value: string, more?: string) => <li className={kind} key={name}><span>{name}</span><b>{value}</b>{more && <span className="quiet">{more}</span>}</li>;
  return (
    <div className={old ? 'status old' : 'status'}>
      <section className="heart">
        <h2>Heat and load</h2>
        <Core temp={temp} arcs={[{ name: 'Processor', part: s.cpuPercent === null ? null : s.cpuPercent / 100 }, { name: 'Memory', part: memoryUsed }, { name: 'Graphics card', part: s.gpu?.busyPercent == null ? null : s.gpu.busyPercent / 100 }]} />
        <ul className="legend">
          {row('a0', 'Processor', s.cpuPercent === null ? 'No reading' : `${Math.round(s.cpuPercent)}%`)}
          {row('a1', 'Memory', memoryUsed === null ? 'No reading' : `${Math.round(memoryUsed * 100)}%`, memoryUsed === null ? undefined : `${gib(s.memoryFreeBytes!)} free of ${gib(s.memoryTotalBytes!)}`)}
          {s.gpu ? row('a2', 'Graphics card', s.gpu.busyPercent === null ? 'No reading' : `${Math.round(s.gpu.busyPercent)}%`, s.gpu.usedMiB !== null && s.gpu.totalMiB !== null ? `${gib(s.gpu.usedMiB * 1048576)} of ${gib(s.gpu.totalMiB * 1048576)} used` : undefined) : <li className="quiet">{s.gpuProblem}</li>}
        </ul>
        {temp !== null && temp >= 83 && <p className="bad">Too hot. Nothing is stopped by itself.</p>}
      </section>
      <Night s={s} />
      <section>
        <h2>Disks</h2>
        {s.disks.map((d) => <Bar key={d.name} label={`Disk ${d.name.replace(/\\$/, '')}`} part={1 - d.freeBytes / d.totalBytes} text={`${gb(d.freeBytes)} free of ${gb(d.totalBytes)}`} />)}
        <p className="quiet">On for {long(s.upSeconds)}</p>
      </section>
    </div>
  );
}

function Night({ s }: { s: PcStatus }) {
  const v = s.night;
  const age = v?.beatAt ? (Date.parse(s.at) - Date.parse(v.beatAt)) / 1000 : null;
  // The same limit the Night records use: a heartbeat older than three minutes is a problem.
  const stopped = v?.note?.startsWith('stopped') ?? false;
  const silent = !stopped && age !== null && age > 180;
  // The worker is only there for a time. When its work is over, nothing is left of it here.
  if (!v && !s.nightProblem) return null;
  return (
    <section>
      <h2>Night worker</h2>
      {!v ? <p className="quiet">{s.nightProblem}</p> : v.problem ? <p className="quiet">{v.problem}</p> : <>
        <p className={silent ? 'big bad' : 'big'}>{silent ? 'Silent' : v.note ? v.note.charAt(0).toUpperCase() + v.note.slice(1) : 'Unknown'}</p>
        {stopped && age !== null && <p className="quiet">Since {long(age)}.</p>}
        {silent && <p className="bad">No sign of life for {long(age)}.{v.note ? ` Its last word: ${v.note}.` : ''}</p>}
        {v.done !== null && v.total !== null && v.total > 0 && <Bar label={v.model ?? 'Progress'} part={v.done / v.total} text={`${v.done} of ${v.total}`} />}
        {v.job && <p className="quiet wrap">{v.job}</p>}
      </>}
    </section>
  );
}

function Brains({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [view, setView] = useState<BrainView | null>(null);
  const [think, setThink] = useState<ThinkView | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, why, run } = useAction();
  useEffect(() => {
    let stopped = false;
    const look = async () => {
      if (document.visibilityState !== 'visible') return;
      // Not one after the other: asking a program that is not open takes the PC two seconds.
      pc.getThink().then((t) => { if (!stopped) setThink(t); }).catch((e: unknown) => { if (!stopped) fail(e); });
      try { const v = await pc.getBrain(); if (!stopped) { setView(v); setProblem(null); } } catch (e) { if (!stopped && !fail(e)) setProblem(sayWhy(e)); }
    };
    void look();
    const timer = window.setInterval(look, 10_000);
    return () => { stopped = true; window.clearInterval(timer); };
  }, [pc, fail]);
  const words = { Off: 'Asleep, wakes up when you ask', Starting: 'Waking up', Ready: 'Awake', Broken: 'Not working' };
  const row = (label: string, p: BrainPart | null) => p && (
    <div className="brain"><b>{label}</b><span className={p.state === 'Broken' ? 'bad' : 'quiet'}>{p.name}. {words[p.state]}.{p.problem ? ` ${p.problem}` : ''}</span></div>
  );
  return (
    <section>
      <h2>AI</h2>
      {problem ? <p className="quiet">{problem}</p> : !view ? <p className="quiet">Reading…</p> : <>
        {!view.small && !view.main && <p className="quiet">No AI model is set up on the PC yet.</p>}
        {row('Small brain', view.small)}{row('Main brain', view.main)}
        {view.main?.state === 'Off' && view.why && <p className="quiet">{view.why}</p>}
        {(view.main?.state === 'Ready' || view.main?.state === 'Starting' || (think?.own && think.awake)) && <button className="small" disabled={busy} onClick={() => run(async () => setView(await pc.leaveCard()))}>Free the graphics card</button>}
        {why && <p className="bad" role="alert">{why}</p>}
      </>}
      {think && <div className="brain"><b>For hard questions</b>
        <span className="quiet">{think.job ? `${think.job.model} is at work.` : !think.model ? think.why : !think.own ? `${think.model}. Loaded in Atomic Chat.` : think.awake ? `${think.model}. Awake.` : `${think.model}. Asleep, wakes up by itself for a hard question.`}</span>
        <label className="check"><input type="checkbox" checked={think.auto} disabled={busy} onChange={(e) => { const yes = e.target.checked; void run(async () => { await pc.setThinkAuto(yes); setThink({ ...think, auto: yes }); }, fail); }} /> Let it think about hard questions by itself</label>
      </div>}
    </section>
  );
}

/** Things that went well once, one tap away. They run without the AI, but ask in the same way. */
function Buttons({ fail, onChat }: { fail: (e: unknown) => boolean; onChat: () => void }) {
  const pc = usePc();
  const [all, setAll] = useState<Recipe[]>([]);
  const [tidy, setTidy] = useState(false);
  const { busy, why, run } = useAction();
  useEffect(() => { pc.listRecipes().then(setAll).catch(fail); }, [pc, fail]);
  if (all.length === 0) return null;
  return (
    <section>
      <h2>Buttons</h2>
      <div className="buttons">{all.map((r) => (
        <button key={r.id} className={tidy ? 'stop' : 'small'} title={r.says} disabled={busy} onClick={() => run(async () => {
          if (tidy) { await pc.deleteRecipe(r.id); setAll((l) => l.filter((x) => x.id !== r.id)); } else { remember(pc.base, await pc.pressRecipe(r.id)); onChat(); }
        }, fail)}>{tidy ? `Delete ${r.name}` : r.name}</button>
      ))}</div>
      <button className="plainly" onClick={() => setTidy(!tidy)}>{tidy ? 'Done' : 'Delete a button'}</button>
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}

function AlertSwitch({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [state, setState] = useState<AlertState | null>(null);
  const { busy, why, run } = useAction();
  useEffect(() => { pc.alertState().then(setState).catch((e: unknown) => { if (!fail(e)) setState('none'); }); }, [pc, fail]);
  if (!state) return null;
  const words: Record<AlertState, string> = {
    on: 'On. The phone is told when something waits for your yes or an answer is ready, and when a reminder is due. Only a reminder shows its own words.',
    off: 'Off. The phone can tell you when something waits for your yes, also when the app is closed.',
    blocked: 'Not allowed. Allow notifications for this app in the settings of your phone.',
    home: 'Add this app to your Home Screen first and open it from there. Apple allows alerts only for apps there.',
    none: 'This browser cannot show alerts.',
  };
  return (
    <section>
      <h2>Alerts</h2>
      <p className="quiet">{words[state]}</p>
      {state === 'off' && <button className="small" disabled={busy} onClick={() => run(async () => setState(await pc.alertsOn()), fail)}>Turn on alerts</button>}
      {state === 'on' && <button className="small" disabled={busy} onClick={() => run(async () => setState(await pc.alertsOff()), fail)}>Turn off alerts</button>}
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}

/** How often the AI asks. Deleting, clicking, closing and Windows itself always wait for his yes. */
function AskSwitch({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [on, setOn] = useState<boolean | null>(null);
  const { busy, why, run } = useAction();
  useEffect(() => { pc.getAskFirst().then(setOn).catch(fail); }, [pc, fail]);
  if (on === null) return null;
  return (
    <section>
      <h2>The AI and your yes</h2>
      <p className="quiet">{on ? 'It asks before every change.' : 'What you ask for in clear words and can be undone is done at once. Deleting, clicking, closing programs and changes to Windows always wait for your yes.'}</p>
      <button className="small" disabled={busy} onClick={() => run(async () => { await pc.setAskFirst(!on); setOn(!on); }, fail)}>{on ? 'Ask only where it must' : 'Ask me before every change'}</button>
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}

function Bar({ label, part, text }: { label: string; part: number; text: string }) {
  const percent = Math.round(Math.min(1, Math.max(0, part)) * 100);
  return <div className="bar"><span>{label}</span><span>{text}</span><span className="track" aria-hidden="true"><i style={{ width: `${percent}%` }} /></span></div>;
}

const gib = (b: number) => `${(b / 1073741824).toFixed(1)} GB`;
const gb = (b: number) => `${Math.round(b / 1e9)} GB`;
const clock = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const when = (iso: string) => new Date(iso).toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
function long(seconds: number) {
  const m = Math.floor(seconds / 60), h = Math.floor(m / 60), d = Math.floor(h / 24);
  return d > 0 ? `${d} d ${h % 24} h` : h > 0 ? `${h} h ${m % 60} min` : m > 0 ? `${m} min` : `${Math.floor(seconds)} s`;
}
