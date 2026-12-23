import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError, fileAsk, liveState, putFile, sayWhy, type FileItem, type Place } from './api';
import { useAction } from './App';
import { Icon } from './Icon';
import { useOpenPc } from './Open';
import { phone } from './phone';

const size = (n: number) => n < 1000 ? `${n} ${n === 1 ? 'byte' : 'bytes'}` : n < 1e6 ? `${Math.round(n / 1e3)} KB` : n < 1e9 ? `${(n / 1e6).toFixed(n < 1e7 ? 1 : 0)} MB` : `${(n / 1e9).toFixed(1)} GB`;
const day = (iso: string) => { const d = new Date(iso); return Number.isNaN(d.getTime()) ? '' : d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }); };
interface Folder { path: string; parent: string | null; items: FileItem[]; more: boolean; /** Looked for in all folders below. */ below?: string }
interface Fetched { url: string; name: string; size: number; left?: number | null; file?: File }
type Order = 'name' | 'new' | 'large';
interface Work { name: string; part: number | null; note: string; stop: () => void }

/** Every file of the PC, for the owner. What the AI may not open is not closed here. */
export function Files({ fail }: { fail: (e: unknown) => boolean }) {
  const [open, setOpen] = useState<boolean | null>(null);
  const [why, setWhy] = useState<string | null>(null);
  useEffect(() => { liveState().then((s) => { setOpen(s.open); setWhy(s.why); }).catch((e: unknown) => { if (!fail(e)) { setOpen(false); setWhy(sayWhy(e)); } }); }, [fail]);
  const { busy, why: failed, ask } = useOpenPc(fail);
  if (open) return <Browse fail={fail} onShut={() => setOpen(false)} />;
  return (
    <main className="before">
      <h1>Files</h1>
      <p>Every file on your PC: take it to your phone, or send one there.</p>
      {why && <p className="note" role="note">{why}</p>}
      <button className="main wide" disabled={busy || open === null} onClick={() => ask(() => setOpen(true))}>{busy ? 'Waiting for you…' : 'Open my files'}</button>
      {failed && <p className="bad" role="alert">{failed}</p>}
    </main>
  );
}

function Browse({ fail, onShut }: { fail: (e: unknown) => boolean; onShut: () => void }) {
  const [places, setPlaces] = useState<Place[] | null>(null);
  const [folder, setFolder] = useState<Folder | null>(null);
  const [chosen, setChosen] = useState<string[]>([]);
  const [picking, setPicking] = useState(false);
  const [find, setFind] = useState('');
  const [order, setOrder] = useState<Order>('name');
  const [work, setWork] = useState<Work | null>(null);
  const [said, setSaid] = useState<string | null>(null);
  const [ready, setReady] = useState<Fetched | null>(null);
  const [asking, setAsking] = useState<FileItem | null>(null);
  const [naming, setNaming] = useState<{ item: FileItem | null; text: string } | null>(null);
  const pick = useRef<HTMLInputElement>(null);
  const { busy, why, run } = useAction();
  const off = useCallback((e: unknown) => { if (fail(e)) return true; if (e instanceof Error && e.message.startsWith('Open the PC first')) { onShut(); return true; } return false; }, [fail, onShut]);

  const go = useCallback((path: string | null) => run(async () => {
    if (path === null) { setPlaces(((await fileAsk('places', {})) as { places: Place[] }).places); setFolder(null); }
    else { setFolder((await fileAsk('list', { path })) as Folder); window.scrollTo(0, 0); }
    setChosen([]); setPicking(false); setFind(''); setAsking(null); setNaming(null);
  }, off), [run, off]);
  const begun = useRef(false);
  useEffect(() => { if (!begun.current) { begun.current = true; void go(null); } }, [go]);

  const offer = async (d: Fetched) => {
    setWork(null);
    if (!phone.strands) { setReady(d); phone.fetchFile(d.url, d.name); return; }
    if (d.size > phone.largest || d.size === 0) { setReady(d); return; }
    const stop = new AbortController();
    try { const file = await phone.load(d.url, d.name, d.size, (part) => setWork({ name: d.name, part, note: size(d.size), stop: () => stop.abort() }), stop.signal); setReady({ ...d, ...(phone.canShare(file) ? { file } : {}) }); }
    catch (e) { if (!stop.signal.aborted) { setReady(d); throw e; } }
    finally { setWork(null); }
  };
  const take = (item: FileItem) => run(async () => { setReady(null); setSaid(null); await offer((await fileAsk('download', { path: item.path })) as Fetched); }, off);
  /** A folder or several things travel as one zip. */
  const pack = (paths: string[]) => run(async () => {
    setReady(null);
    let over = false;
    const { id } = (await fileAsk('pack', { paths })) as { id: string };
    try {
      for (let missed = 0; ;) {
        let p: { done?: number; files?: number } & Partial<Fetched>;
        // A short break of the line must not cost him the whole zip.
        try { p = (await fileAsk('packed', { id })) as typeof p; missed = 0; }
        catch (e) { if (over) return; if (!(e instanceof ApiError) || e.kind !== 'away' || ++missed > 20) throw e; await new Promise((r) => setTimeout(r, 3000)); continue; }
        if (over) return;
        if (p.url) { setPicking(false); setChosen([]); await offer(p as Fetched); return; }
        setWork({ name: 'Packing', part: null, note: `${p.files ?? 0} files, ${size(p.done ?? 0)}`, stop: () => { over = true; setWork(null); void fileAsk('forget', { id }).catch(() => {}); } });
        await new Promise((r) => setTimeout(r, 700));
      }
    } finally { setWork(null); }
  }, off);
  const send = (files: File[]) => run(async () => {
    if (!folder) return;
    const stop = new AbortController();
    try {
      for (const [i, f] of files.entries()) {
        const kept = await putFile(folder.path, f, (part) => setWork({ name: f.name, part, note: files.length > 1 ? `${i + 1} of ${files.length}` : size(f.size), stop: () => stop.abort() }), stop.signal);
        if (stop.signal.aborted) break;
        setSaid(`${kept} is on your PC.`);
      }
    } finally { setWork(null); }
    setFolder((await fileAsk('list', { path: folder.path })) as Folder);
  }, off);
  const change = (verb: 'rename' | 'recycle' | 'folder', body: Record<string, string>, words: string) => run(async () => {
    await fileAsk(verb, body); setSaid(words); setAsking(null); setNaming(null);
    if (folder) setFolder((await fileAsk('list', { path: folder.path })) as Folder);
  }, off);

  /** In a very large folder, or in all folders below, the PC looks itself. */
  const look = (below: boolean) => run(async () => {
    if (!folder) return;
    const [root, words] = [folder.path, find.trim()];
    const f = (await fileAsk(below ? 'search' : 'list', { path: root, find: words })) as Folder;
    setFolder(below ? { ...f, below: words } : f); setAsking(null); setPicking(false); setChosen([]); if (below) setFind('');
  }, off);
  const shown = (folder?.items ?? []).filter((i) => i.name.toLowerCase().includes(find.trim().toLowerCase()))
    .sort((a, b) => Number(b.folder) - Number(a.folder) || (order === 'new' ? (b.at ?? '').localeCompare(a.at ?? '') : order === 'large' ? (b.size ?? 0) - (a.size ?? 0) : a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' })));
  const [most, setMost] = useState(200);
  useEffect(() => setMost(200), [folder, find, order]);

  return (
    <main className="files">
      <header className="row">
        {folder && <button className="round" aria-label="Back" onClick={() => go(folder.parent)}><Icon name="show" /></button>}
        <h1>{folder?.below ? `“${folder.below}”` : folder ? folder.path.split(/[\\/]/).filter(Boolean).at(-1) ?? folder.path : 'Files'}</h1>
        {folder && <button className="round" aria-label="Send a file from this phone" disabled={busy} onClick={() => pick.current?.click()}><Icon name="upload" /></button>}
      </header>
      <input ref={pick} type="file" multiple hidden aria-label="Files of this phone" onChange={(e) => { const f = [...(e.target.files ?? [])]; e.target.value = ''; if (f.length) void send(f); }} />
      {folder && <p className="quiet wrap path">{folder.path}</p>}
      {why && <p className="bad" role="alert">{why}</p>}
      {said && !why && <p className="note" role="status">{said}</p>}
      {work && <div className="work" role="status"><p className="wrap"><b>{work.name}</b> {work.note}{work.part !== null && `, ${Math.round(work.part * 100)}%`}</p>{work.part !== null && <div className="track"><i style={{ width: `${work.part * 100}%` }} /></div>}<button className="small" onClick={work.stop}>Stop</button></div>}
      {ready && <div className="work ready"><p className="wrap"><b>{ready.name}</b> {size(ready.size)}</p>
        {ready.left ? <p className="bad">{ready.left} {ready.left === 1 ? 'thing' : 'things'} could not be packed. The list is inside, in “NOT IN THIS ZIP.txt”.</p> : null}
        {ready.file ? <p className="quiet">It is here. Save it now: choose “Save to Files”, or “Save Image” for a picture.</p> : phone.strands ? <p className="quiet">{ready.size > phone.largest ? 'This one is large, so Safari fetches it. It goes on by itself after a break.' : 'Safari fetches it.'}</p> : <p className="quiet">It is in the downloads of your phone. If nothing came, tap Download.</p>}
        <div className="keys">
          {ready.file && <button className="main" disabled={busy} onClick={() => run(async () => { if (await phone.share(ready.file!)) { setSaid(`${ready.name} was handed over.`); setReady(null); } }, off)}>Save to this phone</button>}
          {phone.strands ? <><a className="button" href={phone.safari(ready.url)}>Download in Safari</a><button onClick={() => run(async () => { await phone.copy(location.origin + ready.url); setSaid('Copied. Paste it into the address line of Safari.'); }, off)}>Copy the link</button></> : <a className="button" href={ready.url} download={ready.name}>Download</a>}
          <button onClick={() => setReady(null)}>Done</button>
        </div></div>}

      {!folder && places && <ul className="list">{places.map((p) => (
        <li key={p.path}><button className="item" onClick={() => go(p.path)}><Icon name={p.drive ? 'disk' : 'folder'} /><span><b>{p.name}</b>{p.drive && p.total ? <span className="quiet">{size(p.free ?? 0)} free of {size(p.total)}</span> : null}</span></button></li>))}</ul>}

      {folder && <>
        <div className="keys tools">
          <input type="search" aria-label="Find in this folder" placeholder="Find in this folder" value={find} onChange={(e) => setFind(e.target.value)} />
          <button aria-label={`Order: ${order === 'name' ? 'A to Z' : order === 'new' ? 'Newest' : 'Largest'} first`} onClick={() => setOrder(order === 'name' ? 'new' : order === 'new' ? 'large' : 'name')}>{order === 'name' ? 'A to Z' : order === 'new' ? 'Newest' : 'Largest'}</button>
          <button aria-pressed={picking} onClick={() => { setPicking(!picking); setChosen([]); }}>Select</button>
          <button onClick={() => setNaming({ item: null, text: '' })}>New folder</button>
        </div>
        {naming && <form className="work" onSubmit={(e) => { e.preventDefault(); if (naming.item) void change('rename', { path: naming.item.path, name: naming.text }, 'Renamed.'); else void change('folder', { path: folder.path, name: naming.text }, 'The folder is made.'); }}>
          <label htmlFor="newname">{naming.item ? 'New name' : 'Name of the folder'}</label><input id="newname" className="plain-input" value={naming.text} onChange={(e) => setNaming({ ...naming, text: e.target.value })} autoComplete="off" />
          <div className="keys"><button className="main" disabled={busy || !naming.text.trim()}>{naming.item ? 'Rename' : 'Make it'}</button><button type="button" onClick={() => setNaming(null)}>Cancel</button></div></form>}
        <ul className="list">{shown.slice(0, most).map((i) => (
          <li key={i.path} className={asking?.path === i.path ? 'open' : ''}>
            {picking && <input type="checkbox" aria-label={`Select ${i.name}`} checked={chosen.includes(i.path)} onChange={(e) => setChosen(e.target.checked ? [...chosen, i.path] : chosen.filter((c) => c !== i.path))} />}
            <button className="item" disabled={busy && !i.folder} onClick={() => picking ? setChosen(chosen.includes(i.path) ? chosen.filter((c) => c !== i.path) : [...chosen, i.path]) : i.folder ? go(i.path) : setAsking(asking?.path === i.path ? null : i)}>
              <Icon name={i.folder ? 'folder' : 'file'} /><span className={i.hidden ? 'faint' : ''}><b className="wrap">{i.name}</b>{folder.below && <span className="quiet wrap">{i.path.slice(folder.path.length).replace(/^[\\/]/, '').split(/[\\/]/).slice(0, -1).join(' › ')}</span>}<span className="quiet">{i.folder ? day(i.at ?? '') : [i.size === undefined ? null : size(i.size), day(i.at ?? ''), i.cloud ? 'only in the cloud' : null].filter(Boolean).join(', ')}</span></span></button>
            {!picking && i.folder && <button className="round" aria-label={`More for ${i.name}`} onClick={() => setAsking(asking?.path === i.path ? null : i)}><Icon name="more" /></button>}
            {asking?.path === i.path && <div className="keys choice">
              {i.folder ? <button className="main" disabled={busy} onClick={() => pack([i.path])}>Download as zip</button> : <button className="main" disabled={busy} onClick={() => take(i)}>Download</button>}
              <button disabled={busy} onClick={() => setNaming({ item: i, text: i.name })}>Rename</button>
   <button className="stop" disabled={busy} onClick={() => change('recycle', { path: i.path }, `${i.name} is in the recycle bin of the PC.`)}>Put in the recycle bin</button></div>}
          </li>))}</ul>
        {shown.length === 0 && !busy && <p className="quiet">{folder.below ? `Nothing below here has “${folder.below}” in its name.` : find ? 'Nothing here has that in its name.' : 'This folder is empty.'}</p>}
        {find.trim().length > 1 && !folder.below && <button className="small" disabled={busy} onClick={() => look(true)}>Look in all folders below too</button>}
        {shown.length > most && <button className="small" onClick={() => setMost(most + 400)}>Show more ({shown.length - most})</button>}
        {folder.more && !folder.below && <p className="quiet">There are too many things in this folder to show all. Type a part of the name above, then tap <button className="link" disabled={busy || !find.trim()} onClick={() => look(false)}>Find on the PC</button>.</p>}
        {folder.more && folder.below && <p className="quiet">There may be more. Go into a folder nearer to it, or type more of the name.</p>}
        {picking && <div className="float"><button className="main" disabled={busy || chosen.length === 0} onClick={() => pack(chosen)}>Download {chosen.length || ''} as zip</button></div>}
      </>}
    </main>
  );
}
