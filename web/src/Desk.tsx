import { useCallback, useEffect, useState } from 'react';
import { useAction } from './App';
import { type MailAccount, type Reminder } from './api';
import { usePc } from './pc';

/** What he wants to be reminded of. The AI sets these when he says so, and here he can see, add and delete them himself. */
export function Reminders({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [all, setAll] = useState<Reminder[] | null>(null);
  const [adding, setAdding] = useState(false);
  const [text, setText] = useState(''); const [at, setAt] = useState(''); const [every, setEvery] = useState('');
  const { busy, why, run } = useAction();
  const load = useCallback(async () => setAll(await pc.listReminders()), [pc]);
  useEffect(() => {
    const look = () => { if (document.visibilityState === 'visible') load().catch(fail); };
    look(); const timer = window.setInterval(look, 20_000); document.addEventListener('visibilitychange', look);
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', look); };
  }, [load, fail]);
  if (!all) return null;
  return (
    <section className="reminders">
      <h2>Reminders</h2>
      {all.length === 0 && !adding && <p className="quiet">None. Say in the chat: “Remind me tomorrow at 9 to call Azlan.”</p>}
      <ul>{all.map((r) => <li key={r.id} data-due={r.due}>
        <div><b className="wrap">{r.text}</b><span className="quiet">{r.due && !r.often ? 'It was due: ' : r.due ? 'It has come. Next: ' : ''}{r.say}{r.often ? `, ${r.often}` : ''}</span>{r.due && r.why && <span className="bad">No alert went out: {r.why}</span>}</div>
        {r.due && <button className="small" disabled={busy} onClick={() => run(async () => { await pc.tickReminder(r.id); await load(); }, fail)}>Done</button>}
        <button className="small" disabled={busy} aria-label={`Delete the reminder: ${r.text}`} onClick={() => run(async () => { await pc.deleteReminder(r.id); await load(); }, fail)}>Delete</button>
      </li>)}</ul>
      {!adding ? <button className="small" onClick={() => setAdding(true)}>Add a reminder</button>
        : <form className="entry" onSubmit={(e) => { e.preventDefault(); void run(async () => { await pc.addReminder(text, at, every); await load(); setAdding(false); setText(''); setAt(''); setEvery(''); }, fail); }}>
          <label>Of what<input value={text} maxLength={500} onChange={(e) => setText(e.target.value)} autoFocus /></label>
          <label>When<input type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} /></label>
          <label>Again<select value={every} onChange={(e) => setEvery(e.target.value)}><option value="">Only once</option><option value="day:1@0">Every day</option><option value="days:1,2,3,4,5">Monday to Friday</option><option value="week:1@0">Every week</option><option value="month:1@0">Every month</option><option value="year:1@0">Every year</option></select></label>
          <div className="keys"><button className="main" disabled={busy || !text.trim() || !at}>Save</button><button type="button" className="small" onClick={() => setAdding(false)}>Cancel</button></div>
        </form>}
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}

const ZOHO: [string, string][] = [['com', 'mail.zoho.com'], ['in', 'mail.zoho.in'], ['eu', 'mail.zoho.eu'], ['com.au', 'mail.zoho.com.au'], ['jp', 'mail.zoho.jp'], ['sa', 'mail.zoho.sa'], ['ca', 'mail.zohocloud.ca']];
type Kind = 'gmail' | 'zoho' | 'other';

/** The accounts from which mail goes out. The password goes to his own PC, is locked there, and is never shown again. */
export function MailAccounts({ fail }: { fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [all, setAll] = useState<MailAccount[] | null>(null);
  const [adding, setAdding] = useState(false); const [sure, setSure] = useState<string | null>(null);
  const [kind, setKind] = useState<Kind>('gmail'); const [address, setAddress] = useState(''); const [name, setName] = useState(''); const [password, setPassword] = useState(''); const [place, setPlace] = useState('com'); const [host, setHost] = useState('');
  const { busy, why, run } = useAction();
  const load = useCallback(async () => setAll(await pc.listMail()), [pc]);
  useEffect(() => { load().catch(fail); }, [load, fail]);
  if (!all) return null;
  const typed = (a: string) => { setAddress(a); if (/@g(oogle)?mail\.com$/i.test(a.trim())) setKind('gmail'); };
  return (
    <section className="accounts">
      <h2>Email</h2>
      {all.length === 0 && !adding && <p className="quiet">Not connected yet. Once it is, say in the chat: “Email Azlan that we come at 3.” You see the draft first, and nothing goes out until you tap Send.</p>}
      <ul>{all.map((a) => <li key={a.address}><div><b className="wrap">{a.address}</b><span className="quiet">{a.name ? `As ${a.name}, ` : ''}{a.host}</span></div>
        {sure === a.address ? <><button className="stop" disabled={busy} onClick={() => run(async () => { await pc.removeMail(a.address); setSure(null); await load(); }, fail)}>Yes, remove</button><button className="small" onClick={() => setSure(null)}>Keep</button></>
          : <button className="small" onClick={() => setSure(a.address)} aria-label={`Remove ${a.address}`}>Remove</button>}</li>)}</ul>
      {!adding ? <button className="small" onClick={() => setAdding(true)}>{all.length ? 'Connect another account' : 'Connect my email'}</button>
        : <form className="entry" autoComplete="off" onSubmit={(e) => { e.preventDefault(); void run(async () => { await pc.addMail({ kind, address, name, password, place, host }); setPassword(''); setAdding(false); setAddress(''); await load(); }, fail); }}>
          <label>Your email address<input type="email" inputMode="email" autoCapitalize="none" autoCorrect="off" spellCheck={false} value={address} onChange={(e) => typed(e.target.value)} /></label>
          <label>It is with<select value={kind} onChange={(e) => setKind(e.target.value as Kind)}><option value="gmail">Gmail or Google Workspace</option><option value="zoho">Zoho Mail</option><option value="other">Somebody else</option></select></label>
          {kind === 'zoho' && <label>You read it at<select value={place} onChange={(e) => setPlace(e.target.value)}>{ZOHO.map(([k, t]) => <option key={k} value={k}>{t}</option>)}</select></label>}
          {kind === 'other' && <label>Outgoing mail server<input value={host} placeholder="smtp.example.com" autoCapitalize="none" autoCorrect="off" spellCheck={false} onChange={(e) => setHost(e.target.value)} /></label>}
          <label>Your name, as others see it<input value={name} maxLength={80} onChange={(e) => setName(e.target.value)} /></label>
          <label>{kind === 'gmail' ? 'App password from Google, 16 letters' : kind === 'zoho' ? 'App password from Zoho' : 'Password'}<input type="password" autoComplete="off" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          {kind === 'gmail' && <p className="quiet">Not your normal password. Make one at <a href="https://myaccount.google.com/apppasswords" target="_blank" rel="noreferrer">myaccount.google.com/apppasswords</a>. 2-Step Verification has to be on.</p>}
          {kind === 'zoho' && <p className="quiet">Make one at <a href="https://accounts.zoho.com" target="_blank" rel="noreferrer">accounts.zoho.com</a>, under Security, App Passwords.</p>}
          <p className="quiet">It goes to your own PC only and is locked there. The AI never sees it.</p>
          <div className="keys"><button className="main" disabled={busy || !address.trim() || !password}>{busy ? 'Trying it…' : 'Connect'}</button><button type="button" className="small" onClick={() => { setPassword(''); setAdding(false); }}>Cancel</button></div>
        </form>}
      {why && <p className="bad" role="alert">{why}</p>}
    </section>
  );
}
