// The microphone, from the tap to the answer. The microphone itself is pretended inside the page: it is silent, makes noise or "speaks" when the test says so.
// The speech engine is a stand-in as well. How well the real one understands is measured in tests/voice with recordings of real people.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { closeBrowser, sleep, ENGINE } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot } = make(test);
after(closeBrowser);

/** how: ok, blocked, none, taken, late. */
const mic = (s, how = 'ok') => s.context.addInitScript((mood) => {
  window.pcrMic = { opened: 0, stopped: 0, mood };
  // The last one belongs to the app. The phone can take it away without a word.
  const Real = window.AudioContext, all = []; window.AudioContext = class extends Real { constructor(...a) { super(...a); all.push(this); } }; window.pcrMic.dead = () => all.filter((a) => a.state === 'running' && !a.pretend).map((a) => a.suspend());
  const open = async () => {
    const m = window.pcrMic; m.opened++;
    if (m.mood === 'blocked') throw new DOMException('no', 'NotAllowedError');
    if (m.mood === 'none') throw new DOMException('no', 'NotFoundError');
    if (m.mood === 'taken') throw new DOMException('no', 'NotReadableError');
    if (m.mood === 'slow') setTimeout(() => { m.hiss(0.0005); m.sounds = performance.now(); }, 900);
    if (m.mood === 'late') await new Promise((r) => { m.allow = r; });
    const audio = new Real(), out = audio.createMediaStreamDestination(), voice = audio.createOscillator(), beat = audio.createOscillator(), depth = audio.createGain(), loud = audio.createGain(), noise = audio.createBufferSource(), hiss = audio.createGain();
    const room = audio.createBuffer(1, audio.sampleRate, audio.sampleRate), d = room.getChannelData(0); for (let i = 0; i < d.length; i++) d[i] = Math.random() * 2 - 1;
    // A tone that rises and falls four times a second, as syllables do.
    voice.frequency.value = 180; beat.frequency.value = 4; depth.gain.value = 0.4; loud.gain.value = 0; const syllable = audio.createGain(); syllable.gain.value = 0.6;
    beat.connect(depth); depth.connect(syllable.gain); voice.connect(syllable); syllable.connect(loud); loud.connect(out);
    noise.buffer = room; noise.loop = true; hiss.gain.value = m.mood === 'slow' ? 0 : 0.0005; noise.connect(hiss); hiss.connect(out);
    voice.start(); beat.start(); noise.start(); void audio.resume();
    m.speak = (on, how_ = 0.25) => { loud.gain.value = on ? how_ : 0; }; m.hiss = (x) => { hiss.gain.value = x; };
    const track = out.stream.getAudioTracks()[0], stop = track.stop.bind(track); track.stop = () => { m.stopped++; stop(); }; m.end = () => { stop(); track.dispatchEvent(new Event('ended')); };
    return out.stream;
  };
  if (mood === 'no api') Object.defineProperty(navigator, 'mediaDevices', { value: undefined, configurable: true });
  else Object.defineProperty(navigator, 'mediaDevices', { value: { getUserMedia: open }, configurable: true });
}, how);
const speak = async (s, ms, loud) => { await s.page.evaluate((l) => window.pcrMic.speak(true, l), loud); await sleep(ms); await s.page.evaluate(() => window.pcrMic.speak(false)); };
const talk = async (s) => { await s.page.getByRole('button', { name: 'Talk', exact: true }).tap(); await s.see(/Listening, 0:0/); };
const field = (s) => s.page.getByLabel('Message', { exact: true });
const says = (...t) => ({ says: t.map((x) => typeof x === 'string' ? { text: x, language: 'en', sure: 0.9 } : x) });

on('he taps, speaks, and it is done without typing', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('What is two and two?')); s.ai([{ if: '.', say: 'Four.' }]);
  await talk(s); await shot(s, 'voice-listening');
  await speak(s, 1500);
  // He says nothing more. After a few seconds it is done by itself, shows what it heard, and sends it.
  await s.see(/Done in \d/, 8000); await s.see(/Sending in 3/, 12_000); assert.equal(await field(s).inputValue(), 'What is two and two?'); await shot(s, 'voice-heard');
  await s.see('Four.', 20_000); assert.equal(await field(s).inputValue(), '');
  assert.equal(s.heard.length, 1); assert.ok(s.heard[0].seconds > 1.3 && s.heard[0].seconds < 7, JSON.stringify(s.heard)); assert.ok(s.heard[0].loud > 0.02, JSON.stringify(s.heard));
  const m = await s.page.evaluate(() => ({ opened: window.pcrMic.opened, stopped: window.pcrMic.stopped })); assert.deepEqual(m, { opened: 1, stopped: 1 });
});

on('a pause in the middle: what the PC began too early does not count, and nothing is there twice', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('Email Azlan.', 'Email Azlan that we come at three.')); s.ai([{ if: '.', say: 'All right.' }]);
  await talk(s); await speak(s, 1000); await sleep(1700); await speak(s, 1200); await s.see(/Sending in/, 20_000); assert.equal(await field(s).inputValue(), 'Email Azlan that we come at three.');
  assert.equal(s.heard.length, 2); assert.ok(s.heard[1].seconds > s.heard[0].seconds + 2, JSON.stringify(s.heard));
});

on('the PC begins to write in his first pause, so he waits less', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears({ mood: 'slow', says: [{ text: 'What is two and two?', language: 'en', sure: 0.9 }] }); s.ai([{ if: '.', say: 'Four.' }]);
  await talk(s); await speak(s, 1200); const t = Date.now(); await s.see(/Sending in/, 20_000); const waited = Date.now() - t; assert.ok(waited < 7000, `he waited ${waited} ms`); assert.equal(s.heard.length, 1);
});

on('he can stop the sending and change a word', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('Delete report fifty')); s.ai([{ if: '.', say: 'All right.' }]);
  await talk(s); await speak(s, 900); await s.tap('Done'); await s.see(/Sending in/, 12_000); await s.tap('Wait, let me change it'); await sleep(4000);
  assert.equal(await field(s).inputValue(), 'Delete report fifty'); assert.equal(await s.page.locator('.thread article').count(), 0);
  await field(s).fill('Delete report fifteen'); await sleep(3500); assert.equal(await s.page.locator('.thread article').count(), 0);
  // Talking again adds to what stands there.
  s.ears(says('and tell me when it is done')); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see(/Sending in/, 12_000); assert.equal(await field(s).inputValue(), 'Delete report fifteen and tell me when it is done');
  // Touching the field stops the sending as well.
  await field(s).tap(); await s.page.getByText(/Sending in/).waitFor({ state: 'detached' });
});

on('a long talk is written down while he still speaks, and no piece changes its place', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('Move the reports to the archive.', { text: 'Lepas itu telefon Azlan.', language: 'ms', sure: 0.8 }, 'And remind me tomorrow.')); s.ai([{ if: '.', say: 'Good.' }]);
  await talk(s); await speak(s, 5200); await sleep(1100); await s.see('Move the reports to the archive.', 15_000); await s.see(/Listening|Done in/);
  await speak(s, 5200); await sleep(1100); await speak(s, 1200); await s.tap('Done'); await s.see(/Sending in/, 20_000);
  assert.equal(await field(s).inputValue(), 'Move the reports to the archive. Lepas itu telefon Azlan. And remind me tomorrow.');
  // The language is found out once. After that the PC saves that work.
  assert.deepEqual(s.heard.map((h) => h.language), ['auto', 'en', 'en']);
});

on('he chooses his language, and it is remembered', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says({ text: 'நாளை என்ன வேலை?', language: 'ta', sure: 0.9 })); s.ai([{ if: '.', say: 'சரி.' }]);
  await talk(s); await s.page.getByLabel('I speak').selectOption('ta'); await s.see(/Listening, 0:0/); await speak(s, 1000); await s.tap('Done'); await s.see(/Sending in/, 12_000); await s.see('சரி.', 20_000);
  assert.equal(s.heard.at(-1).language, 'ta');
  await s.page.reload(); await s.ready(); await talk(s); assert.equal(await s.page.getByLabel('I speak').inputValue(), 'ta'); await s.tap('Cancel');
});

for (const [how, why] of [['blocked', /microphone is not allowed/], ['none', /gives no microphone/], ['taken', /cannot be used now/], ['no api', /gives no microphone/]])
  on(`no microphone: ${how}`, async (s) => {
    await mic(s, how); await s.addPhone('chat'); await s.page.getByRole('button', { name: 'Talk', exact: true }).tap(); await s.see(why);
    // The rest goes on, and he can try again.
    await field(s).fill('Hi'); s.ai([{ if: '.', say: 'Hello.' }]); await s.tap('Send'); await s.see('Hello.', 20_000);
  });

on('silence, noise and a click are no words', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears({ says: [{ text: '', language: null, sure: 0 }] });
  await talk(s); await s.page.evaluate(() => window.pcrMic.hiss(0.05)); await s.see('I heard nothing.', 25_000); assert.equal(await field(s).inputValue(), ''); await shot(s, 'voice-nothing');
  s.ears({ says: [{ text: '', language: null, sure: 0 }] }); await talk(s); await speak(s, 30); await s.tap('Done'); await s.see('I heard nothing.'); assert.equal(await field(s).inputValue(), '');
  // The engine heard a voice and no words in it.
  s.ears({ says: [{ text: '', language: null, sure: 0 }] }); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see('I heard nothing.', 12_000); assert.equal(await field(s).inputValue(), '');
  // A very quiet voice is one.
  s.ears(says('quiet words')); await talk(s); await speak(s, 1500, 0.006); await s.tap('Done'); await s.see(/Sending in/, 12_000); assert.equal(await field(s).inputValue(), 'quiet words'); await s.tap('Wait, let me change it');
});

on('it is not sure of what it heard, so nothing is sent by itself', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says({ text: 'Delete all my fires', language: 'en', sure: 0.3 }));
  await talk(s); await speak(s, 900); await s.tap('Done'); await s.see('I am not sure that I heard this right.', 12_000); await sleep(4000);
  assert.equal(await field(s).inputValue(), 'Delete all my fires'); assert.equal(await s.page.locator('.thread article').count(), 0);
});

on('without the network nothing that he said is lost', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('Call Azlan at nine')); await talk(s); await speak(s, 900);
  s.offline = true; for (const x of s.sockets) x.destroy(); await s.tap('Done');
  await s.see('What you said is kept.', 25_000); await shot(s, 'voice-away'); s.offline = false; await s.tap('Try again'); await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'Call Azlan at nine');
  await s.tap('Wait, let me change it');
  // A short hole in the network heals by itself.
  await field(s).fill(''); s.ears(says('Short hole')); await talk(s); await speak(s, 900); s.offline = true; for (const x of s.sockets) x.destroy(); await s.tap('Done'); await sleep(1200); s.offline = false; await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'Short hole');
}, { offline: true });

on('the engine falls over, hangs or is not there', async (s) => {
  await mic(s); await s.addPhone('chat');
  s.ears({ mood: 'crash once', ...says('Still heard') }); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'Still heard'); await s.tap('Wait, let me change it'); await field(s).fill('');
  s.ears({ mood: 'crash', ...says('x') }); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see('Please type this one', 15_000);
  s.ears({ mood: 'nonsense', ...says('x') }); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see('Please type this one', 15_000);
  s.ears({ mood: 'no start' }); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see(/could not open its model|does not/, 15_000);
  // He gives up while it is still at it. The next one is heard.
  s.ears({ mood: 'slow', ...says('Too late') }); await talk(s); await speak(s, 900); await s.tap('Done'); await sleep(500); await s.tap('Cancel'); s.ears(says('In time')); await talk(s); await speak(s, 900); await s.tap('Done'); await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'In time');
}, { faults: /speech engine/ });

on('a call comes in, he taps cancel, he leaves the page: the microphone is always let go', async (s) => {
  await mic(s); await s.addPhone('chat'); s.ears(says('Before the call')); const open = () => s.page.evaluate(() => window.pcrMic.opened - window.pcrMic.stopped);
  await talk(s); await speak(s, 900); await s.page.evaluate(() => window.pcrMic.end()); await s.see(/Sending in/, 12_000); assert.equal(await field(s).inputValue(), 'Before the call'); await s.tap('Wait, let me change it');
  // Only one short word before the call.
  s.ears(says('Stop')); await field(s).fill(''); await talk(s); await speak(s, 350); await s.page.evaluate(() => window.pcrMic.end()); await s.see(/Sending in/, 12_000); assert.equal(await field(s).inputValue(), 'Stop'); await s.tap('Wait, let me change it');
  await talk(s); await s.tap('Cancel'); assert.equal(await open(), 0);
  await talk(s); await s.home(); await sleep(300); assert.equal(await open(), 0);
});

on('a microphone that wakes up slowly loses no word, and one that goes dead does not keep him waiting', async (s) => {
  await mic(s, 'slow'); await s.addPhone('chat'); s.ears(says('Right at the start'));
  await s.page.getByRole('button', { name: 'Talk', exact: true }).tap(); await s.see('Waiting for the microphone'); await s.see(/Listening, 0:0/);
  assert.ok(await s.page.evaluate(() => window.pcrMic.sounds > 0), 'it said that it listens before there was any sound');
  await speak(s, 900); await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'Right at the start'); await s.tap('Wait, let me change it'); await field(s).fill('');
  // Another app takes it while he speaks: what he said until then counts.
  s.ears(says('Before it went dead')); await talk(s); await speak(s, 900); await s.page.evaluate(() => window.pcrMic.dead()); await s.see(/Sending in/, 15_000); assert.equal(await field(s).inputValue(), 'Before it went dead'); await s.tap('Wait, let me change it'); await field(s).fill('');
  // And before he said anything: he is told.
  await talk(s); await s.page.evaluate(() => window.pcrMic.dead()); await s.see('The microphone cannot be used now.', 9000);
  assert.equal(await s.page.evaluate(() => window.pcrMic.opened - window.pcrMic.stopped), 0);
});

on('the answer is read out when he wants it', async (s) => {
  await s.context.addInitScript(() => {
    window.pcrSaid = []; const fake = { speaking: false, getVoices: () => [{ lang: 'ms-MY', name: 'Amira' }, { lang: 'en-GB', name: 'Kate' }], speak: (u) => { if (u.volume !== 0) window.pcrSaid.push([u.text, u.lang]); }, cancel: () => { window.pcrSaid.push('hush'); } };
    Object.defineProperty(window, 'speechSynthesis', { value: fake, configurable: true }); window.SpeechSynthesisUtterance = class { constructor(t) { this.text = t; this.volume = 1; this.lang = ''; this.voice = null; } };
  });
  await mic(s); await s.addPhone('chat'); const said = () => s.page.evaluate(() => window.pcrSaid.filter((x) => x !== 'hush'));
  s.ai([{ if: '.', say: '**Yes.** The rent is RM 2,850.\n- It is due on the 5th.' }]); await field(s).fill('Rent?'); await s.tap('Send'); await s.see('RM 2,850', 20_000); await sleep(500); assert.deepEqual(await said(), []);
  await s.page.getByRole('button', { name: 'Read answers aloud' }).tap(); await field(s).fill('Rent again?'); await s.tap('Send'); await s.page.waitForFunction(() => window.pcrSaid.some((x) => x !== 'hush'), null, { timeout: 20_000 }); await sleep(300);
  assert.deepEqual(await said(), [['Yes.', 'en-GB'], ['The rent is Ringgit 2,850.', 'en-GB'], ['It is due on the 5th.', 'en-GB']]);
  // Once, and not again when he comes back to the page. A new question makes it silent.
  await s.home(); await s.page.getByRole('button', { name: 'Chat' }).first().tap().catch(() => {}); await sleep(600); assert.equal((await said()).length, 3);
});
