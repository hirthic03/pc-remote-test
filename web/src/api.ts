export type Step = 'setup' | 'sign-in' | 'in';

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

async function call(path: string, body?: unknown): Promise<unknown> {
  let reply: Response;
  try {
    reply = await fetch(`/api/${path}`, {
      method: body === undefined ? 'GET' : 'POST',
      ...(body === undefined ? {} : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
      credentials: 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(15_000),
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

export const getState = async () => (await call('state')) as { step: Step; version: string };
export const getStatus = async () => (await call('status')) as PcStatus;
export const getLog = async (known: number) => (await call(`log?known=${known}`)) as LogReply;
export interface ChatHead { id: string; title: string; updated: string }
/** What the PC found when it checked an answer. own: nothing was read for it. missing: numbers and dates that stand nowhere. wrote: the same for a file it wrote. failed: the check itself did not work. told: what the PC worked out, when the answer says something else. deeds: what was really done, counted by the PC. */
export interface Proof { found: number; own: boolean; failed?: boolean; told?: string; deeds?: string; missing: string[]; wrote?: string[]; part?: string; hard?: boolean; lines: { from: string; text: string }[];
  /** Only for the big model: how long it thought, which question it answers if others came after it, what it could not read, and that the first answer is better backed by the files. */
  thought?: boolean; minutes?: number; about?: string; saw?: string; weaker?: boolean }
export interface ThinkJob { chat: string; n: number; question: string; model: string; phase: 'waiting' | 'waking' | 'reading' | 'thinking' | 'writing' | 'checking'; why: string | null; seconds: number; thought: number; text: string }
/** The big model that thinks behind the chat. why: why it cannot be asked now. last: why it did not come although he asked for it by name. */
export interface ThinkView { model: string | null; awake: boolean; own: boolean; why: string | null; auto: boolean; job: ThinkJob | null; wrote: { chat: string; n: number } | null; last: { chat: string; n: number; why: string } | null }
export interface ChatLine { n: number; who: 'you' | 'ai' | 'did'; text: string; at: string; brain: string | null; undo: boolean; save: boolean; picture: string | null; proof?: Proof | null }
export interface Recipe { id: string; name: string; says: string }
export interface Sign { challenge: string; rpId: string; credential: string; seconds: number }
export interface Ask { id: string; lines: string[]; why: string; doubt?: string[]; until: string; plan: string | null; sign: Sign | null }
export interface TurnEvent { n: number; chat: string; kind: 'text' | 'clear' | 'state' | 'brain' | 'step' | 'ask' | 'answered' | 'done' | 'failed'; text: string; data: unknown }
export interface BrainPart { name: string; state: 'Off' | 'Starting' | 'Ready' | 'Broken'; problem: string | null }
export interface BrainView { small: BrainPart | null; main: BrainPart | null; why: string | null }
export const listChats = async () => (await call('chats')) as ChatHead[];
export const newChat = async () => (await call('chats', {})) as ChatHead;
export const openChat = async (id: string) => (await call(`chats/${id}`)) as { id: string; lines: ChatLine[]; follow: number | null };
export const deleteChat = (id: string) => call(`chats/${id}/delete`, {});
export const say = async (id: string, text: string) => ((await call(`chats/${id}/say`, { text })) as { follow: number }).follow;
export const answerAsk = (id: string, yes: boolean, proof?: unknown) => call(`approvals/${id}`, { yes, ...(proof ? { proof } : {}) });
export const undo = async (chat: string, n: number) => ((await call(`chats/${chat}/undo/${n}`, {})) as { text: string }).text;
export const listRecipes = async () => (await call('recipes')) as Recipe[];
export const saveRecipe = (chat: string, n: number, name: string) => call('recipes', { chat, n, name });
export const deleteRecipe = (id: string) => call(`recipes/${id}/delete`, {});
export const pressRecipe = async (id: string) => ((await call(`recipes/${id}/press`, {})) as { chat: string }).chat;
export const getThink = async () => (await call('think')) as ThinkView;
export const thinkHarder = (chat: string, n: number) => call(`chats/${chat}/think/${n}`, {});
export const stopThink = () => call('think/stop', {});
export const setThinkAuto = (yes: boolean) => call('think/auto', { yes });
export const stopTurn = () => call('turn/stop', {});
export const wakeBrain = () => call('brain/wake', {});
export const getBrain = async () => (await call('brain')) as BrainView;
export const leaveCard = async () => (await call('brain/leave-card', {})) as BrainView;

/** Reads the live answer. Returns true when it came to its end, false when the line broke before that. */
export async function follow(after: number, take: (e: TurnEvent) => void, signal: AbortSignal): Promise<boolean> {
  let reply: Response;
  try { reply = await fetch(`/api/turn/follow?after=${after}`, { credentials: 'same-origin', cache: 'no-store', signal }); } catch { return false; }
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
export const signOut = () => call('sign-out', {});
export const closeDoor = () => call('close', {});

/** 'home' means an iPhone that has the app open in Safari: Apple allows alerts only for apps on the Home Screen. */
export type AlertState = 'on' | 'off' | 'blocked' | 'home' | 'none';
export async function alertState(): Promise<AlertState> {
  if (!('serviceWorker' in navigator)) return 'none';
  if (!('PushManager' in window) || !('Notification' in window)) return /iPhone|iPad/.test(navigator.userAgent) ? 'home' : 'none';
  if (Notification.permission === 'denied') return 'blocked';
  const { on } = (await call('alerts')) as { on: boolean };
  const here = await (await navigator.serviceWorker.ready).pushManager.getSubscription();
  return on && here && Notification.permission === 'granted' ? 'on' : 'off';
}
export async function alertsOn(): Promise<AlertState> {
  if ((await Notification.requestPermission()) !== 'granted') return Notification.permission === 'denied' ? 'blocked' : 'off';
  const { key } = (await call('alerts')) as { key: string };
  const push = (await navigator.serviceWorker.ready).pushManager;
  // An address made for another key, for example before the PC was set up anew, cannot be used.
  await (await push.getSubscription())?.unsubscribe();
  const s = await push.subscribe({ userVisibleOnly: true, applicationServerKey: toBytes(key) });
  const [p, a] = [s.getKey('p256dh'), s.getKey('auth')];
  if (!p || !a) throw new Error('No keys were made.');
  await call('alerts', { endpoint: s.endpoint, p256dh: toText(p), auth: toText(a) });
  await call('alerts/test', {});
  return 'on';
}
export async function alertsOff(): Promise<AlertState> {
  await call('alerts/off', {});
  await (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.unsubscribe();
  return 'off';
}

const toBytes = (text: string): Uint8Array<ArrayBuffer> => {
  const plain = atob(text.replace(/-/g, '+').replace(/_/g, '/'));
  const bytes = new Uint8Array(plain.length);
  for (let i = 0; i < plain.length; i++) bytes[i] = plain.charCodeAt(i);
  return bytes;
};
const toText = (data: ArrayBuffer): string =>
  btoa(Array.from(new Uint8Array(data), (b) => String.fromCharCode(b)).join('')).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

interface JsonDescriptor { id: string; type: 'public-key'; transports?: AuthenticatorTransport[] }

export async function addThisPhone(code: string): Promise<void> {
  const o = (await call('setup/begin', { code })) as {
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
  await call('setup/finish', {
    id: made.id, rawId: toText(made.rawId), type: made.type, clientExtensionResults: {},
    response: { attestationObject: toText(made.response.attestationObject), clientDataJSON: toText(made.response.clientDataJSON) },
  });
}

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

export async function signIn(): Promise<void> {
  const o = (await call('sign-in/begin', {})) as { challenge: string; rpId: string; timeout: number; allowCredentials: JsonDescriptor[] };
  await call('sign-in/finish', await prove(o.challenge, o.rpId, o.allowCredentials.map((c) => c.id), o.timeout));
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
export const signAsk = async (a: Ask) => {
  if (!a.sign || !(await meaningOf(a)).honest) throw new ApiError('said', 'The words on the screen are not what would be signed. Nothing was signed.');
  return answerAsk(a.id, true, await prove(a.sign.challenge, a.sign.rpId, [a.sign.credential], a.sign.seconds * 1000));
};

/** Turns anything that can go wrong into one plain sentence. */
export function sayWhy(e: unknown): string {
  if (e instanceof ApiError) return e.message;
  if (e instanceof DOMException && e.name === 'NotAllowedError') return 'Face ID or fingerprint was cancelled or took too long. Try again.';
  return 'Something went wrong on this phone. Try again.';
}
