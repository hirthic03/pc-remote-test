// From a real recording to the words in the field, with the real speech engine and its real models: node tests/voice/real.mjs <folder of models> <language> <wav> [<wav> ...]
// The app sends by itself what it is sure of, so this test looks at what it wrote before that.
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Stage, closeBrowser, sleep } from '../clicks/stage.mjs';
import { recording } from './mic.mjs';

const [, , models, language, ...wavs] = process.argv, here = dirname(fileURLToPath(import.meta.url));
const dll = join(here, '../../src/Gateway/bin/Debug/net10.0/PcRemote.Gateway.dll');
const s = await Stage.start({ real: { model: join(models, 'ggml-large-v3-turbo-q5_0.bin'), guess: join(models, 'ggml-base-q5_1.bin'), tamil: join(models, 'ggml-tamil-small-q5_1.bin'), threads: 2, exe: 'dotnet', args: [dll, 'ears'] } });
try {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'All right.' }]);
  s.page.on('response', async (r) => { if (/\/api\/ears\/(?!wake)/.test(r.url())) console.log(`   piece of ${(r.request().postDataBuffer()?.length / 32000).toFixed(1)} s: ${(await r.text()).slice(0, 400)}`); });
  for (const wav of wavs) {
    await recording(s.page, wav); const began = Date.now();
    await s.tap('Talk'); const pick = s.page.getByLabel('I speak'); await pick.waitFor(); await pick.selectOption(language);
    let words = '';
    for (;;) {
      await sleep(250); const v = await s.page.getByLabel('Message', { exact: true }).inputValue().catch(() => ''); if (v) words = v;
      const seen = await s.page.locator('main').innerText().catch(() => ''); if (/Sending in|I am not sure|not sure/.test(seen) || /I heard nothing|did not|cannot/.test(seen.split('Chats').at(-1).slice(-400)) || Date.now() - began > 400_000) { console.log('   shown: ' + seen.split('\n').filter((l) => /Sending|sure|heard|did not|cannot/.test(l)).join(' | ')); break; }
    }
    console.log(`${wav.split('/').at(-1)} after ${((Date.now() - began) / 1000).toFixed(0)} s: ${words}`);
    const wait = s.page.getByRole('button', { name: 'Wait, let me change it' }); if (await wait.count()) await wait.tap(); await s.page.getByLabel('Message', { exact: true }).fill(''); await sleep(500);
  }
} finally { await s.stop(); await closeBrowser(); }
process.exit();
