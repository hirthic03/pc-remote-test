import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { meaningOf, sayWhy, type Ask, type ChatHead, type ChatLine, type Fetched, type Proof, type Task, type ThinkJob, type ThinkView, type TurnEvent } from './api';
import { usePc } from './pc';
import { Words } from './Words';
import { useAction } from './App';
import { Icon } from './Icon';
import { MailCard } from './MailCard';
import { aloud, canSpeak, hush, setAloud, speak } from './speak';
import { Loading, Ready, useTake } from './Take';
import { Mic } from './Talk';

interface Live { text: string; state: string | null; brain: string | null; steps: { n: number; text: string; undo: boolean; picture: string | null; give?: string | null }[]; ask: (Ask & { title: string }) | null; tasks?: Task[]; watch?: string[] }
const NOTHING: Live = { text: '', state: null, brain: null, steps: [], ask: null };
const LAST = 'pcr.chat';
export const remember = (base: string, id: string | null) => { try { if (id) localStorage.setItem(LAST + base, id); else localStorage.removeItem(LAST + base); } catch { /* It then opens the newest chat. */ } };
const remembered = (base: string) => { try { return localStorage.getItem(LAST + base); } catch { return null; } };

export function Chat({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [chat, setChat] = useState<string | null>(null);
  const [lines, setLines] = useState<ChatLine[]>([]);
  const [live, setLive] = useState<Live | null>(null);
  const [list, setList] = useState<ChatHead[] | null>(null);
  const [text, setText] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, why, run } = useAction();
  const reading = useRef<AbortController | null>(null);
  const current = useRef<string | null>(null);
  const end = useRef<HTMLDivElement>(null);
  const box = useRef<HTMLTextAreaElement>(null);
  const [think, setThink] = useState<ThinkView | null>(null);
  const [missed, setMissed] = useState(false);
  // Spoken words are sent by themselves after three seconds. He can stop that, or change them first.
  const [soon, setSoon] = useState<number | null>(null);
  const [heardWhy, setHeardWhy] = useState<string | null>(null);
  const [loud, setLoud] = useState(aloud);
  const toRead = useRef(false);

  const show = useCallback((e: unknown) => { if (!fail(e)) setProblem(sayWhy(e)); }, [fail]);

  /** Follows the answer to its end. A broken line is taken up again from the start of the question, so nothing is missing and nothing is double. */
  const listen = useCallback(async (id: string, after: number) => {
    reading.current?.abort();
    const me = new AbortController();
    reading.current = me;
    try {
      for (let wait = 500; !me.signal.aborted; wait = Math.min(wait * 2, 5000)) {
        setLive(NOTHING);
        const take = (e: TurnEvent) => {
          if (me.signal.aborted || e.chat !== id) return;
          setProblem(null);
          if (e.kind === 'text') setLive((l) => ({ ...(l ?? NOTHING), text: (l?.text ?? '') + e.text, state: null }));
          else if (e.kind === 'clear') setLive((l) => ({ ...(l ?? NOTHING), text: '' }));
          else if (e.kind === 'step') setLive((l) => ({ ...(l ?? NOTHING), steps: [...(l?.steps ?? []), { text: e.text, ...(e.data as { n: number; undo: boolean; picture: string | null; give: string | null }) }], state: null }));
          else if (e.kind === 'ask') setLive((l) => ({ ...(l ?? NOTHING), ask: { title: e.text, ...(e.data as Ask) } }));
          else if (e.kind === 'tasks') setLive((l) => ({ ...(l ?? NOTHING), tasks: e.data as Task[] }));
          else if (e.kind === 'watch') setLive((l) => ({ ...(l ?? NOTHING), watch: [...(l?.watch ?? []), e.text] }));
          else if (e.kind === 'answered') setLive((l) => ({ ...(l ?? NOTHING), ask: null }));
          else if (e.kind === 'state') setLive((l) => ({ ...(l ?? NOTHING), state: e.text }));
          else if (e.kind === 'brain') setLive((l) => ({ ...(l ?? NOTHING), brain: e.text, state: null }));
          // Why it failed is the last line of the answer itself, which is read below.
        };
        const ended = await pc.follow(after, take, me.signal);
        if (me.signal.aborted) return;
        const now = await pc.openChat(id).catch((e: unknown) => { if (fail(e)) me.abort(); return null; });
        if (me.signal.aborted) return;
        if (now && (ended || now.follow === null)) { setLines(now.lines); setLive(null); return; }
        setProblem('The connection broke. Trying again.');
        await new Promise((r) => setTimeout(r, wait));
      }
    } catch (e) { show(e); }
  }, [fail, show]);

  const open = useCallback(async (id: string) => {
    reading.current?.abort();
    const c = await pc.openChat(id);
    current.current = id; remember(pc.base, id);
    setChat(id); setLines(c.lines); setLive(null); setList(null); setProblem(null);
    if (c.follow !== null) void listen(id, c.follow);
  }, [listen]);

  const fresh = useCallback(() => { reading.current?.abort(); current.current = null; remember(pc.base, null); setChat(null); setLines([]); setLive(null); setList(null); setProblem(null); box.current?.focus(); }, []);

  useEffect(() => {
    void (async () => {
      try {
        const all = await pc.listChats();
        const id = all.find((c) => c.id === remembered(pc.base))?.id ?? (remembered(pc.base) ? all[0]?.id : undefined);
        if (id) await open(id);
      } catch (e) { show(e); }
    })();
    return () => reading.current?.abort();
  }, [open, show]);

  // Back from another app or the lock screen: catch up with what happened meanwhile. The AI wakes up while you still think about your question.
  useEffect(() => {
    const rouse = () => { pc.wakeBrain().catch(() => { /* The first question will pc.say what is wrong. */ }); };
    rouse();
    const wake = () => {
      // A page that nobody sees stops listening, so that the PC knows when an alert is needed.
      if (document.visibilityState !== 'visible') { reading.current?.abort(); return; }
      rouse(); if (current.current) open(current.current).catch(show); };
    document.addEventListener('visibilitychange', wake);
    return () => document.removeEventListener('visibilitychange', wake);
  }, [open, show]);

  // The big model thinks behind the chat, for minutes. The page looks after it only while somebody looks at the page.
  const look = useCallback(async () => {
    if (document.visibilityState !== 'visible') return;
    // Without the network it asks again, or an answer that came meanwhile would never be shown.
    try { setThink(await pc.getThink()); setMissed(false); } catch (e) { fail(e); setMissed(true); }
  }, [fail]);
  const thinking = think?.job ?? null;
  const idle = live === null;
  const newest = lines.at(-1);
  const hard = newest?.proof?.hard === true;
  useEffect(() => {
    if (!idle) return;
    void look();
    // A hard question goes to the big model by itself, a moment after the quick answer.
    if (!hard) return;
    const timers = [1500, 5000, 12_000, 30_000].map((ms) => window.setTimeout(look, ms));
    return () => timers.forEach((t) => window.clearTimeout(t));
  }, [idle, chat, newest?.n, hard, look]);
  const working = thinking !== null;
  useEffect(() => {
    if (!working && !missed) return;
    const timer = window.setInterval(look, 4000);
    return () => window.clearInterval(timer);
  }, [working, missed, look]);
  // It wrote something into this chat that does not stand here yet.
  const wrote = think?.wrote?.chat === chat ? think?.wrote?.n ?? null : null;
  useEffect(() => { if (idle && chat && wrote !== null && newest && newest.n > 0 && newest.n < wrote) open(chat).catch(show); }, [idle, chat, wrote, newest, open, show]);

  useEffect(() => { end.current?.scrollIntoView({ block: 'end' }); }, [lines, live, working]);
  useEffect(() => {
    const b = box.current;
    if (b) { b.style.height = 'auto'; b.style.height = `${Math.min(b.scrollHeight, 160)}px`; }
  }, [text]);

  // While an answer is being written, its steps come from the live line and not from the list, so none is shown twice.
  const asked = lines.findLastIndex((l) => l.who === 'you');
  const shown = live ? lines.slice(0, asked + 1) : lines;

  // The newest answer that was not thought about yet. "I renamed the file" needs no thought.
  const checked = lines.findLast((l) => l.who === 'ai' && l.proof);
  const last = checked && !checked.proof!.thought && !checked.proof!.deeds && lines.indexOf(checked) > asked ? checked : undefined;

  const send = () => run(async () => {
    const words = text.trim();
    if (!words || live) return;
    setProblem(null); setSoon(null); setHeardWhy(null); hush(); toRead.current = loud;
    const id = chat ?? (await pc.newChat()).id;
    const after = await pc.say(id, words);
    current.current = id; remember(pc.base, id); setChat(id); setText('');
    setLines((l) => [...l, { n: -1, who: 'you', text: words, at: new Date().toISOString(), brain: null, undo: false, save: false, picture: null }]);
    void listen(id, after);
  }, fail);
  const sending = useRef(send); sending.current = send;
  useEffect(() => {
    if (soon === null) return;
    const t = window.setTimeout(() => { if (soon > 1) setSoon(soon - 1); else { setSoon(null); void sending.current(); } }, 1000);
    return () => window.clearTimeout(t);
  }, [soon]);
  const onWords = useCallback((said: string, go: boolean) => { setText((t) => t.trim() ? `${t.trim()} ${said}` : said); setSoon(go ? 3 : null); }, []);
  // The answer is read out once, when it is whole, and only while he is here.
  const fresh_ = idle && newest?.who === 'ai' && newest.n > 0 ? newest : null;
  useEffect(() => { if (fresh_ && toRead.current && document.visibilityState === 'visible') { toRead.current = false; speak(fresh_.text); } }, [fresh_]);
  useEffect(() => hush, []);
  const key = (e: KeyboardEvent) => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing && matchMedia('(hover: hover)').matches) { e.preventDefault(); void send(); } };

  if (list) return <Chats list={list} current={chat} onOpen={(id) => open(id).catch(show)} onNew={fresh} onBack={() => setList(null)} onGone={(id) => { setList((l) => l?.filter((c) => c.id !== id) ?? null); if (id === chat) { setChat(null); setLines([]); setLive(null); current.current = null; remember(pc.base, null); } }} fail={fail} />;

  return (
    <main className="chat">
      <header><h1>Chat</h1>
        <button className="small" onClick={() => pc.listChats().then(setList).catch(show)}>Chats</button>
        <button className="small" onClick={fresh}>New</button>
        {canSpeak() && <button className={loud ? 'small on' : 'small'} aria-pressed={loud} aria-label="Read answers aloud" title="Read answers aloud" onClick={() => { setAloud(!loud); setLoud(!loud); toRead.current = !loud && live !== null; }}><Icon name="aloud" /></button>}
      </header>
      <div className="thread" role="log" aria-label="Conversation" tabIndex={0}>
        {lines.length === 0 && !live && <p className="quiet hello">Ask anything, also about your files and the PC. The AI on your own PC answers, and nothing leaves your private network.</p>}
        {shown.map((l) => <Line key={`${l.n} ${l.at}`} l={l} chat={chat} onUndo={chat && l.undo && !live ? () => pc.undo(chat, l.n).then(() => open(chat)) : undefined} onSave={chat && l.save && !live ? (name) => pc.saveRecipe(chat, l.n, name).then(() => undefined) : undefined} fail={fail} />)}
        {live && <article className="ai" aria-busy="true">
          {live.tasks && <Tasks all={live.tasks} />}
          {live.steps.map((t) => <Step key={t.n} text={t.text} picture={t.picture} give={t.give && chat ? { name: t.give, take: () => pc.takeGiven(chat, t.n) } : null} fail={fail} />)}
          {live.watch && <Watched what={live.watch} />}
          {live.ask && <AskCard key={live.ask.id} a={live.ask} fail={fail} />}
          {live.text ? <Words text={live.text} /> : null}
          {!live.ask && <p className="quiet" role="status">{live.state ?? (live.text ? 'Writing…' : 'Thinking…')}</p>}
        </article>}
        {thinking ? <Thinking job={thinking} here={thinking.chat === chat} onStop={() => pc.stopThink().then(look)} fail={fail} />
          : chat && idle && last && !last.brain?.startsWith('PC Remote itself') && <Harder p={last.proof!} think={think} said={think?.last?.chat === chat && think.last.n === last.n ? think.last.why : null} onAsk={() => pc.thinkHarder(chat, last.n).then(look)} fail={fail} />}
        {(problem ?? why) && <p className="bad" role="alert">{problem ?? why}</p>}
        <div ref={end} />
      </div>
      <form className="say" onSubmit={(e) => { e.preventDefault(); void send(); }}>
        {soon !== null && <div className="soon" role="status"><span>Sending in {soon}</span><button type="button" className="small" onClick={() => setSoon(null)}>Wait, let me change it</button></div>}
        {heardWhy && <p className="bad" role="alert">{heardWhy}</p>}
        <textarea ref={box} rows={1} value={text} onChange={(e) => { setText(e.target.value); setSoon(null); }} onFocus={() => setSoon(null)} onKeyDown={key} aria-label="Message" placeholder="Message" enterKeyHint="send" />
        {!live && <Mic disabled={busy || soon !== null} onWords={onWords} onSaid={setHeardWhy} fail={fail} />}
        {live ? <button type="button" className="stop" onClick={() => { pc.stopTurn().catch(show); }}>Stop</button> : <button className="main go" aria-label="Send" title="Send" disabled={busy || !text.trim()}><Icon name="send" /></button>}
      </form>
    </main>
  );
}

/** Something the AI did or looked at on the PC. */
interface StepProps { text: string; picture: string | null; give?: { name: string; take: () => Promise<Fetched> } | null; onUndo?: (() => Promise<void>) | undefined; onSave?: ((name: string) => Promise<void>) | undefined; fail?: (e: unknown) => boolean }
function Step({ text, picture, give, onUndo, onSave, fail }: StepProps) {
  const { busy, why, run } = useAction();
  const [naming, setNaming] = useState<'no' | 'yes' | 'saved'>('no');
  const [name, setName] = useState('');
  const [gone, setGone] = useState(false);
  const [big, setBig] = useState(false);
  return <div className="step"><p>{text}</p>{onUndo && <button className="small" disabled={busy} onClick={() => run(onUndo, fail)}>{busy ? 'Undoing…' : 'Undo'}</button>}
    {onSave && naming === 'no' && <button className="small" onClick={() => setNaming('yes')}>Make a button</button>}
    {onSave && naming === 'yes' && <form className="name" onSubmit={(e) => { e.preventDefault(); void run(async () => { await onSave(name); setNaming('saved'); }, fail); }}>
      <input aria-label="Name of the button" placeholder="Name of the button" value={name} maxLength={40} autoFocus onChange={(e) => setName(e.target.value)} />
      <button className="small" disabled={busy || !name.trim()}>Save</button><button type="button" className="small" onClick={() => setNaming('no')}>Cancel</button></form>}
    {naming === 'saved' && <p className="quiet" role="status">Saved. You find it on the page PC.</p>}
    {picture && !gone && <button className={big ? 'shot big' : 'shot'} aria-label={big ? 'Make the picture small again' : 'Make the picture large'} onClick={() => setBig(!big)}><Shot id={picture} onGone={() => setGone(true)} /></button>}
    {picture && gone && <p className="quiet">The picture is gone. Pictures are kept for half an hour.</p>}
    {give && <Given name={give.name} take={give.take} fail={fail} />}
    {why && <p className="bad" role="alert">{why}</p>}</div>;
}

function Shot({ id, onGone }: { id: string; onGone: () => void }) {
  const pc = usePc();
  const [src, setSrc] = useState<string | null>(null);
  const gone = useRef(onGone); gone.current = onGone;
  useEffect(() => { let url: string | null = null, over = false; pc.picture(id).then((u) => { url = u; if (over) URL.revokeObjectURL(u); else setSrc(u); }).catch(() => { if (!over) gone.current(); }); return () => { over = true; if (url) URL.revokeObjectURL(url); }; }, [pc, id]);
  return src ? <img src={src} alt="Picture of the PC's screen" /> : null;
}

/** A file that he asked for: one tap, and it is on this phone. */
function Given({ name, take, fail }: { name: string; take: () => Promise<Fetched>; fail?: ((e: unknown) => boolean) | undefined }) {
  const { busy, why, run } = useAction();
  const { work, ready, setReady, offer } = useTake();
  const [said, setSaid] = useState<string | null>(null);
  const off = (e: unknown) => fail?.(e) ?? false;
  return <div className="given">
    {!ready && !work && <button className="main" disabled={busy} onClick={() => run(async () => { setSaid(null); await offer(await take()); }, off)}>Get {name}</button>}
    {work && <Loading w={work} />}
    {ready && <Ready d={ready} busy={busy} run={run} off={off} onSaid={setSaid} onDone={() => setReady(null)} />}
    {said && <p className="quiet" role="status">{said}</p>}
    {why && <p className="bad" role="alert">{why}</p>}
  </div>;
}

/** The things he asked for, and how far the PC is with them. */
function Tasks({ all }: { all: Task[] }) {
  const done = all.filter((t) => t.state !== 'waiting' && t.state !== 'doing').length;
  return <section className="tasks" aria-label="Your list">
    <h2>{done} of {all.length} worked through</h2>
    <div className="track"><i style={{ width: `${100 * done / all.length}%` }} /></div>
    <ol>{all.map((t) => <li key={t.n} data-state={t.state}><i aria-hidden="true" /><span className="wrap">{t.text}</span><span className="quiet">{{ waiting: 'waits', doing: 'now', done: 'done', partly: 'partly', 'not done': 'not done', 'not found': 'not found' }[t.state]}</span></li>)}</ol>
  </section>;
}

/** What the AI wanted and did not get. He sees it in any case, so nothing happens behind his back. */
function Watched({ what }: { what: string[] }) {
  return <details className="proof watched"><summary>The watcher stopped {what.length === 1 ? 'one step' : `${what.length} steps`}</summary><ul>{what.map((w, i) => <li key={i} className="wrap">{w}</li>)}</ul></details>;
}

/** What is about to happen, word for word, and the two buttons. */
function AskCard({ a, fail }: { a: Ask & { title: string }; fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const { busy, why, run } = useAction();
  const [meaning, setMeaning] = useState<{ honest: boolean; code: string } | null>(null);
  useEffect(() => { if (a.sign) void meaningOf(a).then(setMeaning); }, [a]);
  const answer = (yes: boolean, all = false) => run(async () => { await (yes && a.sign ? pc.signAsk(a) : pc.answerAsk(a.id, yes, undefined, all)); }, fail);
  const lie = a.sign !== null && meaning !== null && !meaning.honest;
  if (a.draft) return <MailCard a={a} fail={fail} />;
  return (
    <div className="ask card" role="alertdialog" aria-label={a.title}>
      <p><b>{a.sign ? 'With administrator rights: may I do this?' : 'May I do this?'}</b></p>
      <ul className="plan" tabIndex={0}>{a.lines.map((l, i) => <li key={i}>{l}</li>)}</ul>
      <Doubt what={a.doubt} said="Look at this first" where="in what was read or in your message" />
      <p className="quiet">{a.why}</p>
      {a.sign && meaning?.honest && <p>Code <b className="code">{meaning.code}</b>. If alerts are on, the one on your phone must show the same. If it shows another one, tap No. It is valid for two minutes.</p>}
      {lie && <p className="bad" role="alert">The words above are not what the PC wants to have signed. Do not go on. Close the door and look at the PC.</p>}
      {!lie && <button className="main" disabled={busy || (a.sign !== null && !meaning)} onClick={() => answer(true)}>{a.sign ? 'Yes, sign it' : 'Yes, do it'}</button>}
      {a.all && <button className="small" disabled={busy} onClick={() => answer(true, true)}>Yes to all of these in this message</button>}
      <button className="small" disabled={busy} onClick={() => answer(false)}>No</button>
      {why && <p className="bad" role="alert">{why}</p>}
    </div>
  );
}

function Line({ l, chat, onUndo, onSave, fail }: { l: ChatLine; chat: string | null; onUndo?: (() => Promise<void>) | undefined; onSave?: ((name: string) => Promise<void>) | undefined; fail: (e: unknown) => boolean }) {
  const pc = usePc();
  if (l.who === 'you') return <article className="you"><p>{l.text}</p></article>;
  if (l.who === 'did') return <Step text={l.text} picture={l.picture} give={l.give && chat ? { name: l.give, take: () => pc.takeGiven(chat, l.n) } : null} onUndo={onUndo} onSave={onSave} fail={fail} />;
  return <article className={l.proof?.thought ? 'ai thought' : 'ai'}>{l.proof?.about && <p className="quiet">About “{l.proof.about}”</p>}
    <Words text={l.text} doubt={l.proof?.missing} />{l.proof?.watch && <Watched what={l.proof.watch} />}{l.proof && <Checked p={l.proof} />}
    {l.brain && <p className="quiet by">{l.brain}{l.proof?.thought && `, thought about it for ${l.proof.minutes ?? 1} min`}{l.proof?.own && ', own knowledge, not looked up in your files'}</p>}</article>;
}

/** The big model at work. It takes minutes, and everything else goes on meanwhile. */
function Thinking({ job, here, onStop, fail }: { job: ThinkJob; here: boolean; onStop: () => Promise<void>; fail: (e: unknown) => boolean }) {
  const { busy, why, run } = useAction();
  const time = job.seconds < 60 ? 'less than a minute' : `${Math.floor(job.seconds / 60)} min`;
  const doing = { waiting: 'waits', waking: 'is being woken up', reading: 'reads the lines from your files', thinking: `thinks, ${job.thought} words so far`, writing: 'writes its answer', checking: 'is done, and the PC checks its answer' }[job.phase];
  return <aside className="thinking" aria-label="DeepSeek is at work">
    <p role="status"><b>{job.model}</b> {doing}. {job.why ? job.why : `It began ${time === 'less than a minute' ? 'a moment' : time} ago.`}</p>
    {!here && <p className="quiet">About “{job.question}”</p>}
    {here && job.text && <Words text={job.text} />}
    <p className="quiet">This can take 5 to 40 minutes, {job.phase === 'waking' ? 'and 1 to 3 more to wake it up' : 'because it is a very big model'}. You can go on, ask other things or lock the phone.</p>
    <button className="small" disabled={busy} onClick={() => run(onStop, fail)}>Stop DeepSeek</button>
    {why && <p className="bad" role="alert">{why}</p>}
  </aside>;
}

/** One tap brings the big model. If it cannot come, the reason is told and not hidden. */
function Harder({ p, think, said, onAsk, fail }: { p: Proof; think: ThinkView | null; said: string | null; onAsk: () => Promise<void>; fail: (e: unknown) => boolean }) {
  const { busy, why, run } = useAction();
  return <div className="harder">
    {p.hard && !said && !why && <p className="quiet">This is a question to think about.{think?.why ? ` ${think.why}` : ' DeepSeek can give a second answer.'}</p>}
    {said && <p className="doubt" role="note"><b>DeepSeek did not start:</b> {said}</p>}
    <button className="small" disabled={busy} onClick={() => run(onAsk, fail)}>{busy ? 'Asking…' : 'Think harder'}</button>
    {why && <p className="bad" role="alert">{why}</p>}
  </div>;
}

/** Numbers and dates that stand nowhere, for the owner to look at. */
function Doubt({ what = [], said, where }: { what?: string[] | undefined; said: string; where: string }) {
  return what.length === 0 ? null : <p className="doubt" role="note"><b>{said}:</b> {what.join(', ')}. The PC did not find {what.length === 1 ? 'it' : 'them'} {where}.</p>;
}

/** The names of the files, always to be seen: a right number out of the wrong paper is the one thing the PC cannot notice. */
const from = (p: Proof) => { const all = [...new Set(p.lines.map((l) => l.from))]; return all.length > 3 ? `${all.slice(0, 3).join(', ')} and ${all.length - 3} more` : all.join(', '); };

/** The AI is not believed. What the PC itself found when it compared the answer with the files, and the lines, copied by the PC. */
function Checked({ p }: { p: Proof }) {
  return <>
    {p.failed && <p className="doubt" role="note"><b>Not checked:</b> the PC could not compare this answer with what was read.</p>}
    {p.deeds && <p className="deeds" role="note">{p.deeds}</p>}
    {p.weaker && <p className="doubt" role="note"><b>For the numbers trust the first answer:</b> it stands fully in your files, and this one does not.</p>}
    {p.told && <p className="doubt" role="note"><b>Check this yourself:</b> {p.told}.</p>}
    <Doubt what={p.missing} said="Check this yourself" where="in what was read" />
    <Doubt what={p.wrote} said="Check the file it wrote" where="in what was read or in your message" />
    {(p.part ?? p.saw) && <p className="quiet by" role="note">{p.part ?? p.saw}</p>}
    {p.lines.length > 0 && <details className="proof"><summary>{p.found > 0 ? 'From' : 'Closest'}: {from(p)}</summary>
      {p.lines.map((q, i) => <figure key={i}><blockquote>{q.text}</blockquote><figcaption>{q.from}</figcaption></figure>)}</details>}
  </>;
}

function Chats({ list, current, onOpen, onNew, onBack, onGone, fail }: { list: ChatHead[]; current: string | null; onOpen: (id: string) => void; onNew: () => void; onBack: () => void; onGone: (id: string) => void; fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [sure, setSure] = useState<string | null>(null);
  const { busy, why, run } = useAction();
  return (
    <main className="home">
      <header className="row"><h1>Chats</h1><button className="small" onClick={onBack}>Back</button><button className="small" onClick={onNew}>New</button></header>
      {list.length === 0 && <p className="quiet">No chats yet.</p>}
      <ul className="chats">
        {list.map((c) => (
          <li key={c.id}>
            {sure === c.id ? <div className="ask" role="alertdialog" aria-label="Delete this chat">
              <p><b>Delete “{c.title}”?</b> It is erased on the PC and cannot be brought back.</p>
              <button className="stop" disabled={busy} onClick={() => run(async () => { await pc.deleteChat(c.id); setSure(null); onGone(c.id); }, fail)}>Yes, delete it</button>
              <button className="small" onClick={() => setSure(null)}>Keep it</button>
              {why && <p className="bad" role="alert">{why}</p>}
            </div> : <>
              <button className="open" aria-current={c.id === current ? 'true' : undefined} onClick={() => onOpen(c.id)}>{c.title}<span className="quiet">{new Date(c.updated).toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}</span></button>
              <button className="small" aria-label={`Delete ${c.title}`} onClick={() => setSure(c.id)}>Delete</button>
            </>}
          </li>
        ))}
      </ul>
    </main>
  );
}
