export type Step = 'setup' | 'sign-in' | 'in' | 'new-phone';

export interface NightStatus {
  readAt: string; beatAt: string | null; note: string | null; job: string | null; model: string | null;
  done: number | null; total: number | null; gpuTempC: number | null; gpuTempMaxC: number | null; problem: string | null;
}
export interface PcStatus {
  at: string; upSeconds: number; cpuPercent: number | null; memoryTotalBytes: number | null; memoryFreeBytes: number | null;
  disks: { name: string; freeBytes: number; totalBytes: number }[];
  gpu: { name: string; tempC: number | null; busyPercent: number | null; usedMiB: number | null; totalMiB: number | null; watts: number | null } | null;
  gpuProblem: string | null; night: NightStatus | null; nightProblem: string | null; notices: string[];
}
export interface LogEntry { n: number; at: string; event: string; detail: string; prev: string; hash: string }
export interface LogReply { entries: LogEntry[]; count: number; head: string; knownHash: string | null; problem: string | null }

/** kind 'away' means the PC could not be reached at all; 'refused' means it answered with nothing. */
export class ApiError extends Error {
  constructor(readonly kind: 'away' | 'refused' | 'sign-in' | 'said', message: string) { super(message); }
}
export interface ChatHead { id: string; title: string; updated: string }
/** What the PC found when it checked an answer. own: nothing was read for it. missing: numbers and dates that stand nowhere. wrote: the same for a file it wrote. failed: the check itself did not work. told: what the PC worked out, when the answer says something else. deeds: what was really done, counted by the PC. */
/** One thing out of a message with several. The state is counted by the PC, never told by the AI. */
export interface Task { n: number; text: string; state: 'waiting' | 'doing' | 'done' | 'partly' | 'not done' | 'not found'; why: string }
export interface Proof { tasks?: Task[]; watch?: string[]; found: number; own: boolean; failed?: boolean; told?: string; deeds?: string; missing: string[]; wrote?: string[]; part?: string; hard?: boolean; lines: { from: string; text: string }[];
  /** Only for the big model: how long it thought, which question it answers if others came after it, what it could not read, and that the first answer is better backed by the files. */
  thought?: boolean; minutes?: number; about?: string; saw?: string; weaker?: boolean }
export interface ThinkJob { chat: string; n: number; question: string; model: string; phase: 'waiting' | 'waking' | 'reading' | 'thinking' | 'writing' | 'checking'; why: string | null; seconds: number; thought: number; text: string }
/** The big model that thinks behind the chat. why: why it cannot be asked now. last: why it did not come although he asked for it by name. */
export interface ThinkView { model: string | null; awake: boolean; own: boolean; why: string | null; auto: boolean; job: ThinkJob | null; wrote: { chat: string; n: number } | null; last: { chat: string; n: number; why: string } | null }
export interface ChatLine { n: number; who: 'you' | 'ai' | 'did'; text: string; at: string; brain: string | null; undo: boolean; save: boolean; picture: string | null; give?: string | null; proof?: Proof | null }
export interface Recipe { id: string; name: string; says: string }
export interface Sign { challenge: string; rpId: string; credential: string; seconds: number }
export interface Ask { id: string; lines: string[]; why: string; doubt?: string[]; until: string; plan: string | null; sign: Sign | null; all?: boolean; draft?: MailDraft | null }
export interface MailDraft { from: string; accounts: string[]; to: string; cc: string; subject: string; text: string; files: { name: string; size: string }[] }
export interface MailAccount { address: string; name: string; host: string }
export interface Reminder { id: string; text: string; say: string; often: string | null; due: boolean; why: string | null }
export interface TurnEvent { n: number; chat: string; kind: 'text' | 'clear' | 'state' | 'brain' | 'step' | 'ask' | 'answered' | 'tasks' | 'watch' | 'done' | 'failed'; text: string; data: unknown }
export interface BrainPart { name: string; state: 'Off' | 'Starting' | 'Ready' | 'Broken'; problem: string | null }
export interface BrainView { small: BrainPart | null; main: BrainPart | null; why: string | null }
/** A file that the AI handed over in the chat. */
export interface Fetched { url: string; name: string; size: number; left?: number | null; file?: File }

/** 'home' means an iPhone that has the app open in Safari: Apple allows alerts only for apps on the Home Screen. */
export type AlertState = 'on' | 'off' | 'blocked' | 'home' | 'none';

const toBytes = (text: string): Uint8Array<ArrayBuffer> => {
  const plain = atob(text.replace(/-/g, '+').replace(/_/g, '/'));
  const bytes = new Uint8Array(plain.length);
  for (let i = 0; i < plain.length; i++) bytes[i] = plain.charCodeAt(i);
  return bytes;
};
const toText = (data: ArrayBuffer): string =>
  btoa(Array.from(new Uint8Array(data), (b) => String.fromCharCode(b)).join('')).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

interface JsonDescriptor { id: string; type: 'public-key'; transports?: AuthenticatorTransport[] }

/** Face ID, fingerprint or passcode over one challenge. */
async function prove(challenge: string, rpId: string, credentials: string[], timeout: number): Promise<unknown> {
  const proof = await navigator.credentials.get({
    publicKey: { challenge: toBytes(challenge), rpId, timeout, userVerification: 'required', allowCredentials: credentials.map((id) => ({ type: 'public-key' as const, id: toBytes(id) })) },
  });
  if (!(proof instanceof PublicKeyCredential) || !(proof.response instanceof AuthenticatorAssertionResponse)) throw new Error('No passkey was used.');
  return {
    id: proof.id, rawId: toText(proof.rawId), type: proof.type, clientExtensionResults: {},
    response: {
      authenticatorData: toText(proof.response.authenticatorData), clientDataJSON: toText(proof.response.clientDataJSON),
      signature: toText(proof.response.signature), userHandle: proof.response.userHandle ? toText(proof.response.userHandle) : null,
    },
  };
}

/**
 * What an administrator command stands for, worked out here from the words on the screen.
 * If it is not what the PC wants to have signed, the words are not the command, and nothing may be signed.
 */
export async function meaningOf(a: Ask): Promise<{ honest: boolean; code: string }> {
  const text = `PC Remote administrator command, version 1\n${a.plan}\n${a.lines.join('\n')}`;
  const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text));
  return { honest: a.sign !== null && toText(hash) === a.sign.challenge, code: String(new DataView(hash).getUint32(0) % 10000).padStart(4, '0') };
}

export interface Place { name: string; path: string; drive?: boolean; free?: number; total?: number }
export interface FileItem { name: string; path: string; folder: boolean; at?: string; size?: number; hidden?: boolean; cloud?: boolean }
const toHex = (b: ArrayBuffer) => Array.from(new Uint8Array(b), (x) => x.toString(16).padStart(2, '0')).join('');

/** Turns anything that can go wrong into one plain sentence. */
export function sayWhy(e: unknown): string {
  if (e instanceof ApiError) return e.message;
  if (e instanceof DOMException && e.name === 'NotAllowedError') return 'Face ID or fingerprint was cancelled or took too long. Try again.';
  return 'Something went wrong on this phone. Try again.';
}


/**
 * Everything one PC can be asked for. Each PC has a connection of its own, and it is given to its pages as a whole.
 * So what is tapped on the page of one PC can never reach another one, however quickly he changes between them.
 * @param base '' for the PC this app comes from, else 'https://laptop.tail1234.ts.net'.
 */
export function connect(base: string) {
  async function call(path: string, body?: unknown, limit = 15_000): Promise<unknown> {
    let reply: Response;
    try {
      reply = await fetch(`${base}/api/${path}`, {
        method: body === undefined ? 'GET' : 'POST',
        ...(body === undefined ? {} : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
        credentials: base ? 'include' : 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(limit),
      });
    } catch {
      throw new ApiError('away', 'The PC cannot be reached.');
    }
    if (reply.status === 204) return null;
    if (reply.status === 401) throw new ApiError('sign-in', 'Sign in again.');
    const data: unknown = await reply.json().catch(() => null);
    if (reply.ok) return data;
    const message = typeof data === 'object' && data !== null && 'message' in data && typeof data.message === 'string' ? data.message : null;
    if (message) throw new ApiError('said', message);
    // 502 and 504 come from Tailscale on the PC when the gateway itself is not running.
    throw reply.status === 404 ? new ApiError('refused', 'The PC refused this phone.') : new ApiError('away', 'The PC is on, but this app is not running there.');
  }

  const getState = async () => (await call('state')) as { step: Step; version: string; name?: string };
  const getStatus = async () => (await call('status')) as PcStatus;
  const getLog = async (known: number) => (await call(`log?known=${known}`)) as LogReply;
  const listChats = async () => (await call('chats')) as ChatHead[];
  const newChat = async () => (await call('chats', {})) as ChatHead;
  const openChat = async (id: string) => (await call(`chats/${id}`)) as { id: string; lines: ChatLine[]; follow: number | null };
  const deleteChat = (id: string) => call(`chats/${id}/delete`, {});
  const say = async (id: string, text: string) => ((await call(`chats/${id}/say`, { text })) as { follow: number }).follow;
  const answerAsk = (id: string, yes: boolean, proof?: unknown, all = false) => call(`approvals/${id}`, { yes, ...(proof ? { proof } : {}), ...(all ? { all } : {}) });
  /** With what he changed on the card. Sending may take a while, but his tap itself is answered at once. */
  const answerMail = (id: string, yes: boolean, draft: unknown, say?: string) => call(`approvals/${id}`, { yes, draft, ...(say ? { say } : {}) });
  const listReminders = async () => (await call('reminders')) as Reminder[];
  const addReminder = (text: string, at: string, every: string) => call('reminders', { text, at, ...(every ? { every } : {}) });
  const tickReminder = (id: string) => call(`reminders/${id}/done`, {});
  const deleteReminder = (id: string) => call(`reminders/${id}/delete`, {});
  const listMail = async () => (await call('mail')) as MailAccount[];
  // The PC signs in at the mail server first, and may try two of them.
  const addMail = (m: { kind: string; address: string; name: string; password: string; place: string; host: string }) => call('mail', { ...m, address: m.address.trim() }, 130_000);
  const removeMail = (address: string) => call('mail/remove', { address });
  const earsWake = () => call('ears/wake', {}, 70_000);
  /** One piece of speech, and what the PC heard in it. */
  const hear = async (pcm: Int16Array, language: string): Promise<{ text: string; language: string | null; sure: number }> => {
    let reply: Response;
    try { reply = await fetch(`${base}/api/ears/${language}`, { method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: pcm.buffer as ArrayBuffer, credentials: base ? 'include' : 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(200_000) }); }
    catch { throw new ApiError('away', 'The PC cannot be reached.'); }
    if (reply.status === 401) throw new ApiError('sign-in', 'Sign in again.');
    const data = await reply.json().catch(() => null) as { text?: string; language?: string | null; sure?: number; message?: string } | null;
    if (reply.ok && typeof data?.text === 'string') return { text: data.text, language: data.language ?? null, sure: data.sure ?? 0 };
    if (data?.message) throw new ApiError('said', data.message);
    throw new ApiError('away', 'The PC cannot be reached.');
  };
  /** The address of a download, whole: it may lie on another PC than the app. */
  const whole = <T,>(d: T): T => { const o = d as { url?: string } | null; if (o?.url?.startsWith('/')) o.url = base + o.url; return d; };
  const takeGiven = async (chat: string, n: number) => whole((await call(`chats/${chat}/give/${n}`, {})) as Fetched);
  const undo = async (chat: string, n: number) => ((await call(`chats/${chat}/undo/${n}`, {})) as { text: string }).text;
  const getAskFirst = async () => ((await call('ask-first')) as { on: boolean }).on;
  const setAskFirst = (on: boolean) => call('ask-first', { on });
  const listRecipes = async () => (await call('recipes')) as Recipe[];
  const saveRecipe = (chat: string, n: number, name: string) => call('recipes', { chat, n, name });
  const deleteRecipe = (id: string) => call(`recipes/${id}/delete`, {});
  const pressRecipe = async (id: string) => ((await call(`recipes/${id}/press`, {})) as { chat: string }).chat;
  const getThink = async () => (await call('think')) as ThinkView;
  const thinkHarder = (chat: string, n: number) => call(`chats/${chat}/think/${n}`, {});
  const stopThink = () => call('think/stop', {});
  const setThinkAuto = (yes: boolean) => call('think/auto', { yes });
  const stopTurn = () => call('turn/stop', {});
  const wakeBrain = () => call('brain/wake', {});
  const getBrain = async () => (await call('brain')) as BrainView;
  const leaveCard = async () => (await call('brain/leave-card', {})) as BrainView;

  /** Reads the live answer. Returns true when it came to its end, false when the line broke before that. */
  async function follow(after: number, take: (e: TurnEvent) => void, signal: AbortSignal): Promise<boolean> {
    let reply: Response;
    try { reply = await fetch(`${base}/api/turn/follow?after=${after}`, { credentials: base ? 'include' : 'same-origin', cache: 'no-store', signal }); } catch { return false; }
    if (reply.status === 401) throw new ApiError('sign-in', 'Sign in again.');
    if (reply.status === 404) throw new ApiError('refused', 'The PC refused this phone.');
    if (!reply.ok || !reply.body) return false;
    const reader = reply.body.pipeThrough(new TextDecoderStream()).getReader();
    let rest = '';
    let ended = false;
    try {
      for (;;) {
        const { value, done } = await reader.read();
        if (done) return ended;
        rest += value;
        for (let cut = rest.indexOf('\n\n'); cut >= 0; cut = rest.indexOf('\n\n')) {
          const block = rest.slice(0, cut);
          rest = rest.slice(cut + 2);
          if (!block.startsWith('data: ')) continue;
          const e = JSON.parse(block.slice(6)) as TurnEvent;
          if (e.kind === 'done' || e.kind === 'failed') ended = true;
          take(e);
        }
      }
    } catch { return false; }
  }
  const signOut = () => call('sign-out', {});
  const closeDoor = () => call('close', {});
  /** Each PC has its own key for alerts, so each gets a helper of its own on this phone. That way an alert also says which PC it is from. */
  async function helper(): Promise<ServiceWorkerRegistration> {
    if (!base) return navigator.serviceWorker.ready;
    const r = await navigator.serviceWorker.register('/sw.js', { scope: `/at/${base.slice('https://'.length)}/` });
    const w = r.active ?? r.waiting ?? r.installing;
    if (w && w.state !== 'activated') await new Promise<void>((done, no) => { w.addEventListener('statechange', () => { if (w.state === 'activated') done(); if (w.state === 'redundant') no(new Error('The helper did not start.')); }); });
    return r;
  }
  /** This PC is taken off the list. */
  async function alertsForget() { try { if (!base) return; const r = await navigator.serviceWorker.getRegistration(`/at/${base.slice('https://'.length)}/`); if (r?.scope.includes('/at/')) { await call('alerts/off', {}).catch(() => {}); await r.unregister(); } } catch { /* Nothing was there. */ } }
  async function alertState(): Promise<AlertState> {
    if (!('serviceWorker' in navigator)) return 'none';
    if (!('PushManager' in window) || !('Notification' in window)) return /iPhone|iPad/.test(navigator.userAgent) ? 'home' : 'none';
    if (Notification.permission === 'denied') return 'blocked';
    const { on } = (await call('alerts')) as { on: boolean };
    const here = on ? await (await helper()).pushManager.getSubscription() : null;
    return on && here && Notification.permission === 'granted' ? 'on' : 'off';
  }
  async function alertsOn(): Promise<AlertState> {
    if ((await Notification.requestPermission()) !== 'granted') return Notification.permission === 'denied' ? 'blocked' : 'off';
    const { key } = (await call('alerts')) as { key: string };
    const push = (await helper()).pushManager;
    // An address made for another key, for example before the PC was set up anew, cannot be used.
    await (await push.getSubscription())?.unsubscribe();
    const s = await push.subscribe({ userVisibleOnly: true, applicationServerKey: toBytes(key) });
    const [p, a] = [s.getKey('p256dh'), s.getKey('auth')];
    if (!p || !a) throw new Error('No keys were made.');
    await call('alerts', { endpoint: s.endpoint, p256dh: toText(p), auth: toText(a) });
    await call('alerts/test', {});
    return 'on';
  }
  async function alertsOff(): Promise<AlertState> {
    await call('alerts/off', {});
    await (await (await helper()).pushManager.getSubscription())?.unsubscribe();
    return 'off';
  }

  const addThisPhone = (code: string) => newKey('setup/begin', { code }, 'setup/finish');
  /** Makes a passkey on this phone for this PC: asks for it, lets the phone make it, and hands it over. */
  async function newKey(begin: string, body: unknown, finish: string): Promise<unknown> {
    const o = (await call(begin, body)) as {
      challenge: string; rp: PublicKeyCredentialRpEntity; user: { id: string; name: string; displayName: string };
      pubKeyCredParams: PublicKeyCredentialParameters[]; timeout: number; authenticatorSelection: AuthenticatorSelectionCriteria;
      attestation: AttestationConveyancePreference;
    };
    const made = await navigator.credentials.create({
      publicKey: {
        challenge: toBytes(o.challenge), rp: o.rp, user: { ...o.user, id: toBytes(o.user.id) }, pubKeyCredParams: o.pubKeyCredParams,
        timeout: o.timeout, authenticatorSelection: o.authenticatorSelection, attestation: o.attestation,
      },
    });
    if (!(made instanceof PublicKeyCredential) || !(made.response instanceof AuthenticatorAttestationResponse)) throw new Error('No passkey was made.');
    return call(finish, {
      id: made.id, rawId: toText(made.rawId), type: made.type, clientExtensionResults: {},
      response: { attestationObject: toText(made.response.attestationObject), clientDataJSON: toText(made.response.clientDataJSON) },
    });
  }

  async function signIn(): Promise<void> {
    const o = (await call('sign-in/begin', {})) as { challenge: string; rpId: string; timeout: number; allowCredentials: JsonDescriptor[] };
    await call('sign-in/finish', await prove(o.challenge, o.rpId, o.allowCredentials.map((c) => c.id), o.timeout));
  }
  const signAsk = async (a: Ask) => {
    if (!a.sign || !(await meaningOf(a)).honest) throw new ApiError('said', 'The words on the screen are not what would be signed. Nothing was signed.');
    return answerAsk(a.id, true, await prove(a.sign.challenge, a.sign.rpId, [a.sign.credential], a.sign.seconds * 1000));
  };

  /** The live screen: what is open, what has to be signed for it, and the signature over exactly these words. */
  const liveState = async () => (await call('live')) as { open: boolean; why: string | null };
  const livePlan = async () => { const p = (await call('live/plan', {})) as { plan: string; lines: string[]; sign: Sign }; return { id: p.plan, plan: p.plan, lines: p.lines, sign: p.sign, why: '', until: '' } satisfies Ask; };
  const liveStart = (a: Ask) => signPlan('live/start', a);
  const liveStop = () => call('live/stop', {});
  const liveAttention = () => call('live/attention', {});
  const fileAsk = (verb: 'places' | 'list' | 'search' | 'download' | 'pack' | 'packed' | 'forget' | 'folder' | 'rename' | 'recycle' | 'begin' | 'end', body: unknown) => call(`files/${verb}`, body, 240_000).then(whole);

  /** Sends one file in pieces. After a break it goes on by itself, and the same file chosen again later goes on where it stopped. Returns the name it got on the PC. */
  async function putFile(folder: string, file: File, tell: (part: number) => void, stop: AbortSignal): Promise<string> {
    const mark = toHex(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(`${file.name}|${file.size}|${file.lastModified}`))).slice(0, 24);
    const begin = async () => (await call('files/begin', { folder, name: file.name, size: file.size, mark })) as { id: string; have: number };
    let { id, have } = await begin();
    let broken = 0;
    while (have < file.size) {
      if (stop.aborted) return file.name;
      tell(have / file.size);
      try {
        const piece = await file.slice(have, have + 1_500_000).arrayBuffer();
        const r = await fetch(`${base}/api/files/put/${id}/${have}`, { method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: piece, credentials: base ? 'include' : 'same-origin', cache: 'no-store', signal: AbortSignal.any([stop, AbortSignal.timeout(120_000)]) });
        if (r.status === 401) throw new ApiError('sign-in', 'Sign in again.');
        const said = (await r.json().catch(() => null)) as { have?: number; message?: string } | null;
        if (!r.ok || said?.have === undefined) throw new ApiError(said?.message ? 'said' : 'away', said?.message ?? 'The PC cannot be reached.');
        have = said.have; broken = 0;
      } catch (e) {
        if (stop.aborted) return file.name;
        if (e instanceof ApiError && e.kind !== 'away') throw e;
        if (e instanceof DOMException && (e.name === 'NotReadableError' || e.name === 'NotFoundError')) throw new ApiError('said', 'The phone does not give that file any more. Was it changed or moved?');
        // The line broke. It is tried for about two minutes, then he is told.
        if (++broken > 12) throw new ApiError('away', 'The line broke. Choose the same file again later, then it goes on where it stopped.');
        await new Promise((r) => setTimeout(r, Math.min(1000 * 1.5 ** broken, 15_000)));
        try { ({ id, have } = await begin()); } catch (f) { if (f instanceof ApiError && f.kind !== 'away') throw f; }
      }
    }
    tell(1);
    // The PC may ask itself twice, but it makes only one file of it.
    for (let i = 0; ; i++) {
      try { return ((await call('files/end', { id })) as { name: string }).name; }
      catch (e) { if (!(e instanceof ApiError) || e.kind !== 'away' || i >= 6 || stop.aborted) throw e; await new Promise((r) => setTimeout(r, 1000 * 1.5 ** i)); }
    }
  }
  /** A picture of the PC's screen. It is fetched and not linked, because it may come from another PC than the app. */
  async function picture(id: string): Promise<string> {
    const r = await fetch(`${base}/api/pictures/${id}`, { credentials: base ? 'include' : 'same-origin', cache: 'no-store' });
    if (!r.ok) throw new ApiError('said', 'The picture is gone.');
    return URL.createObjectURL(await r.blob());
  }
  /** Signs exactly the words that are shown, and sends the signature. */
  async function signPlan(to: string, a: Ask): Promise<void> {
    if (!a.sign || !(await meaningOf(a)).honest) throw new ApiError('said', 'The words on the screen are not what would be signed. Nothing was signed.');
    await call(to, { plan: a.plan, proof: await prove(a.sign.challenge, a.sign.rpId, [a.sign.credential], a.sign.seconds * 1000) });
  }
  return { base, call, newKey, picture, signPlan, getState, getStatus, getLog, listChats, newChat, openChat, deleteChat, say, answerAsk, answerMail, listReminders, addReminder, tickReminder, deleteReminder, listMail, addMail, removeMail, earsWake, hear, takeGiven, undo, getAskFirst, setAskFirst, listRecipes, saveRecipe, deleteRecipe, pressRecipe, getThink, thinkHarder, stopThink, setThinkAuto, stopTurn, wakeBrain, getBrain, leaveCard, follow, signOut, closeDoor, alertState, alertsOn, alertsOff, alertsForget, addThisPhone, signIn, signAsk, liveState, livePlan, liveStart, liveStop, liveAttention, fileAsk, putFile };
}
export type Pc = ReturnType<typeof connect>;
