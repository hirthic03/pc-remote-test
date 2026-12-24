// How much of real recorded speech the cutter keeps, at every loudness and in a noisy room: node tests/voice/keep.mjs <folder with en_us, ms_my, ta_in> [how many] [show] [0 or 1: which half]
// Frames that hold clear voice must all be in a piece. Made-up tones passed here when more than half of quiet real voices was lost (25 December 2026). So this one counts, not those.
// The recordings are the test set of FLEURS (CC BY 4.0) and are not kept in this repository.
import { createRequire } from 'node:module'; import { mkdtempSync, readFileSync, readdirSync } from 'node:fs'; import { join } from 'node:path'; import { pathToFileURL, fileURLToPath } from 'node:url';
const need = createRequire(new URL('../../web/package.json', import.meta.url)), { build } = need('vite'); const out = mkdtempSync('/tmp/pcr-loss-');
await build({ configFile: false, logLevel: 'error', build: { outDir: out, lib: { entry: fileURLToPath(new URL('../../web/src/voice.ts', import.meta.url)), formats: ['es'], fileName: () => 'voice.mjs' }, minify: false } });
const { Cutter } = await import(pathToFileURL(join(out, 'voice.mjs')).href);
const wav = (f) => { const b = readFileSync(f); let at = 12; while (at < b.length) { const id = b.toString('latin1', at, at + 4), n = b.readUInt32LE(at + 4); if (id === 'data') { const s = new Float32Array(Math.min(n, b.length - at - 8) >> 2); for (let i = 0; i < s.length; i++) s[i] = b.readFloatLE(at + 8 + i * 4); return s; } at += 8 + n + (n & 1); } };
const F = 320; let total = 0, lostAll = 0, files = 0, badFiles = 0;
for (const [gain, hiss, lead = 9600] of [[1, 0.0004, 0], [0.15, 0.0004, 0], [1, 0], [1, 0.0004], [1, 0.004], [0.15, 0.0004], [0.03, 0.0002], [1, 0.02], [0.3, 0.02]]) {
  total = lostAll = files = badFiles = 0; let early = 0, never = 0, sent = 0, had = 0, noisy = 0;
  for (const set of ['en_us', 'ms_my', 'ta_in']) for (const f of readdirSync(`${process.argv[2]}/${set}`).filter((x) => x.endsWith('.wav')).filter((_, i) => i % 2 === Number(process.argv[5] ?? 0)).slice(0, Number(process.argv[3] ?? 60))) {
    let w = wav(`${process.argv[2]}/${set}/${f}`); if (lead === 0) { const top = w.reduce((a, x) => Math.max(a, Math.abs(x)), 0); w = w.slice(w.findIndex((x) => Math.abs(x) > top * 0.2)); } const s = new Float32Array(lead + w.length + 16000 * 7); s.set(w, lead); const clean = s.map((x) => x * gain), hum = hiss / Math.sqrt(3); { let b = 0, h = 0; for (let i = 0; i < clean.length; i++) { const x = clean[i], y = x - b + 0.94 * h; b = x; h = y; clean[i] = y; } }
    for (let i = 0; i < s.length; i++) s[i] = s[i] * gain + hiss * (2 * Math.random() - 1);
    // Which samples come out: each piece is found again by its place.
    const pieces = []; const c = new Cutter((p) => pieces.push(p)); let done = -1;
    for (let i = 0; i < s.length; i += 1024) { c.push(s.slice(i, i + 1024)); if (done < 0 && c.heard && c.silent > 200) { done = i; break; } } c.end();
    const kept = new Uint8Array(Math.ceil(s.length / F)); let from = 0;
    for (const p of pieces) { for (let k = from; k * F + p.length <= s.length + F; k++) { let same = true; for (const j of [100, 700, 1500, p.length - 200]) if (Math.abs(Math.round(Math.max(-1, Math.min(1, s[k * F + j] ?? 9)) * 32767) - p[j]) > 1) { same = false; break; } if (same) { for (let q = 0; q < p.length / F; q++) kept[k + q] = 1; from = k + p.length / F; break; } } }
    const pow = []; for (let i = 0; i + F <= s.length; i += F) { let e = 0; for (let j = 0; j < F; j++) e += clean[i + j] ** 2; pow.push(Math.sqrt(e / F)); }
    const loud = [...pow].sort((a, b) => b - a)[Math.floor(w.length / F * 0.05)]; if (loud < 6 * hum) { noisy++; continue; } let v = 0, l = 0; pow.forEach((p, k) => { if (p > loud * 0.12 && p > 2 * hum) { v++; if (!kept[k]) l++; } });
    total += v; lostAll += l; files++; let lastV = 0; pow.forEach((p, k) => { if (p > loud * 0.12 && p > 2 * hum && k * F < w.length + lead) lastV = k * F; }); if (done >= 0 && done < lastV) early++; if (done < 0) never++; sent += pieces.reduce((a, p) => a + p.length, 0); had += w.length; if (l > 5) { badFiles++; if (process.argv[4]) console.log(set, f, `${(l * 0.02).toFixed(1)} s of ${(v * 0.02).toFixed(1)} s lost at ${pow.map((q, k) => q > loud * 0.12 && q > 2 * hum && !kept[k] ? (k * 0.02).toFixed(1) : '').filter((x, i, a) => x && a[i - 1] !== x).slice(0, 12).join(' ')}, ${pieces.length} pieces, ended at ${(done / 16000).toFixed(1)} of ${(w.length / 16000 + 0.6).toFixed(1)}`); }
  }
  console.log(`loudness ${gain}, room ${hiss}${lead ? '' : ', speaking from the first moment'}: ${files} recordings (${noisy} too noisy for anybody), voice lost in ${badFiles}, ${(100 * lostAll / total).toFixed(2)} % of the voice; ended too early ${early}, never by itself ${never}; sent ${(100 * sent / had).toFixed(0)} % of the recording`);
}
