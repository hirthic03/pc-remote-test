import { usePc } from './pc';
import { ApiError, type Pc } from './api';
import { useAction } from './App';

/** Opens the PC with the face or the finger: the screen and the files. Once, until he closes it. */
export function useOpenPc(fail: (e: unknown) => boolean) {
  const pc = usePc();
  const { busy, why, run } = useAction();
  return { busy, why, ask: (done: () => void) => run(async () => { await openPc(pc); done(); }, fail) };
}

/** Opens one PC. If he is not signed in there, his face is asked for that first. */
export async function openPc(pc: Pc) {
  let plan;
  try { plan = await pc.livePlan(); } catch (e) { if (!(e instanceof ApiError) || e.kind !== 'sign-in') throw e; await pc.signIn(); plan = await pc.livePlan(); }
  await pc.liveStart(plan);
}
