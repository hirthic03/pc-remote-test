// Lets a page hear a real recording instead of a microphone. Everything after the microphone is the app's own: the cutting, the way to the PC, the engine, the words in the field.
import { readFileSync } from 'node:fs';

export async function recording(page, wav) {
  await page.evaluate(async (b64) => {
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    window.pcrTape = { bytes, opened: 0, over: false };
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: async () => {
      window.pcrTape.opened++; window.pcrTape.over = false;
      const audio = new AudioContext(), out = audio.createMediaStreamDestination(), tape = audio.createBufferSource(), room = audio.createBufferSource(), low = audio.createGain();
      tape.buffer = await audio.decodeAudioData(window.pcrTape.bytes.slice().buffer);
      const hiss = audio.createBuffer(1, audio.sampleRate, audio.sampleRate), d = hiss.getChannelData(0); for (let i = 0; i < d.length; i++) d[i] = Math.random() * 2 - 1;
      room.buffer = hiss; room.loop = true; low.gain.value = 0.0004; room.connect(low); low.connect(out); room.start();
      tape.connect(out); tape.onended = () => { window.pcrTape.over = true; }; await audio.resume(); tape.start(audio.currentTime + 0.6);
      return out.stream;
    } } });
  }, readFileSync(wav).toString('base64'));
}
