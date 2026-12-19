// Measured fidelity audit of the aiflow panel against the frozen design (artifact «Панель aiflow — v2.2.0»).
// For each screen it renders the design file and the matching panel demo state in Edge (Playwright, 1920×1080),
// measures key element pairs (rect relative to a screen anchor + computed styles) and writes a diff:
//   node audit.mjs --design <folder with *.dc.html> --panel <demo panel url> [--screens a,b] [--out <dir>]
// The screen map is in screens.mjs; add entries there (selectors, panel URL, setup, route overrides).
import { chromium } from 'playwright';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { SCREENS } from './screens.mjs';

const TOL = 2;  // px: a geometry difference above this is reported
const TYPE = ['fontFamily', 'fontSize', 'fontWeight', 'lineHeight', 'color'];
const FILL = ['backgroundColor', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'rowGap', 'columnGap',
  'borderTopWidth', 'borderTopColor', 'borderBottomWidth', 'borderBottomColor', 'borderLeftWidth', 'borderLeftColor', 'borderTopLeftRadius', 'boxShadow'];

function args() {
  const a = process.argv.slice(2), o = {};
  for (let i = 0; i < a.length; i++) if (a[i].startsWith('--')) o[a[i].slice(2)] = a[i + 1] && !a[i + 1].startsWith('--') ? a[++i] : true;
  if (!o.design || !o.panel) {
    console.error('usage: node audit.mjs --design <dir> --panel <url> [--screens usage,settings,psettings] [--out out]');
    process.exit(2);
  }
  o.out = o.out || 'out';
  o.screens = o.screens ? String(o.screens).split(',') : Object.keys(SCREENS);
  return o;
}

// The design folder is served by the script itself: support.js loads the components by relative URL
function serve(dir) {
  const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css', '.png': 'image/png', '.svg': 'image/svg+xml' };
  const server = http.createServer((req, res) => {
    const rel = decodeURIComponent(new URL(req.url, 'http://x').pathname).replace(/^\/+/, '');
    const file = path.resolve(dir, rel);
    if (!file.startsWith(path.resolve(dir)) || !fs.existsSync(file) || fs.statSync(file).isDirectory()) { res.writeHead(404); return res.end(); }
    res.writeHead(200, { 'content-type': types[path.extname(file)] || 'application/octet-stream' });
    fs.createReadStream(file).pipe(res);
  });
  return new Promise(r => server.listen(0, '127.0.0.1', () => r({ server, url: `http://127.0.0.1:${server.address().port}/` })));
}

// Evaluated in the page: the prelude defines helpers' variables, each item is an expression giving an element
async function measure(page, prelude, anchor, items) {
  return page.evaluate(({ prelude, anchor, items, TYPE, FILL }) => {
    const h = {
      q: (s, r = document) => r.querySelector(s),
      qa: (s, r = document) => [...r.querySelectorAll(s)],
      // first element matching the selector whose text starts with the given text
      t: (s, text, r = document) => [...r.querySelectorAll(s)].find(e => e.textContent.trim().startsWith(text)) || null,
      // child by index path, negative from the end
      k: (e, ...ix) => ix.reduce((x, i) => x && x.children[i < 0 ? x.children.length + i : i], e),
    };
    let fns;
    try {
      fns = new Function('h', `with (h) { ${prelude || ''}\n return { anchor: () => (${anchor}), items: [${items.map(e => `() => (${e})`).join(',')}] }; }`)(h);
    } catch (e) { return { error: 'prelude: ' + e.message }; }
    const a = (() => { try { return fns.anchor(); } catch (e) { return null; } })();
    if (!a) return { error: 'anchor not found' };
    const ar = a.getBoundingClientRect();
    return {
      items: fns.items.map(f => {
        let el;
        try { el = f(); } catch (e) { return { error: e.message }; }
        if (!el) return { error: 'not found' };
        const r = el.getBoundingClientRect(), cs = getComputedStyle(el), st = {};
        for (const p of [...TYPE, ...FILL]) st[p] = cs[p];
        // boxes laid out inside: gaps matter only between two of them
        const n = [...el.childNodes].filter(c => c.nodeType === 1 ? getComputedStyle(c).display !== 'none' : c.nodeType === 3 && c.textContent.trim()).length;
        return { x: r.x - ar.x, y: r.y - ar.y, w: r.width, h: r.height, n, st, text: el.textContent.trim().slice(0, 40) };
      }),
    };
  }, { prelude, anchor, items, TYPE, FILL });
}

const norm = (p, v) => {
  if (v == null) return v;
  // the face that renders: the first family, without the variable-font suffix of the self-hosted file
  if (p === 'fontFamily') return v.split(',')[0].replace(/["']/g, '').replace(/\s+(VF|Variable)$/i, '').trim().toLowerCase();
  if (p === 'rowGap' || p === 'columnGap') return v === 'normal' ? '0px' : v;
  return v;
};

// differences of one pair: geometry keys from `g` (x, y, w, h), styles from `s` (type, fill)
function diff(pair, d, p) {
  const out = [];
  // absent on both sides (a forecast line, a note): the same state
  if (d.error && d.error === p.error) return [];
  if (d.error || p.error) return [{ prop: 'element', d: d.error || 'ok', p: p.error || 'ok' }];
  for (const k of pair.g || 'xywh') {
    const dv = Math.round(d[k] * 10) / 10, pv = Math.round(p[k] * 10) / 10;
    if (Math.abs(dv - pv) > TOL) out.push({ prop: k, d: dv, p: pv, delta: Math.round((pv - dv) * 10) / 10 });
  }
  const groups = (pair.s ?? '').split(',').filter(Boolean);
  const props = [...new Set(groups.flatMap(g => g === 'type' ? TYPE : g === 'fill' ? FILL : g === 'color' ? ['color', 'backgroundColor'] : []))];
  for (const prop of props) {
    // a border colour matters only when the border is drawn
    const side = prop.match(/^border(Top|Bottom|Left)Color$/);
    if (side && (d.st[`border${side[1]}Width`] === '0px' || p.st[`border${side[1]}Width`] === '0px')) continue;
    // line-height "normal" has no number to compare: the element height (h) shows its effect
    if (prop === 'lineHeight' && (d.st[prop] === 'normal' || p.st[prop] === 'normal')) continue;
    if ((prop === 'rowGap' || prop === 'columnGap') && d.n < 2 && p.n < 2) continue;
    if (norm(prop, d.st[prop]) !== norm(prop, p.st[prop])) out.push({ prop, d: d.st[prop], p: p.st[prop] });
  }
  return out;
}

async function wait(page, expr, ms = 15000) {
  if (!expr) return;
  await page.waitForFunction(expr, null, { timeout: ms });
}

// screenshot of the viewport, or of one element when the side has `shot` (an expression like the pairs')
async function shot(page, side, file) {
  if (!side.shot) return page.screenshot({ path: file });
  const el = await page.evaluateHandle(({ prelude, expr }) => {
    const h = {
      q: (s, r = document) => r.querySelector(s), qa: (s, r = document) => [...r.querySelectorAll(s)],
      t: (s, text, r = document) => [...r.querySelectorAll(s)].find(e => e.textContent.trim().startsWith(text)) || null,
      k: (e, ...ix) => ix.reduce((x, i) => x && x.children[i < 0 ? x.children.length + i : i], e),
    };
    return new Function('h', `with (h) { ${prelude || ''}\n return (${expr}); }`)(h);
  }, { prelude: side.prelude, expr: side.shot });
  await el.asElement().screenshot({ path: file });
}

async function run() {
  const o = args();
  fs.mkdirSync(o.out, { recursive: true });
  const { server, url: designUrl } = await serve(path.resolve(o.design));
  const browser = await chromium.launch({ channel: 'msedge' });
  const md = ['# Panel audit', '', `Tolerance ${TOL} px. Geometry is relative to the screen anchor. Only differences are listed.`, ''];
  const json = {};
  try {
    for (const id of o.screens) {
      const sc = SCREENS[id];
      if (!sc) { console.error('unknown screen ' + id); continue; }
      try { await screen(id, sc); } catch (e) {
        console.error(`${id}: ${e.message.split('\n')[0]}`);
        md.push(`## ${id}`, '', `Error: ${e.message.split('\n')[0]}`, '');
      }
    }
  } finally {
    await browser.close();
    server.close();
  }
  fs.writeFileSync(path.join(o.out, 'diff.md'), md.join('\n'));
  fs.writeFileSync(path.join(o.out, 'diff.json'), JSON.stringify(json, null, 1));
  console.log('written ' + path.join(o.out, 'diff.md'));

  async function screen(id, sc) {
    {
      const viewport = sc.viewport || { width: 1920, height: 1080 };
      // design
      let dRes = null;
      if (sc.design) {
        const ctx = await browser.newContext({ viewport: sc.design.viewport || viewport, bypassCSP: true, locale: 'ru-RU' });
        const page = await ctx.newPage();
        if (sc.design.routes) await sc.design.routes(page);
        await page.goto(designUrl + sc.design.file);
        // components load lazily: placeholders first, then the real markup
        await wait(page, sc.design.ready);
        await page.waitForTimeout(800);
        if (sc.design.setup) await sc.design.setup(page);
        await shot(page, sc.design, path.join(o.out, `${id}-design.png`));
        dRes = await measure(page, sc.design.prelude, sc.design.anchor, sc.pairs.map(x => x.d));
        await ctx.close();
      }
      // panel
      const ctx = await browser.newContext({ viewport: sc.panel.viewport || viewport, bypassCSP: true, locale: 'ru-RU' });
      const page = await ctx.newPage();
      if (sc.panel.routes) await sc.panel.routes(page);
      await page.goto(new URL(sc.panel.path, o.panel).toString());
      await wait(page, sc.panel.ready);
      if (sc.panel.setup) await sc.panel.setup(page);
      await page.waitForTimeout(600);
      // the URL fragment (#settings, #usage) is also an element id: goto scrolls to it, and sticky elements
      // are then measured from a scrolled page. Measure and shoot from the top, as the design is
      await page.evaluate(() => window.scrollTo(0, 0));
      await page.waitForTimeout(100);
      await shot(page, sc.panel, path.join(o.out, `${id}-panel.png`));
      const pRes = sc.pairs.length ? await measure(page, sc.panel.prelude, sc.panel.anchor, sc.pairs.map(x => x.p)) : { items: [] };
      await ctx.close();

      md.push(`## ${id}`, '');
      if (!dRes) { md.push('Panel only (no design file for this state): screenshot.', ''); return; }
      if (dRes.error || pRes.error) { md.push(`Error: design — ${dRes.error || 'ok'}, panel — ${pRes.error || 'ok'}`, ''); json[id] = { dRes, pRes }; return; }
      const rows = [];
      json[id] = sc.pairs.map((pair, i) => ({ name: pair.name, design: dRes.items[i], panel: pRes.items[i] }));
      sc.pairs.forEach((pair, i) => {
        for (const x of diff(pair, dRes.items[i], pRes.items[i])) rows.push(`| ${pair.name} | ${x.prop} | ${x.d} | ${x.p} | ${x.delta ?? ''} |`);
      });
      md.push(rows.length ? '| element | property | design | panel | Δ |\n| --- | --- | --- | --- | --- |\n' + rows.join('\n') : 'No differences.', '');
      console.log(`${id}: ${rows.length} differences`);
    }
  }
}

run().catch(e => { console.error(e); process.exit(1); });
