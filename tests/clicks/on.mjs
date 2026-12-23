// What every click test shares: its own gateway, folder and phone, pictures, and the checks that nothing went wrong unseen.
import assert from 'node:assert/strict';
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { Stage, ENGINE, axeSource, sleep } from './stage.mjs';

const shots = process.env.SHOTS;
if (shots) mkdirSync(shots, { recursive: true });

/** In Safari's engine the screenshot tool itself adds a style, which our page rules refuse. Only that one message, only during the picture, is set aside. */
async function shot(s, name) {
  if (!shots) return;
  const before = s.faults.length;
  await s.page.screenshot({ path: join(shots, `${ENGINE}-${name}.png`), fullPage: true });
  await sleep(100);
  if (ENGINE === 'webkit') s.faults.splice(before, Infinity, ...s.faults.slice(before).filter((f) => !f.includes('Refused to apply a stylesheet')));
}

/** Nothing sticks out or is cut off, every button is big enough for a finger, and the page passes the accessibility rules. */
async function fits(s, where) {
  const bad = await s.page.evaluate(() => {
    const out = [], w = document.documentElement.clientWidth;
    if (document.documentElement.scrollWidth > w) out.push(`page is ${document.documentElement.scrollWidth} wide on ${w}`);
    for (const e of document.querySelectorAll('button, input, textarea:not(.typing), summary')) {
      if (e.hidden) continue;
      const r = e.getBoundingClientRect(); if (r.height < 44) out.push(`${e.textContent} is only ${r.height} high`);
      if (r.right > w + 0.5 || r.left < -0.5) out.push(`${e.textContent} sticks out`);
    }
    for (const e of document.querySelectorAll('h1, h2, p, span, b, li')) if (e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).display !== 'inline') out.push(`${e.textContent} is cut`);
    return out;
  });
  assert.deepEqual(bad, [], where);
  await s.page.evaluate((src) => { (0, eval)(src); }, axeSource).catch(() => {});
  if (!(await s.page.evaluate(() => 'axe' in window))) throw new Error('axe did not load');
  const r = await s.page.evaluate(() => window.axe.run(document, { resultTypes: ['violations'] }));
  assert.deepEqual(r.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target).join(', ')}`), [], where);
}

/** options.faults: a fault this test provokes on purpose, so the gateway may report that one and no other. options.page: the same for what the browser says about it. */
export const on = (test) => ({ shot, fits, on: (name, work, options = {}) => {
  test(name, { timeout: 90_000 }, async () => {
    const s = await Stage.start(options);
    try {
      await work(s);
      assert.deepEqual(s.faults.filter((f) => !options.page?.test(f)), [], 'the page reported faults');
      assert.deepEqual(s.otherHosts, [], 'the page talked to another place');
      const reported = s.said.split(/^(?=\w+: )/m).filter((x) => /^(fail|crit):/.test(x) && !options.faults?.test(x));
      assert.deepEqual(reported, [], 'the gateway reported faults');
    } catch (e) {
      if (/^(fail|crit):/m.test(s.said)) console.log(`The gateway said:\n${s.said.slice(-3000)}`);
      if (shots) await s.page.screenshot({ path: join(shots, `FAILED-${ENGINE}-${name.replace(/\W+/g, '-')}.png`) }).catch(() => {});
      throw e;
    } finally { await s.stop(); }
  });
} });
