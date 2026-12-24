// Reminders and mails, from his words to the alert and the sent mail. The AI and the mail server are stand-ins. The clock can be moved.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser, sleep, ENGINE } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const field = (s) => s.page.getByLabel('Message', { exact: true });
const answers = (s) => s.page.locator('.thread article.ai:not([aria-busy])');
const say = async (s, text) => { await sleep(300); const had = await answers(s).count(); await field(s).fill(text); await s.tap('Send'); s.answer = async (ms = 25_000) => { await answers(s).nth(had).waitFor({ timeout: ms }); return answers(s).nth(had).innerText(); }; };
const ask = async (s, text) => { await say(s, text); return s.answer(); };
const box = (s, name) => s.page.locator('section', { has: s.page.getByRole('heading', { name, exact: true }) });
const connect = async (s, { address = 'me@gmail.com', password = 'abcd efgh ijkl mnop', name = 'Omar' } = {}) => {
  const b = box(s, 'Email'); await b.getByRole('button', { name: /Connect/ }).tap(); await b.getByLabel('Your email address').fill(address); await b.getByLabel('Your name, as others see it').fill(name); await b.getByLabel(/password/i).fill(password); await b.getByRole('button', { name: 'Connect', exact: true }).tap();
};
const chat = async (s) => { await s.page.getByRole('navigation', { name: 'Pages' }).getByRole('button', { name: 'Chat' }).tap(); await s.title('Chat'); };
const letter = (subject, text, need = '') => ({ need, subject, text });
const card = (s) => s.page.getByRole('alertdialog', { name: 'Email draft' });
const mails = async (s, n) => { for (let i = 0; i < 60 && s.mails.length < n; i++) await sleep(100); assert.equal(s.mails.length, n); return s.mails; };

on('a reminder by words: set, shown, ticked off, taken back', async (s) => {
  await s.addPhone('chat');
  assert.match(await ask(s, 'Remind me tomorrow at 9 to call Azlan'), /I will remind you on \w+, \d+ \w+ \d{4}, 09:00: Call Azlan\.[^]*Alerts are off on your phone/);
  assert.match(await ask(s, 'Remind me every Monday at 8.30 am to send the report'), /08:30, and then every Monday: Send the report\./);
  assert.match(await ask(s, 'What reminders do I have?'), /Call Azlan[^]*Send the report|Send the report[^]*Call Azlan/); assert.equal(await s.page.locator('.thread article.ai').last().locator('ol li').count(), 2);
  await s.home(); const b = box(s, 'Reminders'); await b.getByText('Call Azlan').waitFor(); await b.getByText(/every Monday/).waitFor(); await shot(s, 'reminders'); await fits(s, 'reminders');
  await chat(s); await s.page.getByRole('button', { name: 'Undo' }).last().tap(); await s.see('(Undone)'); await s.home(); await b.getByText('Call Azlan').waitFor(); assert.equal(await b.getByText('Send the report').count(), 0);
  await b.getByRole('button', { name: 'Delete the reminder: Call Azlan' }).tap(); await b.getByText(/^None\./).waitFor();
});

on('a reminder by hand, and what the form refuses', async (s) => {
  await s.addPhone(); const b = box(s, 'Reminders'); await b.getByRole('button', { name: 'Add a reminder' }).tap(); await b.getByLabel('Of what').fill('Pay the rent'); await b.getByLabel('When').fill('2020-01-05T10:00'); await b.getByRole('button', { name: 'Save' }).tap(); await b.getByText('That time is over already.').waitFor();
  await b.getByLabel('When').fill(`${new Date().getFullYear() + 1}-02-05T10:00`); await b.getByLabel('Again').selectOption({ label: 'Every month' }); await shot(s, 'reminder-form'); await fits(s, 'reminder form'); await b.getByRole('button', { name: 'Save' }).tap(); await b.getByText('Pay the rent').waitFor(); await b.getByText(/5 February \d{4}, 10:00, every month/).waitFor();
  // Whatever he types is shown as text and never run.
  await b.getByRole('button', { name: 'Add a reminder' }).tap(); await b.getByLabel('Of what').fill('<img src=x onerror=alert(1)> வணக்கம்'); await b.getByLabel('When').fill(`${new Date().getFullYear() + 1}-02-06T10:00`); await b.getByRole('button', { name: 'Save' }).tap(); await b.getByText('<img src=x onerror=alert(1)> வணக்கம்').waitFor();
});

on('its time comes: shown as due, ticked off, and one that comes back goes on', async (s) => {
  await s.addPhone('chat'); await ask(s, 'Remind me in 20 minutes to check the oven'); await ask(s, 'Remind me every day at 8 am to take my pills');
  writeFileSync(join(s.root, 'minutes-ahead'), '14'); await s.page.reload(); await s.home(); writeFileSync(join(s.root, 'minutes-ahead'), '21'); const b = box(s, 'Reminders'); await b.getByText(/It was due/).waitFor({ timeout: 30_000 }); await b.getByText(/No alert went out: Alerts are off/).waitFor(); await shot(s, 'reminder-due');
  await b.getByRole('button', { name: 'Done' }).tap(); await b.getByText('Check the oven').waitFor({ state: 'detached' }); await b.getByText('Take my pills').waitFor();
});

if (ENGINE === 'chromium') on('two reminders stand side by side on the phone, in their own words', async (s) => {
  await s.context.grantPermissions(['notifications'], { origin: `https://${s.host}` }); await s.addPhone(); await s.ready();
  const all = []; s.cdp.on('ServiceWorker.workerRegistrationUpdated', (e) => all.push(...e.registrations)); await s.cdp.send('ServiceWorker.enable'); await sleep(500);
  const push = (data) => s.cdp.send('ServiceWorker.deliverPushMessage', { origin: `https://${s.host}`, registrationId: all[0].registrationId, data });
  await push(JSON.stringify({ text: 'Call Azlan', tag: 'reminder-1' })); await push(JSON.stringify({ text: 'பால் வாங்க', tag: 'reminder-2' })); await push('Your answer is ready.');
  let shown = []; for (let i = 0; i < 40 && shown.length < 3; i++) { await sleep(100); shown = await s.page.evaluate(async () => (await (await navigator.serviceWorker.ready).getNotifications()).map((n) => n.body)); }
  assert.deepEqual(shown.sort(), ['Call Azlan', 'Your answer is ready.', 'பால் வாங்க'].sort());
});

on('without an account nothing goes out, and a wrong password connects nothing', async (s) => {
  await s.addPhone('chat'); assert.match(await ask(s, 'Email azlan@perdana.my that we come at 3'), /No email account is connected yet, so nothing was sent/);
  await s.home(); await connect(s, { password: 'wrong' }); const b = box(s, 'Email'); await b.getByText('did not accept the address or the password').waitFor(); await shot(s, 'mail-connect'); await fits(s, 'mail form');
  await b.getByLabel(/password/i).fill('abcd efgh ijkl mnop'); await b.getByRole('button', { name: 'Connect', exact: true }).tap(); await b.getByText('me@gmail.com').waitFor(); assert.equal(await b.getByLabel(/password/i).count(), 0);
  // The password is not on the page, not in the log and not in the answer of the PC.
  assert.ok(!(await s.page.content()).includes('abcdefghijklmnop')); assert.ok(!readFileSync(join(s.root, 'private/log/log.jsonl'), 'utf8').includes('abcdefgh'));
  await b.getByRole('button', { name: 'Remove me@gmail.com' }).tap(); await b.getByRole('button', { name: 'Yes, remove' }).tap(); await b.getByText('Not connected yet.').waitFor();
});

on('the draft comes first, and exactly what stands there goes out', async (s) => {
  await s.addPhone(); await connect(s); await box(s, 'Email').getByText('me@gmail.com').waitFor(); await chat(s);
  s.ai([{ if: '.', say: 'ok' }], { acts: [{ if: 'Write the subject and the text in', say: letter('Our visit', 'Dear Azlan,\n\nwe come at 3 pm.\n\nRegards,\nOmar') }] });
  await say(s, 'Email azlan@perdana.my that we come at 3 pm'); await card(s).waitFor({ timeout: 20_000 }); await sleep(1500); assert.equal(s.mails.length, 0); await shot(s, 'mail-draft'); await fits(s, 'mail draft');
  assert.equal(await card(s).getByLabel('To', { exact: true }).inputValue(), 'azlan@perdana.my');
  await card(s).getByLabel('To', { exact: true }).fill('azlan'); await card(s).getByRole('button', { name: 'Send', exact: true }).tap(); await card(s).getByText('“azlan” is no email address.').waitFor(); assert.equal(s.mails.length, 0);
  await card(s).getByLabel('To', { exact: true }).fill('azlan@perdana.my, ben@perdana.my'); await card(s).getByLabel('Text', { exact: true }).fill('Dear both,\n\nwe come at 4 pm. வணக்கம்\n\nOmar'); await card(s).getByRole('button', { name: 'Send', exact: true }).tap();
  assert.match(await s.answer(), /Sent at \d\d:\d\d from me@gmail\.com to azlan@perdana\.my, ben@perdana\.my\.[^]*we come at 4 pm/);
  const [m] = await mails(s, 1); assert.match(m, /^To: azlan@perdana\.my, ben@perdana\.my/m); assert.match(m, /^From: .*Omar.* <me@gmail\.com>/m); assert.match(m, /^Subject: Our visit/m); assert.ok(!m.includes('3 pm'));
});

on('no, a change by the AI, and an unfinished draft', async (s) => {
  await s.addPhone(); await connect(s); await box(s, 'Email').getByText('me@gmail.com').waitFor(); await chat(s);
  s.ai([{ if: '.', say: 'ok' }], { acts: [{ if: 'He wants this changed', say: { subject: 'Visit', text: 'Hi, we come at 3 pm.' } }, { if: 'Write the subject and the text in', say: letter('Our visit', 'Dear Azlan, we have the great pleasure to come at 3 pm.') }] });
  await say(s, 'Email azlan@perdana.my that we come at 3 pm'); await card(s).waitFor({ timeout: 20_000 }); await card(s).getByRole('button', { name: 'Let the AI change it' }).tap(); await card(s).getByLabel('What should be different?').fill('shorter'); await card(s).getByRole('button', { name: 'Change it' }).tap();
  await s.page.waitForFunction(() => document.querySelector('.letter textarea')?.value === 'Hi, we come at 3 pm.', null, { timeout: 20_000 }); await card(s).getByRole('button', { name: 'Do not send' }).tap();
  assert.match(await s.answer(), /Not sent\. This was the draft:[^]*Hi, we come at 3 pm\./); assert.equal(s.mails.length, 0);
  // "Send it" sends that very draft, after his tap, and no AI writes it anew.
  await say(s, 'send it to azlan@perdana.my'); await card(s).waitFor({ timeout: 20_000 }); assert.equal(await card(s).getByLabel('Text', { exact: true }).inputValue(), 'Hi, we come at 3 pm.'); await card(s).getByRole('button', { name: 'Send', exact: true }).tap(); assert.match(await s.answer(), /^Sent at/); await mails(s, 1);
});

on('a file goes with it, and the wrong one stays here', async (s) => {
  await s.addPhone(); writeFileSync(join(s.root, 'home/Documents/lease.txt'), 'Rent RM 2,850'); writeFileSync(join(s.root, 'home/Documents/passwords.txt'), 'x'); await connect(s); await box(s, 'Email').getByText('me@gmail.com').waitFor(); await chat(s);
  s.ai([{ if: '.', say: 'ok' }], { acts: [{ if: 'Write the subject and the text in', say: letter('Lease', 'Hi, here is the lease.') }] });
  await say(s, 'Send lease.txt to azlan@perdana.my'); await card(s).waitFor({ timeout: 20_000 }); await card(s).getByText(/lease\.txt/).waitFor(); await card(s).getByRole('button', { name: 'Leave out' }).tap(); await card(s).getByRole('button', { name: 'Put back' }).tap(); await card(s).getByRole('button', { name: 'Send', exact: true }).tap(); await s.answer();
  const [m] = await mails(s, 1); assert.match(m, /filename="?lease\.txt/); assert.ok(m.includes('Rent RM 2,850') || m.includes(Buffer.from('Rent RM 2,850').toString('base64')));
  assert.match(await ask(s, 'Send passwords.txt to azlan@perdana.my'), /closed to the AI/); assert.match(await ask(s, 'Send nothere.txt to azlan@perdana.my'), /did not find “nothere\.txt”/); assert.equal(s.mails.length, 1);
});

on('the mail server says no, is away, or nobody knows', async (s) => {
  await s.addPhone(); await connect(s); await box(s, 'Email').getByText('me@gmail.com').waitFor(); await chat(s); s.ai([{ if: '.', say: 'ok' }], { acts: [{ if: 'Write the subject and the text in', say: letter('Visit', 'Hi, we come at 3 pm.') }] });
  const mood = (m) => writeFileSync(join(s.root, 'mail-mood.txt'), m), send = async () => { await say(s, 'Email azlan@perdana.my that we come at 3 pm'); await card(s).waitFor({ timeout: 20_000 }); await card(s).getByRole('button', { name: 'Send', exact: true }).tap(); return s.answer(); };
  mood('refuse'); assert.match(await send(), /Not sent\. The mail server refused the mail/); mood('away'); assert.match(await send(), /Not sent\.[^]*cannot be reached/); mood('unknown'); assert.match(await send(), /I do not know whether it went out/);
  // The phone loses the network right after his tap. The mail goes out once, and he sees it when he is back.
  mood('slow'); await say(s, 'Email azlan@perdana.my that we come at 3 pm'); await card(s).waitFor({ timeout: 20_000 }); const had = s.mails.length; await card(s).getByRole('button', { name: 'Send', exact: true }).tap(); await sleep(600); s.setOffline(true); await sleep(5000); s.setOffline(false);
  assert.match(await s.answer(40_000), /^Sent at/); assert.equal(s.mails.length, had + 1);
}, { offline: true });

on('three things in one message: a file, a mail and a reminder', async (s) => {
  await s.addPhone(); writeFileSync(join(s.root, 'home/Documents/a.txt'), 'A'); await connect(s); await box(s, 'Email').getByText('me@gmail.com').waitFor(); await chat(s); s.ai([{ if: '.', say: 'ok' }], { acts: [{ if: 'Write the subject and the text in', say: letter('Ready', 'Hi, it is ready.') }] });
  await say(s, 'Copy a.txt to my desktop, email azlan@perdana.my that it is ready and remind me tomorrow at 9 to call him'); await card(s).waitFor({ timeout: 30_000 }); await card(s).getByRole('button', { name: 'Send', exact: true }).tap();
  const said = await s.answer(40_000); assert.match(said, /All 3 done\./); assert.ok(existsSync(join(s.root, 'home/Desktop/a.txt'))); await mails(s, 1); assert.match(said, /09:00: Call him/);
});
