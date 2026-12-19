// Compare key shell elements of the mockup and the panel: boxes (px) and computed styles.
// node compare.js <mockupBase> <panelBase> [screen ...]
//   mockupBase: http://127.0.0.1:8741/project   panelBase: http://127.0.0.1:8742
// Prints one table per screen; only differences are listed (> 2 px in a box, any difference in a style).
const { chromium } = require('playwright');
const { screens } = require('./screens');

const STYLES = ['fontSize', 'fontWeight', 'color', 'backgroundColor', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'borderTopWidth', 'borderTopColor', 'borderRadius'];

// first visible element that matches the selector; "text=" prefix = smallest element whose own text equals the string
const probe = ([sel]) => {
  const find = (root) => {
    if (sel.startsWith('text=')) {
      const t = sel.slice(5);
      const all = [];
      const walk = (r) => { for (const e of r.querySelectorAll('*')) { all.push(e); if (e.shadowRoot) walk(e.shadowRoot); } };
      walk(root);
      return all.filter(e => [...e.childNodes].some(n => n.nodeType === 3 && n.textContent.trim() === t) && e.getBoundingClientRect().width > 0)[0];
    }
    return [...root.querySelectorAll(sel)].find(e => e.getBoundingClientRect().width > 0);
  };
  const el = find(document);
  if (!el) return null;
  const r = el.getBoundingClientRect(), cs = getComputedStyle(el);
  const o = { x: r.x, y: r.y, w: r.width, h: r.height };
  for (const k of ['fontSize', 'fontWeight', 'color', 'backgroundColor', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'columnGap', 'borderTopWidth', 'borderTopColor', 'borderRadius']) o[k] = cs[k];
  return o;
};

(async () => {
  const [mBase, pBase, ...only] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'msedge' });
  let bad = 0;
  for (const s of screens) {
    if (only.length && !only.includes(s.name)) continue;
    const out = {};
    for (const side of ['m', 'p']) {
      const page = await browser.newPage({ viewport: { width: s.w, height: s.h || 1080 } });
      await page.goto(side === 'm' ? `${mBase}/${s.mockup}` : `${pBase}/${s.panel}`);
      await page.waitForTimeout(side === 'm' ? 8000 : 3000);
      if (s.act && s.act[side]) { await s.act[side](page); await page.waitForTimeout(800); }
      out[side] = [];
      for (const it of s.items) out[side].push(await page.evaluate(probe, [it[side]]));
      for (const sh of s.shots || [])
        await page.screenshot({ path: `shots/${sh.name}-${side === 'm' ? 'mockup' : 'panel'}.png`, clip: sh.clip });
      await page.close();
    }
    console.log(`\n== ${s.name} (${s.w}x${s.h || 1080})`);
    s.items.forEach((it, i) => {
      const a = out.m[i], b = out.p[i], diffs = [];
      if (!a || !b) { diffs.push(!a ? 'missing in mockup' : 'missing in panel'); }
      else {
        for (const k of ['x', 'y', 'w', 'h']) if (Math.abs(a[k] - b[k]) > 2) diffs.push(`${k}: ${a[k].toFixed(1)} -> ${b[k].toFixed(1)}`);
        for (const k of STYLES) if (a[k] !== b[k]) diffs.push(`${k}: ${a[k]} -> ${b[k]}`);
      }
      if (diffs.length) { bad++; console.log(`- ${it.name}: ${diffs.join('; ')}`); }
    });
  }
  console.log(`\n${bad} element(s) differ`);
  await browser.close();
})();
