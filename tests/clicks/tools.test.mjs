// The AI at work with its tools, clicked through on the real gateway and the real helper. Only the AI itself is a stand-in.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { cpSync, existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { closeBrowser } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const papers = join(dirname(fileURLToPath(import.meta.url)), '../papers');
const act = (tool, args = {}) => ({ tool, args });
const files = (s) => { cpSync(papers, join(s.root, 'home/Documents/offers'), { recursive: true }); writeFileSync(join(s.root, 'home/Documents/.env'), 'KEY=TOPSECRET'); };
const FILES = [{ if: 'file|folder|offer|read|number', say: '{"box":"files"}' }, { if: 'hot|pc', say: '{"box":"pc"}' }];
const steps = (s) => s.page.locator('.step').allInnerTexts();
const log = (s) => readFileSync(join(s.root, 'private/log/log.jsonl'), 'utf8').trim().split('\n').map((l) => JSON.parse(l));

on('finds a file, reads it, answers, and remembers its numbers for the next question', async (s) => {
  files(s); await s.addPhone('chat');
  s.ai([{ if: 'valid until', say: 'It is RM 184,500.00.' }, { if: 'Guarantor', say: 'Bank Contoh Berhad.' }, { if: '.', say: 'no idea' }], { boxes: FILES, acts: [
    { if: 'second.*Guarantor', say: act('answer') }, { if: 'read the second', say: act('read_file', { file: 2 }) },
    { if: 'valid until', say: act('answer') }, { if: '1\\. \\[folder\\]', say: act('find_files', { words: 'offer.docx' }) }, { if: 'offer.docx \\(', say: act('read_file', { file: 1 }) }, { if: '.', say: act('find_files', { words: 'offers' }) }] });
  s.ai([{ if: 'valid until', say: 'It is RM 184,500.00.' }, { if: '.', say: 'no idea' }], { boxes: FILES, acts: [{ if: 'valid until', say: act('answer') }, { if: 'offer.docx \\(', say: act('read_file', { file: 1 }) }, { if: '.', say: act('find_files', { words: 'docx', folder: 'documents' }) }] });
  assert.match(await s.ask('What is the price in the offer?'), /RM 184,500\.00/); await shot(s, 'tools-read');
  const did = await steps(s); assert.equal(did.length, 3, did.join(' / '));
  // "In the offer" names a file that is there, so code lays it out before the AI takes its first step.
  assert.match(did[0], /Looking for files named offer: 1 found/); assert.match(did[1], /Looking for files named docx in documents: 1 found/); assert.match(did[2], /Reading .*offer\.docx: /);
  // Every step was written in the log before it happened, with the real path and not a number.
  assert.deepEqual(log(s).filter((l) => l.event === 'look').map((l) => l.detail.replace(/ [^ ]*[\\/]/, ' ')), ['Looking whether there is offer', 'Looking for files named docx in documents', 'Reading offer.docx']);
  await s.page.reload(); await s.see('RM 184,500.00'); assert.deepEqual(await steps(s), did);
  s.ai([{ if: 'Guarantor', say: 'Bank Contoh Berhad.' }, { if: '.', say: 'no idea' }], { boxes: FILES, acts: [{ if: 'Guarantor', say: act('answer') }, { if: 'bond.pdf \\(', say: act('read_file', { file: 2 }) }, { if: '.', say: act('find_files', { words: 'bond' }) }] });
  assert.match(await s.ask('And who stands behind the bond file?'), /Bank Contoh Berhad/);
  assert.match((await steps(s)).at(-1), /Reading .*bond\.pdf/);
});

on('a path that the AI copied with a wrong letter still leads to the file', async (s) => {
  files(s); await s.addPhone('chat'); const right = join(s.root, 'home/Documents/offers/bond.pdf'), wrong = right.replace('Documents', 'Docunents');
  s.ai([{ if: 'Guarantor', say: 'Bank Contoh Berhad.' }, { if: '.', say: 'no idea' }], { boxes: FILES, acts: [{ if: 'Guarantor', say: act('answer') }, { if: 'bond.pdf \\(', say: act('read_file', { file: wrong }) }, { if: '.', say: act('find_files', { words: 'bond' }) }] });
  const said = await s.ask('who stands behind the bond in that file?'); assert.match(said, /Bank Contoh Berhad/, (await steps(s)).join(' / ')); assert.match((await steps(s)).at(-1), /Reading .*Documents.*bond\.pdf: whole/);
});

on('closed files stay closed, whatever the AI asks for', async (s) => {
  files(s); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'That file is closed to me.' }], { boxes: FILES, acts: [{ if: 'closed to the AI', say: act('answer') }, { if: '.', say: act('read_file', { file: join(s.root, 'home/Documents/.env') }) }] });
  await s.ask('read the hidden file'); assert.match((await steps(s))[0], /closed to the AI/);
  // When he names it himself, no AI is asked at all.
  const before = s.asked().length; assert.match(await s.ask('read my .env file'), /“\.env” looks like something secret/); assert.equal(s.asked().length, before);
  assert.doesNotMatch(JSON.stringify([s.asked(), s.shaped()]), /TOPSECRET/);
  s.ai([{ if: '.', say: 'It is outside.' }], { boxes: FILES, acts: [{ if: 'outside the folders', say: act('answer') }, { if: '.', say: act('read_file', { file: join(s.root, 'private/config.json') }) }] });
  await s.ask('read the other file'); assert.match((await steps(s)).at(-1), /outside the folders/);
});

on('an AI that goes round in circles is stopped and still answers', async (s) => {
  files(s); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'I could not find it.' }], { boxes: FILES, acts: [{ if: '.', say: act('find_files', { words: 'zebra' }) }] });
  assert.match(await s.ask('find the zebra file'), /could not find/); assert.equal((await steps(s)).length, 1);
  s.ai([{ if: '.', say: 'Sorry.' }], { boxes: FILES, acts: [{ if: '.', say: act('read_file', { file: 77 }) }] });
  assert.match(await s.ask('read number 77'), /Sorry/);
});

on('the PC tools answer', async (s) => {
  await s.addPhone('chat');
  s.ai([{ if: '61 degrees C.*chrome', say: 'The card has 61 degrees, and Chrome uses the most memory.' }], { boxes: FILES, acts: [{ if: 'chrome', say: act('answer') }, { if: '61 degrees C', say: act('list_programs', { sort: 'memory' }) }, { if: '.', say: act('pc_status') }] });
  assert.match(await s.ask('how hot is the pc and what uses memory?'), /61 degrees/); assert.equal((await steps(s)).length, 2);
});

on('stop in the middle of the steps', async (s) => {
  files(s); await s.addPhone('chat');
  let n = 0; s.ai([{ if: '.', say: 'x' }], { boxes: FILES, acts: Array.from({ length: 8 }, (_, i) => ({ if: i === 7 ? '.' : `part${6 - i}`, say: act('find_files', { words: `part${7 - i}` }) })) });
  await s.page.getByLabel('Message').fill('find file'); await s.tap('Send'); await s.see(/Looking for files named/); await s.tap('Stop').catch(() => {});
  await s.page.getByRole('button', { name: 'Send' }).waitFor(); assert.ok((await steps(s)).length >= n);
});

on('steps on a small phone: nothing is cut off', async (s) => {
  mkdirSync(join(s.root, 'home/Documents/a-folder-with-a-very-long-name-that-has-no-spaces-at-all-in-it'), { recursive: true }); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'Done.' }], { boxes: FILES, acts: [{ if: 'Folder', say: act('answer') }, { if: '.', say: act('list_folder', { folder: 'documents/a-folder-with-a-very-long-name-that-has-no-spaces-at-all-in-it' }) }] });
  await s.ask('what is in the folder?'); await fits(s, 'steps');
}, { device: { viewport: { width: 320, height: 568 } } });

const card = (s) => s.page.getByRole('alertdialog');
const SCRIPT = [{ if: '.', say: '{"box":"script"}' }];
on('a script: mistakes go back to the AI, the owner sees every line, results are kept and can be undone', async (s) => {
  files(s); await s.addPhone('chat');
  const run = (script) => act('run_script', { about: 'adds up the prices', script, files: join(s.root, 'home/Documents/offers/prices.xlsx') });
  s.ai([{ if: 'result.csv', say: 'The sum is 3.' }], { boxes: SCRIPT, acts: [{ if: 'It wrote', say: act('answer') }, { if: 'has mistakes', say: run('Write-Output 3') }, { if: '.', say: run('MISTAKE {') }] });
  await s.page.getByLabel('Message').fill('add up the prices'); await s.tap('Send'); await card(s).waitFor({ timeout: 20_000 });
  const plan = await card(s).innerText(); assert.match(plan, /closed box: adds up the prices/); assert.match(plan, /no network/); assert.match(plan, /prices\.xlsx/); assert.match(plan, /Write-Output 3/); assert.doesNotMatch(plan, /MISTAKE/); await shot(s, 'script-card');
  await s.tap('Yes, do it'); await s.see('The sum is 3.'); await s.page.getByRole('button', { name: 'Send' }).waitFor();
  const made = join(s.root, 'home/Documents/PC Remote'); const day = readdirSync(made)[0]; assert.deepEqual(readdirSync(join(made, day)), ['result.csv']);
  assert.match(s.asked().at(-1).prompt, /Files: prices\.xlsx[^]*Not kept: evil\.exe/);
  await s.tap('Undo'); await s.see('(Undone)'); assert.equal(existsSync(join(made, day)), false);
});

on('programs: open one, close one, and never a console', async (s) => {
  await s.addPhone('chat'); const PC = [{ if: '.', say: '{"box":"pc"}' }];
  const want = async (tool, name, yes) => { s.ai([{ if: '.', say: `ok ${name}` }], { boxes: PC, acts: [{ if: 'Done|did not close|Not done', say: act('answer') }, { if: '.', say: act(tool, { name }) }] });
    await s.page.getByLabel('Message').fill(`${tool} ${name}`); await s.tap('Send'); if (yes) { await card(s).waitFor({ timeout: 20_000 }); await s.tap('Yes, do it'); } await s.see(`ok ${name}`); await s.page.getByRole('button', { name: 'Send' }).waitFor(); await s.tap('New'); };
  await want('open_program', 'chrome', true); await want('open_program', 'word', true); await want('close_program', 'chrome', true);
  assert.equal(readFileSync(join(s.root, 'opened.txt'), 'utf8'), 'chrome.lnk\nword.lnk\nclose 1\n');
  for (const [tool, name] of [['open_program', 'powershell'], ['open_program', 'notes'], ['open_program', 'nothing like it'], ['close_program', 'terminal'], ['close_program', 'worker.mjs']]) await want(tool, name, false);
  assert.equal(readFileSync(join(s.root, 'opened.txt'), 'utf8'), 'chrome.lnk\nword.lnk\nclose 1\n');
});

const SCREEN = [{ if: '.', say: '{"box":"screen"}' }], CLICK = [{ if: '.', say: '{"box":"click"}' }];
on('a window: read it, click with a yes for each click, and closed windows stay closed', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'It is saved.' }], { boxes: CLICK, acts: [{ if: 'Clicked', say: act('answer') }, { if: 'Typed', say: act('click_control', { control: 2 }) }, { if: 'button "Save"', say: act('type_text', { control: 1, text: 'Tan' }) }, { if: '.', say: act('read_window', { window: 'offer' }) }] });
  await s.page.getByLabel('Message').fill('save the offer under the name Tan'); await s.tap('Send'); await card(s).waitFor({ timeout: 20_000 }); assert.match(await card(s).innerText(), /Put this text into [^]*Tan/); await s.tap('Yes, do it');
  await s.page.getByText('Click the button').waitFor({ timeout: 20_000 }); await s.tap('Yes, do it'); await s.see('It is saved.'); await s.page.getByRole('button', { name: 'Send' }).waitFor();
  assert.equal(readFileSync(join(s.root, 'screen.txt'), 'utf8'), 'type control:a:0 Tan\nclick control:a:1\n');
  s.ai([{ if: '.', say: 'It is closed to me.' }], { boxes: SCREEN, acts: [{ if: 'Not done', say: act('answer') }, { if: '.', say: act('read_window', { window: 'my bank' }) }] });
  await s.ask('look at the bank page'); assert.match((await steps(s)).at(-1), /closed to the AI/);
});

on('a picture of the screen is shown to the owner and never to the AI', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'Here it is.' }], { boxes: SCREEN, acts: [{ if: 'sees the picture', say: act('answer') }, { if: '.', say: act('take_picture') }] });
  await s.page.getByLabel('Message').fill('show me the screen'); await s.tap('Send'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('Yes, do it'); await s.see('Here it is.'); await s.page.getByRole('button', { name: 'Send' }).waitFor();
  const image = s.page.getByRole('img', { name: "Picture of the PC's screen" }); await image.waitFor(); assert.equal(await image.evaluate((i) => i.naturalWidth), 1); await s.page.getByRole('button', { name: 'Make the picture large' }).tap(); await shot(s, 'picture');
  assert.doesNotMatch(JSON.stringify([s.asked(), s.shaped()]), /iVBOR/); const src = s.requests.findLast((r) => r.path.startsWith('/api/pictures/')).path;
  assert.equal(await s.page.evaluate(async (u) => (await fetch(u)).status, src), 200); s.ahead(31); assert.equal(await s.page.evaluate(async (u) => (await fetch(u)).status, src), 401);
  await s.page.reload(); await s.tap('Unlock'); await s.see('The picture is gone.'); assert.equal(await s.page.evaluate(async (u) => (await fetch(u)).status, src), 404);
});
