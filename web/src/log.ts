import type { LogEntry, LogReply } from './api';

/** Each PC has a log of its own. */
const key = (base: string) => `pcr.log${base}`;
const START = '0'.repeat(64);
export interface Mark { n: number; hash: string }

export function lastMark(base: string): Mark {
  try {
    const m: unknown = JSON.parse(localStorage.getItem(key(base)) ?? 'null');
    if (typeof m === 'object' && m !== null && 'n' in m && 'hash' in m && Number.isSafeInteger(m.n) && typeof m.hash === 'string') return m as Mark;
  } catch { /* No mark is kept, so the check starts from the beginning. */ }
  return { n: 0, hash: START };
}
/** Remembers the newest line, so that any later change to what came before it is noticed. */
export const keep = (base: string, m: Mark) => { try { localStorage.setItem(key(base), JSON.stringify(m)); } catch { /* The next check then covers less. */ } };

async function fingerprint(e: LogEntry): Promise<string> {
  const enc = new TextEncoder();
  const parts = [String(e.n), e.at, e.event, e.detail, e.prev].flatMap((p) => {
    const bytes = enc.encode(p);
    return [enc.encode(`${bytes.length}:`), bytes];
  });
  const hash = await crypto.subtle.digest('SHA-256', await new Blob(parts).arrayBuffer());
  return Array.from(new Uint8Array(hash), (b) => b.toString(16).padStart(2, '0')).join('');
}

/** Checks the log against what this phone saw last time. Returns null when all is well, else what is wrong. */
export async function checkLog(base: string, reply: LogReply, mark: Mark): Promise<string | null> {
  if (reply.problem) return reply.problem;
  if (reply.count < mark.n) return 'The log on the PC is shorter than it was when this phone last looked.';
  if (reply.knownHash !== mark.hash) return 'An older part of the log on the PC was changed since this phone last looked.';
  let before: LogEntry | undefined;
  for (const e of reply.entries) {
    if ((await fingerprint(e)) !== e.hash || (before && (e.prev !== before.hash || e.n !== before.n + 1))) return `Line ${e.n} of the log does not hold together.`;
    before = e;
  }
  if (before ? before.hash !== reply.head || before.n !== reply.count : reply.count !== 0) return 'The end of the log does not match.';
  keep(base, { n: reply.count, hash: reply.head });
  return null;
}
