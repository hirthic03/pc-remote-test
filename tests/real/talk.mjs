// The whole chain with the real AI: page, gateway, supervisor, real llama-server, real model. Usage: node talk.mjs <llama-server> <model.gguf> [question...]
import { Stage, closeBrowser, sleep } from '../clicks/stage.mjs';
const [exe, model, ...own] = process.argv.slice(2);
const questions = own.length ? own : ['What is 17 + 25? Only the number.', 'What day is it today?', 'Boleh terangkan apa itu cagaran tender dalam dua ayat?', 'விலைப்புள்ளி என்றால் என்ன? ஒரு வரியில் சொல்.',
  'Read the file C:\\Users\\O_Q\\Documents\\price.xlsx and tell me the total.', 'My name is Omar and my favourite number is 731.', 'What is my favourite number?'];
const s = await Stage.start({ brain: { small: { name: 'qwen3.5:4b', exe, model, context: 16384, threads: 2 } } });
try {
  await s.addPhone('chat');
  for (let i = 0; ; i++) { await sleep(1000); const st = await s.page.evaluate(async () => (await fetch('/api/brain')).json()); if (st.small.state === 'Ready') { console.log(`ready after ${i + 1} s`); break; } if (i > 120) throw new Error(JSON.stringify(st)); }
  for (const q of questions) {
    const t = Date.now(); await s.page.getByLabel('Message').fill(q); await s.tap('Send');
    await s.page.locator('article.ai[aria-busy=true] p:not([role=status]), article.ai[aria-busy=true] li').first().waitFor({ timeout: 180_000 }).catch(() => {}); const first = Date.now() - t;
    await s.page.getByRole('button', { name: 'Send' }).waitFor({ timeout: 400_000 });
    console.log(`\n> ${q}\n[first word ${(first / 1000).toFixed(1)} s, whole ${((Date.now() - t) / 1000).toFixed(1)} s]\n${await s.page.locator('.thread article').last().innerText()}`);
  }
} catch (e) { console.log(e.message, s.said.slice(-2000)); process.exitCode = 1; }
finally { await s.stop(); await closeBrowser(); }
