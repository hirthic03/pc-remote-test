import { useId, useState } from 'react';
import { useAction } from './App';
import { type Ask } from './api';
import { usePc } from './pc';

/** The mail before it goes out. He reads it, changes what he likes, and only his tap on Send sends it, exactly as it stands here. */
export function MailCard({ a, fail }: { a: Ask; fail: (e: unknown) => boolean }) {
  const pc = usePc(), d = a.draft!;
  const { busy, why, run } = useAction();
  const [from, setFrom] = useState(d.from), [to, setTo] = useState(d.to), [cc, setCc] = useState(d.cc), [subject, setSubject] = useState(d.subject), [text, setText] = useState(d.text);
  const [files, setFiles] = useState(d.files.map((_, i) => i)); const [copy, setCopy] = useState(d.cc !== ''); const [wish, setWish] = useState<string | null>(null);
  const body = useId();
  const mine = { from, to, cc, subject, text, files };
  const answer = (yes: boolean, say?: string) => run(() => pc.answerMail(a.id, yes, mine, say).then(() => undefined), fail);
  return (
    <div className="ask card letter" role="alertdialog" aria-label="Email draft">
      <p><b>Your email, not sent yet</b></p>
      {d.accounts.length > 1 ? <label>From<select value={from} onChange={(e) => setFrom(e.target.value)}>{d.accounts.map((x) => <option key={x}>{x}</option>)}</select></label> : <p className="quiet">From {from}</p>}
      <label>To<input type="text" inputMode="email" autoCapitalize="none" autoCorrect="off" spellCheck={false} value={to} onChange={(e) => setTo(e.target.value)} /></label>
      {copy ? <label>Copy to<input type="text" inputMode="email" autoCapitalize="none" autoCorrect="off" spellCheck={false} value={cc} onChange={(e) => setCc(e.target.value)} /></label> : <button type="button" className="plainly" onClick={() => setCopy(true)}>Add a copy to somebody</button>}
      <label>Subject<input value={subject} maxLength={250} onChange={(e) => setSubject(e.target.value)} /></label>
      <div className="field"><label htmlFor={body}>Text</label><textarea id={body} value={text} rows={Math.min(18, Math.max(6, text.split('\n').length + Math.floor(text.length / 60)))} onChange={(e) => setText(e.target.value)} /></div>
      {d.files.length > 0 && <ul className="with">{d.files.map((f, i) => <li key={i} data-out={!files.includes(i)}><span className="wrap">{f.name}, {f.size}</span><button type="button" className="small" onClick={() => setFiles((l) => l.includes(i) ? l.filter((x) => x !== i) : [...l, i])}>{files.includes(i) ? 'Leave out' : 'Put back'}</button></li>)}</ul>}
      {a.doubt && a.doubt.length > 0 && <ul className="doubt" role="note">{a.doubt.map((x) => <li key={x} className="wrap">{x}</li>)}</ul>}
      {why && <p className="bad" role="alert">{why}</p>}
      {wish === null ? <>
        <button className="main" disabled={busy} onClick={() => answer(true)}>{busy ? 'Sending…' : 'Send'}</button>
        <div className="keys"><button className="small" disabled={busy} onClick={() => setWish('')}>Let the AI change it</button><button className="small" disabled={busy} onClick={() => answer(false)}>Do not send</button></div>
      </> : <form className="entry" onSubmit={(e) => { e.preventDefault(); if (wish.trim()) void answer(false, wish.trim()); }}>
        <label>What should be different?<input value={wish} maxLength={1000} placeholder="Shorter and more buddyly" autoFocus onChange={(e) => setWish(e.target.value)} /></label>
        <div className="keys"><button className="main" disabled={busy || !wish.trim()}>Change it</button><button type="button" className="small" onClick={() => setWish(null)}>Back</button></div>
      </form>}
    </div>
  );
}
