// Everything the click tests need around the real gateway: a stand-in for Tailscale Serve, a pretend PC, and a phone-sized browser.
import { spawn, spawnSync, execFileSync } from 'node:child_process';
import { createServer as https } from 'node:https';
import { createServer as http, request } from 'node:http';
import { connect } from 'node:net';
import { mkdtempSync, writeFileSync, readFileSync, readdirSync, rmSync, mkdirSync, existsSync, renameSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash, X509Certificate } from 'node:crypto';
import { createRequire } from 'node:module';

const here = dirname(fileURLToPath(import.meta.url));
const need = createRequire(join(here, '../../web/package.json'));
const pw = need('playwright-core');
export const axeSource = readFileSync(need.resolve('axe-core/axe.min.js'), 'utf8');
export const HOST = 'pc.tail1234.ts.net';
export const LAPTOP = 'laptop.tail1234.ts.net';
export const PHONE = '100.101.102.103', NEW_PHONE = '100.101.102.109';
export const ENGINE = process.env.ENGINE ?? 'chromium';
const OWNER = 'owner@example.com';
const BUILT = process.env.STAGE ?? join(here, '../Stage/bin/Release/net10.0');
const STAND_IN = join(BUILT, process.platform === 'win32' ? 'PcRemote.Stage.exe' : 'PcRemote.Stage');
const DLL = join(BUILT, 'PcRemote.Stage.dll');

const certs = mkdtempSync(join(tmpdir(), 'pcr-cert-'));
execFileSync('openssl', ['req', '-x509', '-newkey', 'ec', '-pkeyopt', 'ec_paramgen_curve:prime256v1', '-nodes', '-days', '2', '-subj', `/CN=${HOST}`,
  '-addext', `subjectAltName=DNS:${HOST},DNS:*.tail1234.ts.net`, '-keyout', join(certs, 'key.pem'), '-out', join(certs, 'cert.pem')], { stdio: 'ignore' });
const cert = readFileSync(join(certs, 'cert.pem')), key = readFileSync(join(certs, 'key.pem'));
const spki = createHash('sha256').update(new X509Certificate(cert).publicKey.export({ type: 'spki', format: 'der' })).digest('base64');
rmSync(certs, { recursive: true });

let browser;
export async function openBrowser() {
  // Without this the browser of a bare Linux replaces every name in another script by "download". No phone does that.
  process.env.LC_ALL ??= 'C.UTF-8';
  browser ??= await pw[ENGINE].launch(ENGINE === 'chromium'
    ? { args: [`--ignore-certificate-errors-spki-list=${spki}`], ...(existsSync('/usr/bin/google-chrome') ? { executablePath: '/usr/bin/google-chrome' } : {}) } : {});
  return browser;
}
export const closeBrowser = () => browser?.close();
export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const listen = (server) => new Promise((r) => server.listen(0, '127.0.0.1', () => r(server.address().port)));
/** A port for the gateway, which opens it only later. It lies below the numbers that the system hands out by itself, so nobody else is given it in the meantime. */
const freePort = async () => {
  for (;;) {
    const port = 20000 + Math.floor(Math.random() * 10000), probe = http();
    if (await new Promise((r) => { probe.once('error', () => r(false)); probe.listen(port, '127.0.0.1', () => probe.close(() => r(true))); })) return port;
  }
};

export const DEEPSEEK = { id: 'AtomicChat/DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS', object: 'model', created: 1, owned_by: 'atomic-engine', context_length: 4096, meta: { n_ctx: 4096 } };
export const GOOD = { cpu: 23.4, memoryTotal: 68_393_357_312, memoryFree: 45_634_027_520, gpu: 'NVIDIA GeForce RTX 5060 Ti, 61, 97, 6900, 8151, 120.53' };

export class Stage {
  static async start({ device = {}, installedPort = 0, brain, parts = false, under = tmpdir(), host = HOST, beside = null, real = null } = {}) {
    const s = new Stage();
    s.host = host; s.beside = beside; s.pcs = beside ? null : { [host]: s };
    s.root = mkdtempSync(join(under, 'pcr-stage-')); s.parts = parts ? {} : null;
    s.from = PHONE; s.login = OWNER; s.offline = false; s.requests = []; s.otherHosts = [];
    mkdirSync(join(s.root, 'private')); mkdirSync(join(s.root, 'inbox')); mkdirSync(join(s.root, 'brain'));
    const home = join(s.root, 'home'), documents = join(home, 'Documents'), desktop = join(home, 'Desktop'), downloads = join(home, 'Downloads'); mkdirSync(documents, { recursive: true }); mkdirSync(desktop); mkdirSync(downloads);
    writeFileSync(join(s.root, 'folders.json'), JSON.stringify({ names: { documents, desktop, downloads }, look: [home], change: [documents, desktop, downloads], keep: [join(desktop, 'owner-briefs')], closed: [] }));
    s.port = installedPort || await freePort();
    // Stands in for Atomic Chat, with the shapes of its own source code (atomic-chat-core 0.26.8). At first nothing is loaded in it.
    s.deep = { models: [], rules: [], asked: [], cut: 0 };
    s.atomic = http((q, r) => s.think(q, r));
    writeFileSync(join(s.root, 'private/config.json'), JSON.stringify({ host, ownerLogin: OWNER, port: s.port, thinkerPort: await listen(s.atomic) }));
    s.machine(GOOD); s.worker({});
    const model = (name, card) => ({ name, exe: STAND_IN, model: join(s.root, `brain/${card ? 'main' : 'small'}.json`), card, needMiB: card ? 6000 : 0 });
    writeFileSync(join(s.root, 'brain/brain.json'), JSON.stringify(brain ?? { small: model('qwen3.5:4b', false), main: model('qwen3.5:9b', true), ears: real ?? { model: join(s.root, 'brain/ears.json'), threads: 2, exe: STAND_IN, args: ['--ears'] } }));
    s.ears({ says: [{ text: 'Hello PC.', language: 'en', sure: 0.9 }] });
    s.ai([{ if: '.', say: 'Hello from the small AI.' }]);
    // Copies ipn/ipnlocal/serve.go: the caller's own copies of these headers are thrown away and set again, and Host is passed on.
    // Each phone comes with an address of its own.
    s.sockets = new Set(); s.lines = new Set(); s.serves = new Map(); s.nets = [];
    s.serveFor = async (from) => { const who = from === PHONE ? () => s.from : () => from; if (!s.serves.has(who())) s.serves.set(who(), await s.serveAs(who)); return s.serves.get(who()); };
    s.serveAs = async (who) => {
    const serve = https({ key, cert }, (q, r) => {
      const headers = Object.fromEntries(Object.entries(q.headers).filter(([k]) => !k.startsWith('tailscale-') && !k.startsWith('x-forwarded-') && k !== 'forwarded'));
      Object.assign(headers, { 'x-forwarded-for': who(), 'x-forwarded-proto': 'https', 'x-forwarded-host': q.headers.host, 'tailscale-user-login': s.login });
      const out = request({ host: '127.0.0.1', port: s.port, path: q.url, method: q.method, headers }, (a) => {
        s.requests.push({ at: Date.now(), method: q.method, path: q.url, status: a.statusCode });
        r.writeHead(a.statusCode, a.headers); a.pipe(r);
      });
      out.on('error', () => { s.requests.push({ at: Date.now(), method: q.method, path: q.url, status: 502 }); if (!r.headersSent) r.writeHead(502); r.end(); });
      q.pipe(out);
    });
    // Lines that stay open, as the reverse proxy of Tailscale passes them on. They can be cut, slowed down and counted.
    serve.on('upgrade', (q, socket, head) => {
      const headers = Object.fromEntries(Object.entries(q.headers).filter(([k]) => !k.startsWith('tailscale-') && !k.startsWith('x-forwarded-') && k !== 'forwarded'));
      Object.assign(headers, { 'x-forwarded-for': who(), 'x-forwarded-proto': 'https', 'x-forwarded-host': q.headers.host, 'tailscale-user-login': s.login });
      const inner = connect(s.port, '127.0.0.1', () => {
        inner.write(`${q.method} ${q.url} HTTP/1.1\r\n${Object.entries(headers).map(([k, v]) => `${k}: ${v}`).join('\r\n')}\r\n\r\n`); inner.write(head);
        const line = { socket, inner, down: 0, slow: 0 }; s.lines.add(line); s.requests.push({ at: Date.now(), method: 'LINE', path: q.url, status: 101 });
        let wait = Promise.resolve();
        inner.on('data', (d) => { line.down += d.length; if (!s.slow) { if (!line.slow) { socket.write(d); return; } } line.slow++; inner.pause(); wait = wait.then(() => sleep(d.length / (s.slow || 1e6) * 1000)).then(() => { socket.write(d); line.slow--; inner.resume(); }); });
        socket.pipe(inner);
        const over = () => { s.lines.delete(line); socket.destroy(); inner.destroy(); }; for (const x of [socket, inner]) { x.on('error', over); x.on('close', over); }
      });
      inner.on('error', () => socket.destroy());
    });
    s.servers = [...(s.servers ?? []), serve];
    return listen(serve);
    };
    if (beside) { beside.pcs[host] = s; await s.up(); return s; }
    // Stands in for the private network's name service: only the names of his PCs lead anywhere.
    s.netFor = async (from) => {
      const net = http((q, r) => { r.writeHead(502); r.end(); });
      net.on('connect', async (q, socket) => {
        socket.on('error', () => {});
        // Browsers also call home by themselves. That is cut off here, and does not count as our page.
        const to = s.pcs[q.url.replace(/:443$/, '')];
        if (!to || to.offline) { socket.destroy(); return; }
        const inner = connect(await to.serveFor(from), '127.0.0.1', () => { socket.write('HTTP/1.1 200 OK\r\n\r\n'); inner.pipe(socket); socket.pipe(inner); });
        inner.on('error', () => socket.destroy());
        to.sockets.add(socket); socket.on('close', () => { to.sockets.delete(socket); inner.destroy(); });
      });
      s.nets.push(net);
      return listen(net);
    };
    const netPort = await s.netFor(PHONE);
    if (!installedPort) await s.up();
    Object.assign(s, await s.phone(netPort, device));
    await s.giveFace();
    return s;
  }
  /** A phone of its own: its own browser, its own memory, and its own place in the private network. */
  async phone(netPort, device = {}) {
    const s = this;
    const context = await (await openBrowser()).newContext({
      viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, hasTouch: true, isMobile: true, ignoreHTTPSErrors: ENGINE !== 'chromium',
      proxy: { server: `http://127.0.0.1:${netPort}` }, ...device,
    });
    // Everything the page or its helper script asks for, as the browser itself reports it.
    context.on('request', (r) => { const u = new URL(r.url()); if (u.protocol !== 'blob:' && !(u.host in s.pcs)) s.otherHosts.push(r.url()); });
    const page = await context.newPage();
    s.faults ??= [];
    page.on('pageerror', (e) => s.faults.push(`page error: ${e.message}`));
    page.on('console', (m) => { if (m.type() === 'error' && !/Failed to load resource/.test(m.text())) s.faults.push(`console: ${m.text()}`); });
    return { context, page };
  }
  /** What the stand-in for the speech engine hears next, and how it behaves. */
  ears(book) { writeFileSync(join(this.root, 'brain/ears.json'), JSON.stringify(book)); }
  get heard() { const f = join(this.root, 'brain/ears.json.heard'); return existsSync(f) ? readFileSync(f, 'utf8').trim().split('\n').map((l) => JSON.parse(l)) : []; }
  /** The mails that went out, as text. */
  get mails() { const d = join(this.root, 'mail'); return existsSync(d) ? readdirSync(d).sort().map((f) => readFileSync(join(d, f), 'utf8')) : []; }
  /** Another PC of the same owner, in the same private network. */
  async another(host = LAPTOP) { const o = await Stage.start({ host, beside: this }); (this.more ??= []).push(o); return o; }
  /** Another phone. It can do what the first one can, but it has an address of its own. */
  async anotherPhone(from = NEW_PHONE, device = {}) {
    const p = Object.create(Stage.prototype); Object.assign(p, { host: this.host, faults: this.faults, open: () => p.page.goto(`https://${HOST}/`), title: (n, timeout = 12_000) => p.page.getByRole('heading', { level: 1, name: n }).waitFor({ timeout }), tap: (n) => p.page.getByRole('button', { name: n, exact: true }).tap(), see: (t) => p.page.getByText(t).first().waitFor({ timeout: 12_000 }) });
    Object.assign(p, await this.phone(await this.netFor(from), device)); await p.giveFace();
    (this.phones ??= []).push(p); return p;
  }

  async giveFace() {
    if (ENGINE !== 'chromium') return this.context.addInitScript({ path: join(here, 'pretend-face.js') });
    this.cdp = await this.context.newCDPSession(this.page);
    await this.cdp.send('WebAuthn.enable');
    this.face = (await this.cdp.send('WebAuthn.addVirtualAuthenticator', { options: {
      protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true } })).authenticatorId;
  }
  /** The right face, or a wrong or cancelled one. */
  async setFace(ok) {
    if (this.face) await this.cdp.send('WebAuthn.setUserVerified', { authenticatorId: this.face, isUserVerified: ok });
    else await this.page.evaluate((v) => localStorage.setItem('pretend-face', v ? 'ok' : 'no'), ok);
  }

  /** What the stand-in for the AI says. The first rule that fits the newest question wins. */
  ai(rules, more = {}, which = 'small') { const f = join(this.root, `brain/${which}.json`); writeFileSync(`${f}.new`, JSON.stringify({ rules, ...more })); renameSync(`${f}.new`, f); }
  /** Changes the pretend desktop. */
  desk(name, on = '') { const f = join(this.root, `desk-${name}`); if (on === false) rmSync(f, { force: true }); else writeFileSync(f, String(on)); }
  /** What the mouse and the keys did on the pretend desktop. */
  did() { const f = join(this.root, 'live.txt'); return existsSync(f) ? readFileSync(f, 'utf8').trim().split('\n') : []; }
  allowAdmin() { return execFileSync('dotnet', [DLL, this.root, 'allow-admin'], { encoding: 'utf8' }); }
  shaped = () => this.asked('small', 'shaped');
  asked(which = 'small', what = 'asked') { const f = join(this.root, `brain/${which}.json.${what}`); return existsSync(f) ? readFileSync(f, 'utf8').trim().split('\n').map((l) => JSON.parse(l)) : []; }
  /** Loads the big model in the stand-in for Atomic Chat. Rules: { if, thought, say, delayMs, status, dieAfter, full, hold }. */
  loadDeep(rules, models = [DEEPSEEK]) { Object.assign(this.deep, { models, rules }); }
  async think(q, r) {
    const d = this.deep, json = (code, o) => { r.writeHead(code, { 'content-type': 'application/json' }); r.end(JSON.stringify(o)); };
    if (d.key) return json(401, 'Invalid or missing authorization token');
    if (q.url === '/v1/models') return json(200, { object: 'list', data: d.models });
    let body = ''; for await (const c of q) body += c;
    const ask = JSON.parse(body); d.asked.push({ ...ask, headers: q.headers });
    if (!d.models.some((m) => m.id === ask.model)) return d.models.length ? json(404, { error: { message: 'model not found' } }) : json(503, 'No models are available');
    const said = ask.messages.at(-1).content, thinking = ask.chat_template_kwargs?.enable_thinking !== false;
    const rule = d.rules.find((x) => new RegExp(x.if, 'is').test(said) && (x.think === undefined || x.think === thinking));
    if (rule.status) return json(rule.status, { error: { message: rule.why ?? 'a fault', type: 'server_error' } });
    let gone = false; r.on('close', () => { gone = true; if (!r.writableFinished) d.cut++; });
    const frame = (delta, finish = null) => r.write(`data: ${JSON.stringify({ id: 'chatcmpl-1', object: 'chat.completion.chunk', created: 1, model: ask.model, choices: [{ index: 0, delta, finish_reason: finish }] })}\n\n`);
    await sleep(rule.waitMs ?? 0);
    r.writeHead(200, { 'content-type': 'text/event-stream' }); frame({ role: 'assistant', content: '' });
    let n = 0;
    for (const [kind, text] of [['reasoning_content', thinking ? rule.thought ?? '' : ''], ['content', rule.say ?? '']]) for (const w of text.match(/\s*\S+/g) ?? []) {
      while (rule.hold?.() && !gone) await sleep(50);
      if (gone) return;
      if (rule.dieAfter === n++) { r.destroy(); return; }
      frame({ [kind]: w }); await sleep(rule.delayMs ?? 2);
    }
    frame({}, rule.full ? 'length' : 'stop'); r.end('data: [DONE]\n\n');
  }
  /** The Night worker, told anew every few seconds, as the helper on the PC does. */
  card(state) {
    clearInterval(this.telling);
    const tell = () => this.worker(state === 'free' ? { note: 'stopped by its owner' } : {});
    tell(); this.telling = setInterval(tell, 5000);
  }
  machine(m) { writeFileSync(join(this.root, 'machine.json'), JSON.stringify(m)); }
  worker(w, readAgo = 0) {
    const now = Date.now() + this.aheadMs();
    writeFileSync(join(this.root, 'inbox/night.json'), JSON.stringify({
      readAt: new Date(now - readAgo * 1000).toISOString(), beatAt: new Date(now - 5000).toISOString(), note: 'working',
      job: 'exam-hard-qwen3.5-9b-v5-n600-s821-k045-r3', model: 'qwen3.5:9b', done: 6, total: 600, gpuTempC: 61, gpuTempMaxC: 64, ...w }));
  }
  aheadMs() { const f = join(this.root ?? '', 'minutes-ahead'); return existsSync(f) ? Number(readFileSync(f, 'utf8')) * 60000 : 0; }
  ahead(minutes) { writeFileSync(join(this.root, 'minutes-ahead'), String(minutes)); }

  /** Every part as a process of its own that is started again when it ends, as Windows does with a service. */
  keep(name) {
    const p = spawn('dotnet', [DLL, this.root, 'part', name], { stdio: ['ignore', 'pipe', 'pipe'], detached: true });
    this.parts[name] = p; p.on('exit', () => { if (this.parts[name] === p && !this.ending) setTimeout(() => { if (!this.ending) this.keep(name); }, 1000); });
    for (const o of [p.stdout, p.stderr]) o.on('data', (d) => { this.said = (this.said + d).slice(-200_000); });
  }
  /** Ends a part without a warning, and with it everything it started. Windows does the same through a job object. */
  kill(name) { try { process.kill(-this.parts[name].pid, 'SIGKILL'); } catch { /* It has just ended by itself. */ } }
  async up() {
    if (this.parts) { this.said = ''; for (const n of ['gateway', 'brain', 'hands', 'admin']) this.keep(n); }
    else this.gateway = spawn('dotnet', [DLL, this.root, 'run'], { stdio: ['ignore', 'pipe', 'pipe'] });
    if (this.gateway) { this.said = ''; for (const o of [this.gateway.stdout, this.gateway.stderr]) o.on('data', (d) => { this.said += d; }); }
    for (let i = 0; i < 200; i++) {
      if (this.gateway && this.gateway.exitCode !== null) throw new Error(`The gateway ended: ${this.said}`);
      if (await new Promise((r) => { const c = connect(this.port, '127.0.0.1', () => { c.destroy(); r(true); }); c.on('error', () => r(false)); })) return;
      await sleep(50);
    }
    throw new Error('The gateway did not start.');
  }
  async down() {
    if (this.parts) { this.ending = true; for (const n of Object.keys(this.parts)) this.kill(n); return; }
    if (!this.gateway || this.gateway.exitCode !== null) return;
    const gone = new Promise((r) => this.gateway.on('exit', r));
    this.gateway.kill(); await gone;
  }
  /** A command typed at the PC. */
  atPc(verb) {
    const r = spawnSync('dotnet', [DLL, this.root, verb], { encoding: 'utf8' });
    if (r.status !== 0) throw new Error(`${verb}: ${r.stdout}${r.stderr}`);
    return r.stdout.trim();
  }
  /** Another device on the private network tries the address. */
  knock(from) {
    return new Promise((r, j) => request({ host: '127.0.0.1', port: this.port, path: '/api/state', headers: { host: this.host, 'x-forwarded-for': from, 'x-forwarded-proto': 'https', 'tailscale-user-login': OWNER } },
      (a) => { a.resume(); r(a.statusCode); }).on('error', j).end());
  }
  setOffline(v) { this.offline = v; if (v) for (const x of this.sockets) x.destroy(); }

  open = () => this.page.goto(`https://${HOST}/`);
  title = (name, timeout = 12_000) => this.page.getByRole('heading', { level: 1, name }).waitFor({ timeout });
  tap = (name) => this.page.getByRole('button', { name, exact: true }).tap();
  see = (text, timeout = 12_000) => this.page.getByText(text).first().waitFor({ timeout });
  /** Asks something and waits until the answer is complete. Returns the answer. */
  async ask(text, timeout = 60_000) {
    const done = this.page.locator('.thread article.ai:not([aria-busy])');
    // A chat that has just been opened is still being loaded.
    let n = -1; for (let i = 0, same = 0; i < 30 && same < 3; i++) { const now = await done.count(); same = now === n ? same + 1 : 0; n = now; await sleep(300); }
    await this.page.getByLabel('Message').fill(text); await this.tap('Send');
    await done.nth(n).waitFor({ timeout }); return done.nth(n).innerText();
  }
  /** Waits until the phone keeps its own copy of the app. */
  ready = () => this.page.evaluate(async () => { await navigator.serviceWorker.ready; });
  /** Signed in, on the page with the numbers. The app opens on the chat. */
  async home() {
    await this.page.getByRole('navigation', { name: 'Pages' }).waitFor({ timeout: 12_000 });
    await this.tap('PC'); await this.title('My PC');
  }
  async addPhone(page = 'pc') {
    const code = this.atPc('new-code');
    await this.open(); await this.title('Add this phone');
    await this.page.getByLabel('Setup code').fill(code);
    await this.tap('Add this phone'); await this.title('Chat');
    if (page === 'pc') { await this.home(); await this.see('61°C'); }
  }
  async stop() {
    clearInterval(this.telling); for (const p of this.phones ?? []) await p.context.close(); await this.context?.close(); for (const o of this.more ?? []) await o.stop();
    await this.down(); this.atomic.close(); this.atomic.closeAllConnections();
    for (const x of this.sockets) x.destroy();
    for (const x of [...(this.servers ?? []), ...this.nets]) { x.close(); x.closeAllConnections(); }
    rmSync(this.root, { recursive: true, force: true });
  }
}
