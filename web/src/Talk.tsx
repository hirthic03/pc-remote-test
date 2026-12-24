import { useCallback, useEffect, useRef, useState, type CSSProperties } from 'react';
import { sayWhy } from './api';
import { Icon } from './Icon';
import { usePc } from './pc';
import { hush, prime } from './speak';
import { Voice, WHY, type Hearing, type Tongue } from './voice';

const KEY = 'pcr.tongue';
const kept = (): Tongue => { try { const t = localStorage.getItem(KEY); return t === 'en' || t === 'ms' || t === 'ta' ? t : 'auto'; } catch { return 'auto'; } };
const NAMES: Record<Tongue, string> = { auto: 'Any language', en: 'English', ms: 'Bahasa Malaysia', ta: 'தமிழ்' };

/** The microphone. What was heard goes into the field where he would type, and from there it is sent after three seconds, unless he stops it. */
export function Mic({ disabled, onWords, onSaid, fail }: { disabled: boolean; onWords: (text: string, send: boolean) => void; onSaid: (why: string | null) => void; fail: (e: unknown) => boolean }) {
  const pc = usePc();
  const [h, setH] = useState<Hearing | null>(null);
  const [tongue, setTongue] = useState<Tongue>(kept);
  const voice = useRef<Voice | null>(null);
  const start = useCallback((lang: Tongue) => {
    voice.current?.cancel(); onSaid(null); hush(); prime();
    // The PC gets its ears ready while he still speaks.
    pc.earsWake().catch((e: unknown) => { if (fail(e)) voice.current?.cancel(); });
    const v = new Voice(pc.hear, lang, setH,
      (text, sure) => { setH(null); if (sure < 0.45) onSaid('I am not sure that I heard this right. Look at it before you send it.'); onWords(text, sure >= 0.45); },
      (why) => { setH(null); if (typeof why === 'string') onSaid(WHY[why]); else if (!fail(why)) onSaid(sayWhy(why)); });
    voice.current = v; void v.start();
  }, [pc, fail, onWords, onSaid]);
  useEffect(() => () => voice.current?.cancel(), []);
  const choose = (t: Tongue) => { try { localStorage.setItem(KEY, t); } catch { /* It is then asked again next time. */ } setTongue(t); start(t); };
  if (!h) return <button type="button" className="mic" aria-label="Talk" title="Talk" disabled={disabled} onClick={() => start(tongue)}><Icon name="mic" /></button>;
  return (
    <div className="hearing" role="dialog" aria-label="Listening">
      <div className="ear" data-state={h.state} style={{ '--loud': h.level.toFixed(2) } as CSSProperties} aria-hidden="true"><i /><i /><Icon name="mic" /></div>
      <p role="status" className="quiet">{h.state === 'asking' ? 'Waiting for the microphone' : h.state === 'busy' ? 'Your PC writes it down' : h.state === 'away' ? 'The PC cannot be reached. What you said is kept.' : h.left !== null ? `Done in ${h.left}. Go on speaking if there is more.` : `Listening, ${Math.floor(h.seconds / 60)}:${String(h.seconds % 60).padStart(2, '0')}`}</p>
      {h.text && <p className="heard">{h.text}</p>}
      {h.state === 'listening' && <label className="tongue"><span className="quiet">I speak</span><select value={tongue} onChange={(e) => choose(e.target.value as Tongue)}>{(Object.keys(NAMES) as Tongue[]).map((t) => <option key={t} value={t}>{NAMES[t]}</option>)}</select></label>}
      <div className="keys">
        {h.state === 'listening' && <button type="button" className="main" onClick={() => voice.current?.finish()}>Done</button>}
        {h.state === 'away' && <button type="button" className="main" onClick={() => voice.current?.again()}>Try again</button>}
        <button type="button" className="small" onClick={() => { voice.current?.cancel(); voice.current = null; setH(null); }}>Cancel</button>
      </div>
    </div>
  );
}
