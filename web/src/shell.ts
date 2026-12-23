import { createContext, useContext } from 'react';
import { connect, type Pc } from './api';

export interface Known { base: string; name: string }
export interface PcName { host: string; name: string }
/** What the app knows about all of his PCs. The first one is the PC that this app comes from. */
export interface Shell {
  pcs: Known[]; at: string; go(base: string): void;
  /** The list as he wants it, without the first PC. */
  save(list: PcName[]): Promise<void>;
  /** What a PC calls itself. */
  named(base: string, name: string): void;
  /** He is signed in at this PC now. */
  inside(base: string): Promise<void>;
  /** The live screens of several PCs next to each other. */
  showAll(): void;
  /** The page for moving to a new phone. */
  startMove(): void;
}
export const MOST_PCS = 10, MOST_SCREENS = 4;
export const ShellHere = createContext<Shell>(null as unknown as Shell);
export const useShell = () => useContext(ShellHere);

const all = new Map<string, Pc>();
/** One connection for each PC, the same one every time. */
export const pcAt = (base: string): Pc => { let pc = all.get(base); if (!pc) all.set(base, pc = connect(base)); return pc; };
export const hostOf = (base: string) => base ? base.slice('https://'.length) : location.host;
export const baseOf = (host: string) => host === location.host ? '' : `https://${host}`;

const KEY = 'pcr.pcs';
export const kept = (): { list: PcName[]; fresh: boolean } => {
  try {
    const o = JSON.parse(localStorage.getItem(KEY) ?? 'null') as { list?: unknown; fresh?: unknown } | null;
    const list = Array.isArray(o?.list) ? (o.list as { host?: unknown; name?: unknown }[]).filter((p): p is PcName => typeof p?.host === 'string' && /^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(p.host) && typeof p.name === 'string') : [];
    return { list, fresh: o?.fresh === true };
  } catch { return { list: [], fresh: false }; }
};
/** fresh: changed here while the first PC could not be reached, so it has to be told. */
export const keepPcs = (list: PcName[], fresh: boolean) => { try { localStorage.setItem(KEY, JSON.stringify({ list, fresh })); } catch { /* Then the first PC tells the list again. */ } };

const NAMES = 'pcr.names';
/** What each PC calls itself. A PC that is off can still be named this way. */
export const keptNames = (): Record<string, string> => { try { const o: unknown = JSON.parse(localStorage.getItem(NAMES) ?? '{}'); return typeof o === 'object' && o !== null ? Object.fromEntries(Object.entries(o).filter((e): e is [string, string] => typeof e[1] === 'string')) : {}; } catch { return {}; } };
export const keepNames = (all: Record<string, string>) => { try { localStorage.setItem(NAMES, JSON.stringify(all)); } catch { /* Then they are learned again. */ } };
