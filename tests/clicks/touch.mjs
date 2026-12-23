// Fingers and eyes for the live screen, for the tests with the pretended desktop and for those on real Windows.
import { sleep } from './stage.mjs';
export const until = async (what, look, ms = 15_000) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(80)) if (await look()) return; throw new Error(`Never came: ${what}`); };
/** The colour at a point of the PC's screen, as the phone has drawn it. */
export const pixel = (s, x, y) => s.page.evaluate(([px, py]) => { const c = document.querySelector('.surface canvas'); return c && c.width > px ? [...c.getContext('2d').getImageData(px, py, 1, 1).data] : [0, 0, 0, 0]; }, [x, y]);
export const near = (a, b, d = 6) => a.slice(0, 3).every((v, i) => Math.abs(v - b[i]) <= d);
/** Where a point of the PC lies on the glass now. */
export const glass = (s, x, y) => s.page.evaluate(([px, py]) => { const c = document.querySelector('.surface canvas'), m = new DOMMatrix(getComputedStyle(c).transform), p = m.transformPoint(new DOMPoint(px, py)); return [p.x, p.y]; }, [x, y]);
/** Fingers. Each step: how many milliseconds later, and where every finger is. An empty place means it is lifted. */
export const fingers = (s, steps) => s.page.evaluate(async (all) => {
  const t = document.querySelector('.surface'), box = t.getBoundingClientRect(), here = new Map();
  const say = (type, id, [x, y]) => t.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, pointerId: id, pointerType: 'touch', isPrimary: id === 1, clientX: box.left + x, clientY: box.top + y, button: 0, buttons: 1 }));
  for (const [wait, ...places] of all) {
    await new Promise((r) => setTimeout(r, wait));
    places.forEach((p, i) => { const id = i + 1; if (p && !here.has(id)) say('pointerdown', id, p); else if (p) say('pointermove', id, p); else if (here.has(id)) say('pointerup', id, here.get(id)); if (p) here.set(id, p); else here.delete(id); });
  }
}, steps);
export const tapAt = async (s, x, y) => { const p = await glass(s, x, y); await fingers(s, [[0, p], [60, null]]); };
export const tool = (s, name) => s.page.getByRole('button', { name, exact: true }).tap();
