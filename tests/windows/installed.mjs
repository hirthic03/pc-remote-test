// Clicks through the app that was really installed on this Windows machine: the real service, the real helper, the real files.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync, readdirSync } from 'node:fs';
import { createServer } from 'node:http';
import assert from 'node:assert/strict';
import { Stage, HOST, closeBrowser, sleep } from '../clicks/stage.mjs';
import { failed, live, lock, part } from './live.mjs';
import { recording } from '../voice/mic.mjs';

const [, , step, heartbeat] = process.argv;
const exe = 'C:\\Program Files\\PcRemote\\gateway\\PcRemote.Gateway.exe';
const atPc = (verb) => { const r = spawnSync(exe, [verb], { encoding: 'utf8' }); if (r.status !== 0) throw new Error(`${verb}: ${r.stdout}${r.stderr}`); return r.stdout.trim(); };
// PowerShell 7 started this. Its own folder of modules must not reach Windows PowerShell, which then cannot load its own.
const plain = Object.fromEntries(Object.entries(process.env).filter(([k]) => k.toLowerCase() !== 'psmodulepath'));
const ps = (line) => { const r = spawnSync('powershell.exe', ['-NoProfile', '-Command', line], { encoding: 'utf8', env: plain, timeout: 180_000 }); if (r.status !== 0) throw new Error(r.stdout + r.stderr); return r.stdout.trim(); };
let n = 0, note = 'working';
const beat = () => writeFileSync(heartbeat, JSON.stringify({ time: new Date().toISOString(), note, current: { id: 'exam-on-the-test-machine', model: 'qwen3.5:9b', done: n++, total: 600 }, gpu_temp_c: 61 }));

const s = await Stage.start({ installedPort: 47817 });
const timer = setInterval(beat, 1000); beat();
try {
  await s.open(); await s.title('Add this phone');
  await s.page.getByLabel('Setup code').fill(step); await s.tap('Add this phone'); await s.home();
  await s.see(/^Live, /); await s.see('Processor'); await s.see('Disk C:'); await s.see(/GB free of/); await s.see('No NVIDIA tool was found.');
  await s.home(); await s.page.getByText('exam-on-the-test-machine').waitFor({ timeout: 90_000 }); await s.see('Working'); await s.see(/\d+ of 600/);
  console.log((await s.page.locator('.status').innerText()).replaceAll('\n', ' | '));
  const first = Number((await s.page.getByText(/of 600/).innerText()).split(' ')[0]);
  for (let i = 0; i < 40 && Number((await s.page.getByText(/of 600/).innerText()).split(' ')[0]) === first; i++) await sleep(1000);
  assert.ok(Number((await s.page.getByText(/of 600/).innerText()).split(' ')[0]) > first, 'the worker progress moves');
  await s.page.screenshot({ path: 'out/installed.png', fullPage: true });
  await s.see(/whole, \d+ lines/); await s.page.locator('summary').filter({ hasText: /^Log/ }).tap(); await s.see('iPhone, 100.101.102.103 and fd7a:115c:a1e0::9');
  // The phone's second address is known too.
  s.from = 'fd7a:115c:a1e0::9'; await s.page.reload(); await s.home(); s.from = '100.101.102.103';
  assert.equal(await s.knock('100.64.0.5'), 404);

  // The AI: the real server program with the repaired model file, under its own account. Its weights are random, so only the way there and back counts.
  await s.tap('Chat'); await s.title('Chat');
  // Random words can ask for anything, a picture of the screen for example. Every card gets a no, and nothing may be changed.
  const no = setInterval(() => { s.page.getByRole('button', { name: 'No', exact: true }).tap({ timeout: 900 }).catch(() => {}); }, 1500);
  const said = [await s.ask('hello', 120_000), await s.ask('and again', 120_000)]; console.log(`the tiny AI said ${said.map((t) => t.length).join(' and ')} letters`);
  assert.equal(said.length, 2);
  // A message about a fault is no answer. Until 23 December it passed as one here.
  const FAULT = /cannot start|not running|stopped in the middle|went wrong|reported a fault|refused the question|got lost|did not (answer|get ready|run)/; assert.doesNotMatch(said.join(), FAULT);
  const owner = ps("Get-CimInstance Win32_Process -Filter \"Name='llama-server.exe'\" | ForEach-Object { (Invoke-CimMethod -InputObject $_ -MethodName GetOwner).User + ' ' + ((Get-NetTCPConnection -State Listen -OwningProcess $_.ProcessId).LocalAddress -join ',') }");
  assert.equal(owner, 'PcRemoteBrain 127.0.0.1');
  ps('Restart-Service PcRemoteBrain'); assert.equal(ps("@(Get-Process llama-server -ErrorAction SilentlyContinue).Count"), '0', 'an AI server was left behind');
  assert.doesNotMatch(await s.ask('after a restart', 120_000), FAULT);
  clearInterval(no); assert.equal(await s.page.getByRole('button', { name: 'Undo', exact: true }).count(), 0, 'random words changed something');
  await s.home(); await s.see('qwen3.5:4b. Awake.'); await s.see('qwen3.5:9b. Asleep');

  // The same way with an AI that says what this test tells it to, so that it really uses its tools on this machine's real files.
  spawnSync('powershell.exe', ['-NoProfile', '-Command', 'Copy-Item tests\\Stage\\bin\\Release\\net10.0 C:\\pcr-stand-in -Recurse -Force']);
  const settings = 'C:\\ProgramData\\PcRemote\\brain\\brain.json', before = readFileSync(settings, 'utf8');
  const act = (tool, args = {}) => ({ tool, args });
  writeFileSync('C:\\pcr-stand-in\\model.json', JSON.stringify({ boxes: [{ if: '.', say: '{"box":"files"}' }], rules: [{ if: '92,250', say: 'The bond is RM 92,250.00.' }, { if: '.', say: 'not found' }],
    acts: [{ if: '92,250', say: act('answer') }, { if: 'bond\\.pdf \\(', say: act('read_file', { file: 1 }) }, { if: '.', say: act('find_files', { words: 'bond' }) }] }));
  writeFileSync(settings, JSON.stringify({ small: { name: 'stand-in', exe: 'C:\\pcr-stand-in\\PcRemote.Stage.exe', model: 'C:\\pcr-stand-in\\model.json' } }));
  ps('icacls C:\\pcr-stand-in /grant "NT SERVICE\\PcRemoteBrain:(OI)(CI)M" /T /Q; Restart-Service PcRemoteBrain');
  await s.tap('Chat'); await s.see('after a restart'); await s.tap('New'); assert.match(await s.ask('How much is the bond?', 120_000), /RM 92,250\.00/);
  const did = await s.page.locator('.step').allInnerTexts(); console.log(did.join(' / ')); assert.equal(did.length, 2);
  // The big model, asked by the real service through the address that Atomic Chat uses. First the Night worker is busy, so it waits, and then it reads the real PDF once more.
  const atomic = createServer((q, r) => s.think(q, r)); await new Promise((r) => atomic.listen(1337, '127.0.0.1', r));
  s.loadDeep([{ if: 'RM 92,250', thought: 'The bond is high.', say: 'Ask for less than RM 92,250.00 first.' }, { if: '.', say: 'It got no lines.' }]);
  await s.ask('Should we accept the bond?', 120_000); await sleep(4000); assert.equal(s.deep.asked.length, 0, 'it began although the worker was busy');
  await s.tap('Think harder'); await s.see('The Night worker is using the graphics card.'); assert.equal(s.deep.asked.length, 0);
  note = 'stopped by its owner'; await s.page.locator('.thread article.thought').waitFor({ timeout: 60_000 }); note = 'working';
  const deep = await s.page.locator('.thread article.thought').innerText(); console.log(deep.replaceAll('\n', ' | ')); assert.match(deep, /^Ask for less than RM 92,250\.00 first\./); assert.match(deep, /From: bond\.pdf/);
  atomic.close(); atomic.closeAllConnections();
  // A change: the card, the yes, the file on the disk, and back again.
  writeFileSync('C:\\pcr-stand-in\\model.json', JSON.stringify({ boxes: [{ if: '.', say: '{"box":"change"}' }], rules: [{ if: '.', say: 'It is written.' }],
    acts: [{ if: 'Done:', say: act('answer') }, { if: '.', say: act('write_file', { file: 'documents/from the phone/letter.docx', text: '# Hello\nfrom the phone' }) }] }));
  const letter = `${process.env.USERPROFILE}\\Documents\\from the phone\\letter.docx`;
  // With the switch that makes it ask before everything, so that the card can be seen.
  await s.home(); await s.tap('Ask me before every change'); await s.see('It asks before every change.'); await s.tap('Chat');
  await s.page.getByLabel('Message').fill('write a letter'); await s.tap('Send'); await s.page.getByRole('alertdialog').waitFor({ timeout: 60_000 }); assert.equal(existsSync(letter), false);
  await s.tap('Yes, do it'); await s.see('It is written.'); await s.page.getByRole('button', { name: 'Send' }).waitFor(); assert.equal(existsSync(letter), true);
  await s.tap('Undo'); await s.see('(Undone)'); assert.equal(existsSync(letter), false);

  const model = (box, say, acts) => writeFileSync('C:\\pcr-stand-in\\model.json', JSON.stringify({ boxes: [{ if: '.', say: JSON.stringify({ box }) }], rules: [{ if: '.', say }], acts }));
  const card = s.page.getByRole('alertdialog'), last = async () => (await s.page.locator('.step p').allInnerTexts()).at(-1);
  const wish = async (text, yes = 'Yes, do it') => { await s.page.getByLabel('Message').fill(text); await s.tap('Send'); await card.waitFor({ timeout: 60_000 }); const t = await card.innerText(); await sleep(600); if (yes) await s.tap(yes); return t; };
  const idle = () => s.page.getByRole('button', { name: 'Send' }).waitFor({ timeout: 90_000 });

  // A script in the closed box, on the installed program: it works with a copy of a file, and what it made lands in the folder.
  model('script', 'It is added up.', [{ if: 'Done:|ended|wrote', say: act('answer') }, { if: '.', say: act('run_script', { about: 'adds up the sums', script: "$rows = Import-Csv .\\in\\sums.csv\n'Total ' + ($rows | Measure-Object RM -Sum).Sum\n$rows | Sort-Object { [int]$_.RM } | Export-Csv .\\out\\sorted.csv -NoTypeInformation", files: `${process.env.USERPROFILE}\\Documents\\sums.csv` }) }]);
  writeFileSync(`${process.env.USERPROFILE}\\Documents\\sums.csv`, 'What,RM\nrent,2400\ninternet,189\n');
  console.log((await wish('add up my sums')).replaceAll('\n', ' | ')); await s.see('It is added up.'); await idle(); console.log(await last());
  const results = `${process.env.USERPROFILE}\\Documents\\PC Remote`; assert.match(readFileSync(`${results}\\${readdirSync(results)[0]}\\sorted.csv`, 'utf8'), /internet[^]*rent/);
  // Made into a button, and used without the AI.
  await s.page.getByRole('button', { name: 'Make a button' }).last().tap(); await s.page.getByLabel('Name of the button').fill('Sort the sums'); await s.page.getByRole('button', { name: 'Save', exact: true }).tap(); await idle();

  // Administrator commands: off, then allowed at the PC, then signed. Only Windows itself carries them out.
  const proof = 'C:\\Windows\\pcr-admin.txt';
  model('admin', 'That is done.', [{ if: 'Done|Not done|It wrote', say: act('answer') }, { if: '.', say: act('admin_command', { about: 'writes down who runs it', script: `Get-Process -Id $PID -IncludeUserName | Select-Object -ExpandProperty UserName | Set-Content -LiteralPath ${proof}` }) }]);
  await s.ask('write the proof', 60_000); assert.match(await last(), /Allow admin/); assert.equal(existsSync(proof), false);
  console.log(atPc('allow-admin'));
  const shown = await wish('write the proof', null); console.log(shown.replaceAll('\n', ' | ')); assert.match(shown, /pcr-admin\.txt/); await s.see(/must show the same/); await sleep(1000); assert.equal(existsSync(proof), false);
  await s.tap('Yes, sign it'); await s.see('That is done.'); await idle(); assert.match(readFileSync(proof, 'utf8'), /NT AUTHORITY\\SYSTEM/); console.log(await last());
  model('admin', 'That is done.', [{ if: 'Done|Not done|It did not', say: act('answer') }, { if: '.', say: act('service', { name: 'Spooler', do: 'restart' }) }]);
  const spooler = () => ps("(Get-CimInstance Win32_Service -Filter \"Name='Spooler'\").ProcessId"); ps('Set-Service Spooler -StartupType Manual; Start-Service Spooler'); const old = spooler();
  await wish('restart the printer service', null); await s.see(/must show the same/); await s.tap('Yes, sign it'); await s.see('That is done.'); await idle(); assert.notEqual(spooler(), old); console.log(await last());
  // Its own services, the Night work and the protection of Windows are not touched, not even with a signature.
  model('admin', 'I did not.', [{ if: 'Not done', say: act('answer') }, { if: '.', say: act('service', { name: 'PcRemoteGateway', do: 'stop' }) }]); await s.ask('stop the gateway', 60_000); console.log(await last()); assert.match(await last(), /only be changed at the PC/);
  assert.match(atPc('deny-admin'), /off|cannot|No phone/i);

  const icon = (n) => ps(`Add-Type -Namespace W -Name U -MemberDefinition '[DllImport(\"user32.dll\", CharSet = CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t); [DllImport(\"user32.dll\")] public static extern bool PostMessage(System.IntPtr w, uint m, System.IntPtr a, System.IntPtr b);'; $w = [W.U]::FindWindow('PcRemote.Tray', [NullString]::Value); if ($w -eq [IntPtr]0) { throw 'The icon has no window.' }; [W.U]::PostMessage($w, 0x111, [IntPtr]${n}, [IntPtr]0)`);
  // The whole PC on the phone: its screen, mouse, keyboard and files.
  const seen = await live(s, { ps, atPc }); await part('lock, sign in again, and stop at the icon', () => lock(s, { ps, icon, ...seen }), seen.save); assert.deepEqual(failed, [], 'every part of the live screen'); atPc('deny-admin'); await s.tap('Chat');

  // The windows of this machine, by the installed helper: a real program, opened, read, typed into, and shown as a picture.
  model('screen', 'Here is the picture.', [{ if: 'sees the picture', say: act('answer') }, { if: '.', say: act('take_picture') }]);
  await wish('show me the screen'); await s.see('Here is the picture.'); await idle();
  const image = s.page.getByRole('img', { name: "Picture of the PC's screen" }).last(); await image.waitFor(); const wide = await image.evaluate((i) => i.naturalWidth); console.log(`the picture is ${wide} points wide`); assert.ok(wide >= 500);

  // The icon near the clock: stop, and work again.
  model('files', 'It is stopped.', [{ if: 'Not done|entries|items', say: act('answer') }, { if: '.', say: act('list_folder', { folder: 'documents' }) }]);
  assert.equal(icon(1), 'True'); await sleep(3000); await s.ask('look into my documents', 60_000); assert.match(await last(), /You have stopped the AI at the PC/);
  assert.equal(icon(1), 'True'); for (let i = 0; i < 20; i++) { await sleep(1000); await s.ask('look again', 60_000); if (!/stopped|not running/.test(await last())) break; } console.log(await last()); assert.match(await last(), /items|entries/);
  writeFileSync(settings, before); ps('Restart-Service PcRemoteBrain'); await s.home();

  await s.tap('Lock'); await s.title('PC Remote'); await s.tap('Unlock'); await s.home();
  console.log('killing the gateway to see Windows start it again');
  ps("Stop-Process -Id (Get-CimInstance Win32_Service -Filter \"Name='PcRemoteGateway'\").ProcessId -Force");
  await s.see('this app is not running there'); await s.title('PC Remote', 40_000); await s.tap('Unlock'); await s.home();

  await s.tap('Close the door'); await s.tap('Yes, close it'); await s.title('The door is closed'); await s.ready(); await s.page.reload(); await s.title('The PC refused this phone');
  ps('Restart-Service PcRemoteGateway'); await sleep(1500);
  await s.tap('Try again'); await s.title('The PC refused this phone');
  assert.equal(atPc('open-door'), 'The door is open again.'); await s.tap('Try again'); await s.title('PC Remote'); await s.tap('Unlock'); await s.home(); await s.see(/whole, \d+ lines/);

  // Another installation over this one keeps the phone. This time the ears are there: a very small model of the same kind, laid where a finished download lies.
  ps("Copy-Item tests\\real\\tiny-ears.bin C:\\ProgramData\\PcRemote\\brain\\ears.bin -Force");
  const r = spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'out\\to-pc\\files\\setup\\install.ps1', '-Quiet', '-Tailscale', process.env.FAKE_TAILSCALE, '-Heartbeat', heartbeat, '-Models', 'tests\\real\\tiny-store', '-AnyAnswer'], { encoding: 'utf8' });
  assert.equal(r.status, 0, r.stdout + r.stderr); assert.match(r.stdout, /Your phone from before still works/);
  console.log(r.stdout.split('\n').filter((l) => /spoken sentence|ears|voice|listen/i.test(l)).join('\n')); assert.match(r.stdout, /understood a spoken sentence/);
  await s.title('PC Remote', 40_000); await s.tap('Unlock'); await s.home(); await s.see(/whole, \d+ lines/); await s.page.getByText('Working').waitFor({ timeout: 90_000 });

  // Windows speaks, the phone hears it, and the installed service writes it down under its own account.
  ps("Add-Type -AssemblyName System.Speech; $v = New-Object Speech.Synthesis.SpeechSynthesizer; $v.SetOutputToWaveFile((Join-Path (Get-Location) 'out\\spoken.wav')); $v.Speak('Please copy the report from Monday to my desktop.'); $v.Dispose()");
  await s.tap('Chat'); await s.title('Chat'); await recording(s.page, 'out/spoken.wav'); await s.page.getByRole('button', { name: 'Talk', exact: true }).tap(); await s.see(/Listening, 0:0/);
  await s.see(/Sending in|I am not sure/, 120_000); const words = await s.page.getByLabel('Message', { exact: true }).inputValue(); console.log(`the phone wrote: ${words}`); assert.match(words, /report.*Monday.*desktop/i);
  await s.page.getByLabel('Message', { exact: true }).fill(''); await s.home();
  assert.equal(ps("(Get-CimInstance Win32_Process -Filter \"Name='PcRemote.Gateway.exe'\" | Where-Object { $_.CommandLine -match ' ears ' } | ForEach-Object { (Invoke-CimMethod -InputObject $_ -MethodName GetOwner).User })"), 'PcRemoteBrain');

  atPc('forget-phone'); await s.title('The PC refused this phone');
  assert.deepEqual(s.faults, []); assert.deepEqual(s.otherHosts, []);
  console.log('installed app: every step passed');
} catch (e) { await s.page.screenshot({ path: 'out/FAILED-installed.png' }).catch(() => {}); console.error(e); process.exitCode = 1; }
finally { clearInterval(timer); await s.stop(); await closeBrowser(); }
// A timer that a failed step left behind must not keep this running until the machine is taken away.
process.exit();
