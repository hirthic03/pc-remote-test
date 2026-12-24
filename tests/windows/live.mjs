// The live screen and the files on real Windows: the real administrator helper starts it in the session at the screen, with the rights of Windows. What arrives is read in a real window.
import assert from 'node:assert/strict';
import { createHash, randomBytes } from 'node:crypto';
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { sleep } from '../clicks/stage.mjs';
import { fingers, glass, near, pixel, tapAt, tool, until } from '../clicks/touch.mjs';
const OUT = 'C:\\pcr-window.txt';
const sum = (b) => createHash('sha256').update(b).digest('hex');
const did = () => existsSync(OUT) ? readFileSync(OUT, 'utf8').split('\n').filter(Boolean) : [];

export async function live(s, { ps, atPc }) {
  console.log(ps('query session; exit 0')); console.log(ps("(Get-ItemProperty HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System | Select-Object EnableLUA, ConsentPromptBehaviorAdmin, PromptOnSecureDesktop | Out-String).Trim()"));
  const window = spawn('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'tests\\windows\\window.ps1', '-Out', OUT], { stdio: 'inherit' }); await until('the test window', () => did().includes('ready'), 40_000);
  // Without "Allow admin" nothing opens.
  await s.tap('Screen'); await s.title('Screen'); await s.see('Run "Allow admin" once at the PC.'); atPc('allow-admin');
  await s.page.reload(); await s.tap('Screen'); await s.title('Screen'); const began = Date.now(); await s.tap('Open the screen'); await s.page.getByRole('application').waitFor({ timeout: 40_000 });
  await until('the real screen', () => s.page.evaluate(() => document.querySelector('.surface canvas').width > 500), 40_000); console.log(`the first picture came after ${Date.now() - began} ms, ${await s.page.evaluate(() => { const c = document.querySelector('.surface canvas'); return `${c.width} x ${c.height}`; })}`);
  const save = (name) => s.page.screenshot({ path: `out/live-${name}.png` });
  await until('the window in its exact colours', async () => near(await pixel(s, 510, 270 + 190), [27, 79, 114], 0) || near(await pixel(s, 300, 400), [244, 180, 0], 0), 20_000); await save('window');
  // Taps, two kinds of clicks, dragging and the wheel arrive in Windows where they were made.
  await tapAt(s, 200, 360); await until('a click', () => did().some((l) => /^up Left 1[12]\d,[67]\d$/.test(l))); console.log(did().slice(-2).join(' / '));
  const at = await glass(s, 200, 360); await sleep(700); await fingers(s, [[0, at], [600, null]]); await until('a right click', () => did().some((l) => l.startsWith('down Right')));
  await sleep(700); await fingers(s, [[0, at], [50, null], [90, at], [50, null]]); await until('a double click', () => did().includes('double Left'));
  await sleep(700); const [a, b] = [await glass(s, 100, 320), await glass(s, 400, 420)]; await fingers(s, [[0, a], [520, a], ...Array.from({ length: 10 }, (_, i) => [16, [a[0] + (b[0] - a[0]) * (i + 1) / 10, a[1] + (b[1] - a[1]) * (i + 1) / 10]]), [30, null]]);
  await until('a drag', () => { const l = did(), d = l.findLast((x) => x.startsWith('down Left')), u = l.at(-1); const [dx] = d?.match(/\d+/) ?? [], [ux] = u?.match(/\d+/) ?? []; return u?.startsWith('up Left') && Number(ux) - Number(dx) > 200; }); console.log(did().slice(-2).join(' / '));
  await fingers(s, [[600, at], ...Array.from({ length: 10 }, (_, i) => [16, [at[0], at[1] - (i + 1) * 9]]), [20, null]]); await until('the wheel', () => did().some((l) => l.startsWith('wheel -')));
  // Words in every script, a correction, and Enter.
  await tapAt(s, 200, 120); await tool(s, 'Keyboard'); const field = s.page.getByRole('textbox', { name: 'Type on the PC' }); await field.pressSequentially('Hello RM 12,480.50 ü'); await field.evaluate((f) => { f.value += ' மாலை 👋'; f.dispatchEvent(new InputEvent('input', { bubbles: true })); }); await field.press('Backspace');
  await tool(s, 'Special keys'); await tool(s, 'Enter'); await tool(s, 'More'); await tool(s, 'Send text to the PC'); await s.page.getByLabel('Text for the PC').fill('pasted: வணக்கம்'); await tool(s, 'Paste it there'); await sleep(1500);
  await tapAt(s, 150, 245); await until('the words in Windows', () => did().some((l) => l.startsWith('text '))); const text = did().findLast((l) => l.startsWith('text ')); console.log(text); assert.equal(text, 'text Hello RM 12,480.50 ü மாலை \\npasted: வணக்கம்');
  await until('the button is green on the phone', async () => near(await pixel(s, 90, 230), [30, 142, 62], 45));
  // Copy from the PC.
  await tapAt(s, 200, 120); await tool(s, 'More'); await tool(s, 'Select all'); await tool(s, 'Copy'); await sleep(600); await s.context.grantPermissions(['clipboard-read', 'clipboard-write']); await tool(s, 'Copy from the PC'); await s.see('Copied to your phone'); assert.match(await s.page.evaluate(() => navigator.clipboard.readText()), /RM 12,480\.50[^]*pasted/);
  // How quick it is on this machine, which has no graphics card and few cores.
  await tool(s, 'More'); await s.page.evaluate(() => { window.pictures = 0; const d = CanvasRenderingContext2D.prototype.drawImage; CanvasRenderingContext2D.prototype.drawImage = function (...a) { window.pictures++; return d.apply(this, a); }; }); writeFileSync(`${OUT}.film`, ''); await sleep(1500);
  const n = await s.page.evaluate(() => window.pictures); await sleep(5000); console.log(`${((await s.page.evaluate(() => window.pictures) - n) / 5).toFixed(1)} changes a second drawn on the phone`); rmSync(`${OUT}.film`);
  // Ctrl+Alt+Del, on the closed desktop of Windows.
  await tool(s, 'More'); await tool(s, 'Ctrl+Alt+Del'); await s.page.getByText('Windows asks for you: permission or sign-in').waitFor({ timeout: 15_000 }).then(() => save('attention')).catch((e) => console.log(`Ctrl+Alt+Del showed nothing: ${e.message.split('\n')[0]}`));
  await tool(s, 'Special keys'); await tool(s, 'Esc'); await s.page.getByText('Windows asks for you').waitFor({ state: 'detached', timeout: 15_000 }).catch(() => {}); await tool(s, 'Special keys');
  // One part that fails does not hide what the others show. The trial fails at the end all the same.
  await part('the permission window', () => permission(s, { ps, save }), save);
  await part('the files', () => files(s, { ps }), save);
  return { window, save };
}

export const failed = [];
export async function part(name, run, save) { try { await run(); console.log(`PART OK: ${name}`); } catch (e) { failed.push(name); console.error(`PART FAILED: ${name}`, e); await save(`failed-${failed.length}`).catch(() => {}); } }

/** A program that asks for administrator rights. The question stands on a closed desktop of its own, which ordinary remote programs cannot show. He says yes on the phone.
 *  Windows never asks the built-in Administrator who runs this machine, so the program is started by an ordinary administrator, as on his PC. */
async function permission(s, { ps, save }) {
  const policy = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System', word = `Pcr-${randomBytes(8).toString('hex')}-9`, at = 'C:\\Users\\Public';
  // The program may still be writing it. Then it is empty for this moment.
  const text = (f) => { try { return existsSync(`${at}\\${f}`) ? readFileSync(`${at}\\${f}`, 'utf8') : ''; } catch (e) { if (e.code === 'EBUSY') return ''; throw e; } };
  ps(`Set-ItemProperty ${policy} ConsentPromptBehaviorAdmin 2; Set-ItemProperty ${policy} PromptOnSecureDesktop 1; $p = ConvertTo-SecureString '${word}' -AsPlainText -Force; New-LocalUser -Name pcrboss -Password $p | Out-Null; Add-LocalGroupMember -Group Administrators -Member pcrboss; Copy-Item tests\\windows\\asker.ps1 ${at}\\pcr-asker.ps1`);
  // Nobody waits for this one, and it gets none of our pipes: it stays open until the end, and whoever read from its pipe would wait as long.
  const start = spawn('powershell.exe', ['-NoProfile', '-Command', `$env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine'); $p = New-Object Security.SecureString; '${word}'.ToCharArray() | ForEach-Object { $p.AppendChar($_) }; Start-Process powershell.exe -Credential (New-Object Management.Automation.PSCredential ('pcrboss', $p)) -WorkingDirectory C:\\ -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File ${at}\\pcr-asker.ps1 -At ${at}'`], { stdio: 'ignore' });
  await new Promise((r) => start.once('exit', r));
  const red = () => until('the program that needs rights', async () => near(await pixel(s, 300, 560), [192, 57, 43], 3), 60_000); await red();
  assert.match(text('pcr-before.txt'), /S-1-16-8192/, 'it runs with ordinary rights');
  const say = () => `asked: ${text('pcr-asked.txt')}, Appinfo ${ps("(Get-Service Appinfo).Status; (Get-Process consent -ErrorAction SilentlyContinue | Out-String)")}`;
  const shown = () => s.page.getByText('Windows asks for you: permission or sign-in').waitFor({ timeout: 40_000 }).catch((e) => { console.log(say()); throw e; }), away = () => s.page.getByText('Windows asks for you').waitFor({ state: 'detached', timeout: 20_000 });
  // The desktop goes dark first, and on a busy machine the question itself comes seconds later. Whoever sits there sees it before he answers. A key pressed before that goes nowhere.
  const question = async () => { await shown(); await until('the question itself', async () => (await pixel(s, 600, 215)).slice(0, 3).every((c) => c > 200), 60_000); await sleep(1000); };
  // First a no: Esc on the phone, and the program gets nothing.
  await tapAt(s, 300, 560); await question(); await save('permission'); assert.equal(text('pcr-elevated.txt'), '');
  await tool(s, 'Special keys'); await tool(s, 'Esc'); await away(); await until('the program hears the no', () => /no:/.test(text('pcr-asked.txt')), 15_000); assert.equal(text('pcr-elevated.txt'), '', 'a no is a no'); console.log('Windows asked for administrator rights, and the no came from the phone');
  // Then a yes.
  await tool(s, 'Special keys'); await red(); await tapAt(s, 300, 560); await question(); await tool(s, 'Special keys'); await tool(s, 'Alt'); await tool(s, 'Special keys'); await tool(s, 'Keyboard'); await s.page.getByRole('textbox', { name: 'Type on the PC' }).pressSequentially('y');
  await until('the program has its rights', () => /S-1-16-12288/.test(text('pcr-elevated.txt')), 20_000).catch(async (e) => { console.log(say()); await save('permission-no'); throw e; }); console.log('Windows asked for administrator rights, and the yes came from the phone');
  await away(); await tool(s, 'Keyboard'); writeFileSync(`${at}\\pcr-end.txt`, ''); await sleep(1500); ps('Remove-LocalUser -Name pcrboss');
}

/** Every file: also one that a program locks, one that is closed to its own owner, and the one that Windows itself holds most firmly. */
async function files(s, { ps }) {
  const docs = `${process.env.USERPROFILE}\\Documents\\live`; mkdirSync(docs, { recursive: true });
  const ask = (verb, body) => s.page.evaluate(async ([v, b]) => { const r = await fetch(`/api/files/${v}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(b) }); return { code: r.status, ...(await r.json()) }; }, [verb, body]);
  const fetchAll = async (path) => { const d = await ask('download', { path }); if (d.code !== 200) return d; const t = Date.now(); const got = await s.page.evaluate(async (u) => { const r = await fetch(u); const b = new Uint8Array(await r.arrayBuffer()), h = await crypto.subtle.digest('SHA-256', b); return { size: b.length, head: String.fromCharCode(...b.slice(0, 4)), sum: Array.from(new Uint8Array(h), (x) => x.toString(16).padStart(2, '0')).join('') }; }, d.url); return { ...d, ...got, ms: Date.now() - t }; };
  const places = await ask('places', {}); console.log(places.places.map((p) => p.name).join(', ')); assert.ok(places.places.some((p) => p.drive && p.path === 'C:\\') && places.places.some((p) => p.name === 'Documents'));
  const large = randomBytes(60_000_000); writeFileSync(`${docs}\\large.bin`, large); const l = await fetchAll(`${docs}\\large.bin`); assert.equal(l.sum, sum(large)); console.log(`60 MB in ${l.ms} ms`);
  // Held by a program that shares it with nobody.
  const held = randomBytes(400_000); writeFileSync(`${docs}\\held.pst`, held); const holder = spawn('powershell.exe', ['-NoProfile', '-Command', `$f = [IO.File]::Open('${docs}\\held.pst', 'Open', 'ReadWrite', 'None'); Set-Content C:\\pcr-held.txt x; Start-Sleep 600`]); await until('the lock', () => existsSync('C:\\pcr-held.txt'), 30_000);
  assert.throws(() => readFileSync(`${docs}\\held.pst`)); const h = await fetchAll(`${docs}\\held.pst`); assert.equal(h.sum, sum(held), JSON.stringify(h)); console.log('a file that a program keeps locked arrives whole');
  const zip = await ask('pack', { paths: [docs] }); let z; for (let i = 0; i < 240 && !(z = await ask('packed', { id: zip.id })).url; i++) await sleep(1000); assert.equal(z.left, 0, 'also the locked one is in the zip'); console.log(`the folder as a zip: ${z.size} bytes`); holder.kill();
  // Closed to the owner by its rights, and the heart of Windows, which is both closed and locked.
  writeFileSync(`${docs}\\closed.txt`, 'only with the rights of Windows'); console.log(ps(`$a = New-Object Security.AccessControl.FileSecurity; $a.SetAccessRuleProtection($true, $false); $a.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule('NT AUTHORITY\\SYSTEM', 'Read', 'Allow'))); [IO.File]::SetAccessControl('${docs}\\closed.txt', $a); (& icacls.exe '${docs}\\closed.txt') -join ' '; ((& whoami.exe /priv) -match 'Enabled') -join '; '`)); assert.equal(ps(`try { [IO.File]::ReadAllText('${docs}\\closed.txt') } catch { 'closed to its owner' }`), 'closed to its owner'); const c = await fetchAll(`${docs}\\closed.txt`); assert.equal(c.sum, sum(Buffer.from('only with the rights of Windows')), JSON.stringify(c));
  const sam = await fetchAll('C:\\Windows\\System32\\config\\SAM'); assert.equal(sam.head, 'regf', JSON.stringify(sam)); console.log('closed files arrive too, even the one that Windows guards most');
  assert.equal(ps('@(Get-CimInstance Win32_ShadowCopy).Count'), '0', 'no snapshot is left behind');
  // Names, the recycle bin, and a file from the phone.
  writeFileSync(`${docs}\\note.txt`, 'n'); assert.equal((await ask('rename', { path: `${docs}\\note.txt`, name: 'NOTE.txt' })).code, 200); assert.match(ps(`(Get-ChildItem '${docs}').Name -join ','`), /NOTE\.txt/); assert.equal((await ask('rename', { path: `${docs}\\NOTE.txt`, name: 'large.bin' })).code, 409);
  assert.equal((await ask('recycle', { path: `${docs}\\NOTE.txt` })).code, 200); assert.ok(!existsSync(`${docs}\\NOTE.txt`)); assert.match(ps("(New-Object -ComObject Shell.Application).NameSpace(10).Items() | ForEach-Object { $_.Name }"), /NOTE/);
  await s.page.getByRole('button', { name: 'Close the screen' }).tap(); await s.title('Screen'); await s.tap('Files'); await s.see('My folder'); await s.page.getByRole('listitem').filter({ hasText: 'Documents' }).first().getByRole('button').first().tap(); await s.title('Documents');
  const photo = randomBytes(7_000_000); await s.page.locator('input[type=file]').setInputFiles({ name: 'IMG:1?.jpg', mimeType: 'image/jpeg', buffer: photo }); await s.page.getByText('IMG_1_.jpg is on your PC.').waitFor({ timeout: 60_000 }); const landed = `${process.env.USERPROFILE}\\Documents\\IMG_1_.jpg`; assert.equal(sum(readFileSync(landed)), sum(photo));
  // A file of his own shows whose name he gives to what he makes: for a built-in Administrator that is the group.
  writeFileSync(`${docs}\\mine.txt`, 'm'); const owner = (f) => ps(`(Get-Acl '${f}').Owner`); assert.equal(owner(landed), owner(`${docs}\\mine.txt`)); assert.doesNotMatch(owner(landed), /SYSTEM/); console.log('a photo from the phone lies on the PC and belongs to its owner'); await s.page.screenshot({ path: 'out/live-files.png' });
}

/** At the very end, because the desktop is locked for it: the sign-in screen, and in again with a password that is typed on the phone. */
export async function lock(s, { ps, icon, window, save }) {
  const password = `Pcr-${randomBytes(6).toString('hex')}-9`; ps(`net user ${process.env.USERNAME} '${password}' | Out-Null`);
  if (await s.page.getByRole('button', { name: 'Close the screen' }).count()) await s.page.getByRole('button', { name: 'Close the screen' }).tap();
  await s.tap('Screen'); await s.title('Screen'); await s.tap('Open the screen'); await s.page.getByRole('application').waitFor(); await until('the window again', async () => near(await pixel(s, 300, 400), [244, 180, 0]), 30_000);
  await tool(s, 'More'); await tool(s, 'Lock the PC'); await s.page.getByText('Windows asks for you: permission or sign-in').waitFor({ timeout: 30_000 }); await sleep(3000); await save('locked');
  const locked = () => ps("@(Get-Process LogonUI -ErrorAction SilentlyContinue).Count"); assert.notEqual(locked(), '0', 'the sign-in screen is there');
  // Any key brings the field for the password. This server edition wants Ctrl+Alt+Del for it.
  await tool(s, 'More'); await tool(s, 'Ctrl+Alt+Del'); await sleep(3000); await save('password'); await tool(s, 'Keyboard'); await s.page.getByRole('textbox', { name: 'Type on the PC' }).pressSequentially(password, { delay: 40 }); await sleep(500); await save('typed'); await tool(s, 'Special keys'); await tool(s, 'Enter');
  await until('the desktop is open again', async () => near(await pixel(s, 300, 400), [244, 180, 0]), 40_000).catch(async (e) => { await save('not-open'); throw e; }); await save('open-again'); console.log('locked and opened again from the phone');
  // Somebody at the PC takes the screen away with the icon near the clock. The phone is told, and the program is gone.
  const gone = () => until('the program has ended', () => ps("@(Get-CimInstance Win32_Process -Filter \"Name = 'PcRemote.Gateway.exe' AND CommandLine LIKE '% live %'\").Count") === '0', 20_000);
  assert.equal(icon(2), 'True'); await gone(); await s.title('Screen', 60_000); await s.see(/Somebody at the PC ended the live screen/); console.log('stopped with the icon near the clock, and the phone says so');
  await s.tap('Open the screen'); await s.page.getByRole('application').waitFor(); await until('the window once more', async () => near(await pixel(s, 300, 400), [244, 180, 0]), 30_000);
  await s.page.getByRole('button', { name: 'Close the screen' }).tap(); await s.tap('Close the PC again'); await until('the program has ended', () => ps("@(Get-CimInstance Win32_Process -Filter \"Name = 'PcRemote.Gateway.exe' AND CommandLine LIKE '% live %'\").Count") === '0', 20_000);
  writeFileSync(`${OUT}.end`, ''); await sleep(500); window.kill();
}
