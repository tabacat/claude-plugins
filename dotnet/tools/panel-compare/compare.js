// Compare key shell elements of the mockup and the panel: boxes (px) and computed styles.
// node compare.js <mockupBase> <panelBase> [screen ...]
//   mockupBase: http://127.0.0.1:8741/project   panelBase: http://127.0.0.1:8742
// Prints one table per screen; only differences are listed (> 2 px in a box, any difference in a style).
const path = require('path');
const { chromium } = require('playwright');
const { screens } = require('./screens');

const STYLES = ['fontFamily', 'fontSize', 'fontWeight', 'lineHeight', 'color', 'backgroundColor', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'rowGap', 'columnGap', 'borderTopWidth', 'borderTopColor', 'borderRadius', 'textDecorationLine', 'boxShadow', 'opacity', 'cursor', 'outlineStyle', 'outlineWidth', 'outlineOffset', 'outlineColor'];
// The mockup draws "Mona Sans" from the face installed on the machine, the panel ships "Mona Sans VF": the same
// family under two names (a known, documented difference), so the family is compared by its first name with "VF" dropped.
const family = (v) => String(v || '').split(',')[0].replace(/["']/g, '').replace(/\s+VF$/i, '').trim();

// first visible element that matches the selector; "text=" prefix = smallest element whose own text equals the string
// "box=<text>" climbs from that text to the nearest button/link/chip box (own background or border), so a button is
// compared as a whole. A trailing "@n" picks the n-th match (0-based) when the same text occurs several times.
// An item may carry "rel" (a selector of the same kind): x/y are then reported relative to that element's top-left,
// so rows whose order differs (demo data) can still be compared by inner offsets.
const probe = ([sel0, rel]) => {
  const locate = (sel0) => {
  let sel = sel0, box = false, nth = 0;
  if (sel.startsWith('box=')) { box = true; sel = 'text=' + sel.slice(4); }
  const mm = /@(\d+)$/.exec(sel);
  if (mm) { nth = +mm[1]; sel = sel.slice(0, mm.index); }
  const climb = (e) => {
    if (!box) return e;
    for (let i = 0, c = e; c && i < 5; i++, c = c.parentElement) {
      const s = getComputedStyle(c);
      if (c.tagName === 'BUTTON' || c.tagName === 'A' || s.backgroundColor !== 'rgba(0, 0, 0, 0)' || s.borderTopWidth !== '0px') return c;
    }
    return e;
  };
  const find = (root) => {
    if (sel.startsWith('text=')) {
      const t = sel.slice(5);
      const all = [];
      const walk = (r) => { for (const e of r.querySelectorAll('*')) { all.push(e); if (e.shadowRoot) walk(e.shadowRoot); } };
      walk(root);
      return all.filter(e => [...e.childNodes].some(n => n.nodeType === 3 && n.textContent.trim() === t) && e.getBoundingClientRect().width > 0)[nth];
    }
    return [...root.querySelectorAll(sel)].filter(e => e.getBoundingClientRect().width > 0)[nth];
  };
  const f = find(document);
  return f && climb(f);
  };
  const el = locate(sel0);
  if (!el) return null;
  const r = el.getBoundingClientRect(), cs = getComputedStyle(el);
  const o = { x: r.x, y: r.y, w: r.width, h: r.height };
  if (rel) {
    const re = locate(rel);
    if (!re) return null;
    const rr = re.getBoundingClientRect();
    o.x -= rr.x; o.y -= rr.y;
  }
  for (const k of ['fontFamily', 'fontSize', 'fontWeight', 'lineHeight', 'color', 'backgroundColor', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'rowGap', 'columnGap', 'borderTopWidth', 'borderTopColor', 'borderRadius', 'textDecorationLine', 'boxShadow', 'opacity', 'cursor', 'outlineStyle', 'outlineWidth', 'outlineOffset', 'outlineColor']) o[k] = cs[k];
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
      for (const it of s.items) {
        // an item may bring its own state action ("pre": hover, focus, mouse down) whose mouse and focus are released right after the probe (DOM changes need an "undo" action)
        const pre = it.pre && it.pre[side];
        if (pre) { await pre(page); await page.waitForTimeout(300); }
        out[side].push(await page.evaluate(probe, [it[side], it.rel ? it.rel[side] : null]));
        if (pre) {
          await page.mouse.up().catch(() => {}); await page.mouse.move(2, 2);
          await page.evaluate(() => document.activeElement && document.activeElement.blur && document.activeElement.blur());
          if (it.undo && it.undo[side]) await it.undo[side](page);
        }
      }
      // a clip may differ per side ({ m, p }): a mockup component board draws the element elsewhere than the panel
      for (const sh of s.shots || []) {
        // a shot may hold states ("pre": hover one control and focus another) while it is taken
        if (sh.pre && sh.pre[side]) { await sh.pre[side](page); await page.waitForTimeout(300); }
        await page.screenshot({ path: path.join(__dirname, 'shots', `${sh.name}-${side === 'm' ? 'mockup' : 'panel'}.png`), clip: sh.clip[side] || sh.clip });
      }
      await page.close();
    }
    // several entries may share a screen name (one panel state each, e.g. the dialogs of one mockup board): "part" tells them apart
    console.log(`\n== ${s.name}${s.part ? ' / ' + s.part : ''} (${s.w}x${s.h || 1080})`);
    s.items.forEach((it, i) => {
      const a = out.m[i], b = out.p[i], diffs = [];
      if (!a || !b) { diffs.push(!a ? 'missing in mockup' : 'missing in panel'); }
      else {
        for (const k of ['x', 'y', 'w', 'h']) if (Math.abs(a[k] - b[k]) > 2) diffs.push(`${k}: ${a[k].toFixed(1)} -> ${b[k].toFixed(1)}`);
        for (const k of STYLES) {
          // "normal" (line height, gaps) is the browser default of an element the mockup never styled: it has no pixel value
          // to compare, the box heights above already show any real difference
          const same = k === 'fontFamily' ? family(a[k]) === family(b[k])
            : ['lineHeight', 'rowGap', 'columnGap'].includes(k) && (a[k] === 'normal' || b[k] === 'normal') ? true
            : a[k] === b[k];
          if (!same) diffs.push(`${k}: ${a[k]} -> ${b[k]}`);
        }
      }
      if (diffs.length) { bad++; console.log(`- ${it.name}: ${diffs.join('; ')}`); }
    });
  }
  console.log(`\n${bad} element(s) differ`);
  await browser.close();
})();
