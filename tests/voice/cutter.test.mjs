// The part of the phone app that hears where somebody speaks, without a browser: thousands of pieces of sound, quiet and loud, clean and full of noise.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
const need = createRequire(new URL('../../web/package.json', import.meta.url)), { build } = need('vite');
const out = mkdtempSync(join(tmpdir(), 'pcr-voice-'));
await build({ configFile: false, logLevel: 'error', build: { outDir: out, lib: { entry: fileURLToPath(new URL('../../web/src/voice.ts', import.meta.url)), formats: ['es'], fileName: () => 'voice.mjs' }, minify: false } });
const { Cutter, Down } = await import(pathToFileURL(join(out, 'voice.mjs')).href);

let seed = 1; const dice = () => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed / 0x7fffffff; };
/** Syllables: a tone that goes up and down, with a little of everything else in it. */
const voice = (seconds, loud) => Float32Array.from({ length: seconds * 16000 }, (_, i) => { const t = i / 16000; return loud * (0.55 + 0.45 * Math.sin(2 * Math.PI * 3.7 * t)) * (0.7 * Math.sin(2 * Math.PI * 170 * t) + 0.3 * Math.sin(2 * Math.PI * 930 * t)); });
const still = (seconds) => new Float32Array(seconds * 16000);
const join_ = (...p) => { const all = new Float32Array(p.reduce((n, x) => n + x.length, 0)); let at = 0; for (const x of p) { all.set(x, at); at += x.length; } return all; };
const noisy = (s, loud) => s.map((x) => x + loud * (2 * dice() - 1));
const run = (sound, step = 2048) => { const pieces = []; const c = new Cutter((p) => pieces.push(p)); for (let i = 0; i < sound.length; i += step) c.push(sound.slice(i, i + step)); const before = c.heard; c.end(); return { c, before, pieces, seconds: pieces.map((p) => p.length / 16000) }; };

for (const [loud, noise] of [[0.3, 0.001], [0.3, 0.02], [0.05, 0.001], [0.02, 0.0005], [0.006, 0.0002], [0.004, 0.00005]])
  for (const wait of [0, 0.4, 2]) test(`a voice of ${loud} in noise of ${noise}, ${wait} s after the tap`, () => {
    const r = run(noisy(join_(still(wait), voice(2, loud), still(1)), noise)); assert.ok(r.before, 'not heard while he speaks'); assert.equal(r.pieces.length, 1); assert.ok(r.seconds[0] >= 1.9 && r.seconds[0] <= 3.6, String(r.seconds));
  });
for (const noise of [0, 0.00005, 0.001, 0.01, 0.05, 0.3]) test(`only noise of ${noise}`, () => { assert.equal(run(noisy(still(15), noise)).before, false); });
test('a fan starts to run', () => { assert.equal(run(join_(noisy(still(2), 0.0005), noisy(still(13), 0.05))).before, false); });
test('clicks on a table', () => { const s = noisy(still(12), 0.0005); for (let k = 1; k < 11; k++) for (let i = 0; i < 400; i++) s[k * 16000 + i] = 0.6 * Math.sin(i / 3) * Math.exp(-i / 90); assert.equal(run(s).before, false); });
test('in doubt the PC gets all of it and decides', () => { const s = noisy(still(3), 0.0002); for (let i = 0; i < 3200; i++) s[20000 + i] += 0.05 * Math.sin(i / 9); const r = run(s); assert.equal(r.before, false); assert.equal(r.pieces.length, 1); });
test('a long talk is cut in its pauses, and nothing of it is lost', () => {
  const r = run(noisy(join_(voice(6, 0.2), still(1), voice(7, 0.2), still(1.2), voice(3, 0.2)), 0.001)); assert.equal(r.pieces.length, 3); const all = r.seconds.reduce((a, b) => a + b, 0); assert.ok(all >= 16 && all <= 18.4, String(r.seconds)); assert.ok(r.seconds[0] >= 6 && r.seconds[1] >= 7 && r.seconds[2] >= 3, String(r.seconds));
});
test('he speaks for two minutes without a pause: no piece is longer than 24 seconds, and nothing is lost', () => { const r = run(noisy(voice(120, 0.2), 0.001)); assert.ok(r.seconds.every((s) => s <= 24.1), String(r.seconds)); assert.ok(Math.abs(r.seconds.reduce((a, b) => a + b, 0) - 120) < 0.5, String(r.seconds)); });
test('his voice comes back the same, whatever size the pieces of the phone have', () => { const s = noisy(join_(still(0.5), voice(3, 0.2), still(0.5)), 0.001), a = run(s, 128), b = run(s, 4096); assert.deepEqual([...a.pieces[0]], [...b.pieces[0]]); });

/** How much of one tone is in a sound. */
const part = (s, hz, rate = 16000) => { let a = 0, b = 0; for (let i = 2000; i < s.length - 2000; i++) { a += s[i] * Math.cos(2 * Math.PI * hz * i / rate); b += s[i] * Math.sin(2 * Math.PI * hz * i / rate); } return 2 * Math.hypot(a, b) / (s.length - 4000); };
for (const rate of [48000, 44100, 24000, 16000, 96000]) test(`the sound of a phone with ${rate} a second is brought down cleanly`, () => {
  const tone = (hz) => { const d = new Down(rate), all = []; const src = Float32Array.from({ length: rate * 2 }, (_, i) => 0.5 * Math.sin(2 * Math.PI * hz * i / rate)); for (let i = 0; i < src.length; i += 2048) all.push(d.push(src.slice(i, i + 2048))); return join_(...all); };
  const low = tone(1000), high = tone(3400); assert.ok(Math.abs(low.length - 32000) < 60, String(low.length)); assert.ok(Math.abs(part(low, 1000) - 0.5) < 0.02, String(part(low, 1000))); assert.ok(Math.abs(part(high, 3400) - 0.5) < 0.04, String(part(high, 3400)));
  // What is too high for a voice must vanish and not come back as another tone.
  if (rate >= 24000) { const gone = tone(11000); assert.ok(Math.max(...gone.slice(2000, -2000).map(Math.abs)) < 0.02, String(Math.max(...gone.slice(2000, -2000).map(Math.abs)))); }
});
test('the microphone gives nothing for a moment before it runs: the room after that is no voice', () => {
  const r = run(join_(still(0.4), noisy(join_(still(0.5), voice(1.5, 0.2), still(5)), 0.0005))); assert.ok(r.before); assert.equal(r.pieces.length, 1); assert.ok(r.seconds[0] < 2.6, String(r.seconds));
});
test('he speaks from the very first moment on', () => { const r = run(noisy(join_(voice(3, 0.1), still(2)), 0.001)); assert.ok(r.before); assert.equal(r.pieces.length, 1); assert.ok(r.seconds[0] >= 2.98, String(r.seconds)); });
test('a phone that takes the room out by itself', () => { const r = run(join_(still(1), voice(2, 0.05), still(1), voice(2, 0.05), still(1), voice(2, 0.05), still(2))); assert.ok(r.before); const all = r.seconds.reduce((a, b) => a + b, 0); assert.ok(all > 7.9 && all < 9, String(r.seconds)); });
for (const rate of [16000, 44100, 48000]) for (const depth of [0.4, 0.3]) test(`he never pauses, a phone with ${rate} a second, and he is not stopped in the middle (${depth})`, () => {
  for (let lead = 0; lead < 1; lead += 0.02) {
    const d = new Down(rate), got = []; const c = new Cutter((p) => got.push(p.length / 16000)); let done = 0;
    for (let i = 0; i < rate * 14 && !done; i += 2048) {
      c.push(d.push(Float32Array.from({ length: 2048 }, (_, k) => { const t = (i + k) / rate; return t < 0.1 ? 0 : (t > lead && t < lead + 5.2 ? 0.25 * (0.6 + depth * Math.sin(2 * Math.PI * 4 * t)) * Math.sin(2 * Math.PI * 180 * t) : 0) + 0.0005 * (2 * dice() - 1); })));
      if (c.heard ? c.silent > 200 : c.silent > 600) done = i / rate;
    }
    c.end(); const all = got.reduce((a, b) => a + b, 0); assert.ok(done > lead + 8.6 && done < lead + 5.2 + 5, `lead ${lead}: done at ${done}`); assert.ok(all >= 5 && all < 7, `lead ${lead}: ${got}`);
  }
});

test('a machine that comes and goes only a little is no voice, also when it ran from the first moment on', () => {
  for (const depth of [0.05, 0.1, 0.17]) for (const pace of [0.7, 2, 5]) { const s = Float32Array.from({ length: 16000 * 15 }, (_, i) => 0.05 * (1 + depth * Math.sin(2 * Math.PI * pace * i / 16000)) * (2 * dice() - 1)); assert.equal(run(s).before, false, `${depth} ${pace}`); }
});
