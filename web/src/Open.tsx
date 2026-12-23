import { livePlan, liveStart } from './api';
import { useAction } from './App';

/** Opens the PC with the face or the finger: the screen and the files. Once, until he closes it. */
export function useOpenPc(fail: (e: unknown) => boolean) {
  const { busy, why, run } = useAction();
  return { busy, why, ask: (done: () => void) => run(async () => { await liveStart(await livePlan()); done(); }, fail) };
}
