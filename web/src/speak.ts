/** Reads an answer aloud, with the voice that is on the phone itself. */
const TAG: Record<string, string[]> = { en: ['en-GB', 'en-US', 'en'], ms: ['ms-MY', 'ms', 'id-ID', 'id'], ta: ['ta-IN', 'ta-MY', 'ta-SG', 'ta'] };
const KEY = 'pcr.aloud';
export const canSpeak = (): boolean => 'speechSynthesis' in window && typeof SpeechSynthesisUtterance !== 'undefined';
export const aloud = (): boolean => { try { return canSpeak() && localStorage.getItem(KEY) === 'yes'; } catch { return false; } };
export const setAloud = (yes: boolean): void => { try { localStorage.setItem(KEY, yes ? 'yes' : 'no'); } catch { /* Then only until the app is closed. */ } if (!yes) hush(); };

/** An iPhone speaks only after something was spoken inside a tap. So his tap on the microphone says nothing, aloud. */
export function prime(): void { if (canSpeak() && !speechSynthesis.speaking) { const u = new SpeechSynthesisUtterance(' '); u.volume = 0; speechSynthesis.speak(u); } }
export function hush(): void { if (canSpeak()) speechSynthesis.cancel(); }

export function languageOf(text: string): 'en' | 'ms' | 'ta' {
  if (/[\u0B80-\u0BFF]{3}/.test(text)) return 'ta';
  const words = text.toLowerCase().match(/\p{L}+/gu) ?? [], few = new Set(['yang', 'dan', 'untuk', 'dengan', 'anda', 'saya', 'tidak', 'ialah', 'adalah', 'pada', 'daripada', 'ini', 'itu', 'akan', 'telah', 'dalam', 'kepada', 'tiada', 'sudah']);
  return words.filter((w) => few.has(w)).length > words.length * 0.08 ? 'ms' : 'en';
}
/** Stars, lines and lists are for the eye. */
export const plain = (text: string): string => text.replace(/```[\s\S]*?```/g, ' ').replace(/[*_#`>|]+/g, ' ').replace(/^\s*[-•]\s+/gm, '').replace(/https?:\/\/\S+/g, ' link ').replace(/\bRM\s?(\d)/g, 'Ringgit $1').replace(/\s*\n+\s*/g, '. ').replace(/([.!?:])\s*\./g, '$1').replace(/\s+/g, ' ').trim();

export function speak(text: string): void {
  if (!canSpeak()) return;
  hush();
  const lang = languageOf(text), voices = speechSynthesis.getVoices(), tags = TAG[lang]!;
  const voice = tags.map((t) => voices.find((v) => v.lang.replace('_', '-').toLowerCase().startsWith(t.toLowerCase()))).find(Boolean);
  // Long pieces stop in the middle on some phones, so each sentence goes alone. More than a minute and a half nobody listens to.
  for (const s of (plain(text).match(/[^.!?]+[.!?]*\s*/g) ?? []).slice(0, 14)) { const u = new SpeechSynthesisUtterance(s.trim()); u.lang = voice?.lang ?? tags[0]!; if (voice) u.voice = voice; speechSynthesis.speak(u); }
}
