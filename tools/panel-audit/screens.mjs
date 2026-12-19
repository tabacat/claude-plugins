// Screen map of the audit: design file ↔ panel URL, readiness, setup, route overrides and element pairs.
// A pair: { name, d: <expression in the design page>, p: <expression in the panel page>, g: geometry keys (xywh),
// s: style groups (type, fill, color) }. Expressions use q(sel, root), qa(sel, root), t(sel, text, root), k(el, ...i)
// and the variables of the side's prelude. Geometry is relative to the side's anchor.
import { limits, usage, LIMITS_DEFAULT, LIMITS_HOT, LIMITS_NONE } from './data.mjs';

// ---------- route overrides: the panel shows the design's data; the demo server stays as it is ----------
async function routeState(page, mutate) {
  await page.route('**/api/state*', async route => {
    const r = await route.fetch();
    const j = await r.json();
    mutate(j);
    await route.fulfill({ response: r, json: j });
  });
}
async function routeUsage(page, hold) {
  // hold: the answer never comes — the loading state of the window
  await page.route('**/api/usage*', route => hold ? undefined : route.fulfill({ json: usage() }));
}
async function routeMachine(page, mutate) {
  await page.route('**/api/action', async route => {
    const body = route.request().postDataJSON() || {};
    if (body.action !== 'get_machine_settings') return route.continue();
    const r = await route.fetch();
    const j = await r.json();
    mutate(j);
    await route.fulfill({ response: r, json: j });
  });
}
// UsageLimits.dc.html in its wide mode (as UsageScreen imports it) with the given providers instead of its defaults
async function routeDesignLimits(page, providers) {
  await page.route('**/UsageLimits.dc.html', async route => {
    const r = await route.fetch();
    let html = await r.text();
    html = html.replace('"wide":{"editor":"boolean","default":false}', '"wide":{"editor":"boolean","default":true}');
    if (providers) html = html.replace('const providers = this.props.providers || [', `const providers = this.props.providers || ${JSON.stringify(providers)} || [`);
    await route.fulfill({ response: r, body: html, headers: { ...r.headers(), 'content-type': 'text/html; charset=utf-8' } });
  });
}

// ---------- limit cards (wide UsageLimits ↔ .lcards of the usage window) ----------
const CARDS_D = `const C1 = q('section[aria-label="Лимиты Claude"]'), C2 = q('section[aria-label="Лимиты opencode"]'), G = C1.parentElement;
  const W = (c, i) => k(c, i + 2) && k(c, i + 2).tagName === 'DIV' ? k(c, i + 2) : null;`;
const CARDS_P = `const G = q('#upage .lcards'), C1 = k(G, 0), C2 = k(G, 1);
  const W = (c, i) => qa('.lwin', c)[i] || null;`;
function cardPairs(windows = [2, 3]) {
  const out = [];
  [['claude', 'C1'], ['opencode', 'C2']].forEach(([n, c], ci) => {
    out.push(
      { name: `${n} card`, d: c, p: c, s: 'fill' },
      { name: `${n} head`, d: `k(${c}, 0)`, p: `q('.lch', ${c})`, s: 'fill' },
      { name: `${n} name`, d: `q('h3', ${c})`, p: `q('h3', ${c})`, g: 'xyh', s: 'type' },
      { name: `${n} plan`, d: `k(${c}, 0, 1)`, p: `q('.lplan', ${c})`, g: 'xyh', s: 'type' },
      { name: `${n} status`, d: `k(${c}, 0, 2)`, p: `q('.lst', ${c})`, g: 'yh', s: 'type' },
      { name: `${n} verdict`, d: `k(${c}, 1)`, p: `q('.lverd', ${c})`, g: 'xywh', s: 'type,fill' },
      { name: `${n} note`, d: `q(':scope > span', ${c})`, p: `q('.lnote', ${c})`, g: 'xyh', s: 'type' },
    );
    for (let i = 0; i < windows[ci]; i++) {
      const w = `W(${c}, ${i})`, l = `${n} w${i + 1}`;
      out.push(
        { name: `${l} row`, d: w, p: w, s: 'fill' },
        { name: `${l} label`, d: `k(${w}, 0, 0)`, p: `q('.wl', ${w})`, g: 'xyh', s: 'type' },
        { name: `${l} reset`, d: `k(${w}, 0, 1)`, p: `q('.wres', ${w})`, g: 'xyh', s: 'type' },
        { name: `${l} forecast`, d: `k(${w}, 0, 2)`, p: `q('.wfc', ${w})`, g: 'xyh', s: 'type' },
        { name: `${l} bar`, d: `k(${w}, 1, 0)`, p: `q('.lbar', ${w})`, s: 'fill' },
        { name: `${l} fill`, d: `k(${w}, 1, 0, 0)`, p: `q('.lbar .f', ${w})`, s: 'fill' },
        { name: `${l} goal mark`, d: `k(${w}, 1, 0, 1)`, p: `q('.lbar .tk', ${w})`, s: 'fill' },
        { name: `${l} goal label`, d: `k(${w}, 1, 1, 0)`, p: `q('.lcap span', ${w})`, g: 'yh', s: 'type' },
        { name: `${l} percent`, d: `k(${w}, 2)`, p: `q('.wp', ${w})`, s: 'type' },
      );
    }
  });
  return out;
}

const PANEL_USAGE_READY = `document.querySelector('#upage .ut tr.up') && document.querySelector('#upage .lcard')`;
const DESIGN_LIMITS_READY = `document.querySelector('section[aria-label="Лимиты Claude"] [role=img]')`;

function limitsScreen(providers) {
  return {
    design: { file: 'project/UsageLimits.dc.html',
      // the page has no padding: 1176 px gives two cards of 580 px with the 16 px gap, as .lcards at 1920×1080
      // (1920 − left column 312 − steps column 384 − board padding 2×24)
      viewport: { width: 1176, height: 900 }, ready: DESIGN_LIMITS_READY, routes: (page) => routeDesignLimits(page, providers),
      prelude: CARDS_D, anchor: 'G', shot: 'G' },
    panel: { path: '/?demo=board#usage', ready: PANEL_USAGE_READY, prelude: CARDS_P, anchor: 'G', shot: 'G',
      routes: async (page) => { await routeState(page, s => { s.limits = limits(providers); }); await routeUsage(page); } },
    pairs: cardPairs([providers[0].windows.length, providers[1].windows.length]),
  };
}

export const SCREENS = {
  // ---------- Usage window (BoardSplitUsage, UsageScreen) ----------
  usage: {
    design: { file: 'project/BoardSplitUsage.dc.html', ready: `document.querySelector('main table tbody tr td button') && ${DESIGN_LIMITS_READY}`,
      prelude: `const M = q('main'), R = q('h1', M).closest('div[style*="max-width"]');
        ${CARDS_D}
        const TOK = q('section[aria-label="Расход токенов"]', R), PER = q('[role=radiogroup]', TOK), TILES = k(TOK, 1), TB = q('table', TOK), BODY = q('tbody', TB);`,
      anchor: 'R' },
    panel: { path: '/?demo=board#usage', ready: PANEL_USAGE_READY,
      prelude: `const R = q('#upage');
        ${CARDS_P}
        const PER = q('.uper', R), TILES = q('.utiles', R), TB = q('.ut', R), BODY = q('tbody', TB);`,
      anchor: 'R',
      routes: async (page) => { await routeState(page, s => { s.limits = limits(LIMITS_DEFAULT); }); await routeUsage(page); } },
    pairs: [
      { name: 'header', d: 'k(R, 0)', p: `q('.uhead', R)`, s: 'fill' },
      { name: 'title', d: `q('h1', R)`, p: `q('.uhead h1', R)`, g: 'xyh', s: 'type' },
      { name: 'updated at', d: 'k(R, 0, -1)', p: `q('.uhead .upd', R)`, g: 'yh', s: 'type' },
      { name: 'limits heading', d: `q('section[aria-label="Лимиты"] h2', R)`, p: `q('h2.usec', R)`, g: 'xyh', s: 'type' },
      { name: 'limit cards', d: 'G', p: 'G', s: 'fill' },
      { name: 'claude card', d: 'C1', p: 'C1', s: 'fill' },
      { name: 'opencode card', d: 'C2', p: 'C2', s: 'fill' },
      { name: 'tokens header', d: 'k(TOK, 0)', p: `q('.usech', R)`, s: 'fill' },
      { name: 'tokens heading', d: `q('h2', TOK)`, p: `q('.usech h2', R)`, g: 'xyh', s: 'type' },
      { name: 'period switch', d: 'PER', p: 'PER', s: 'fill' },
      { name: 'period on', d: 'k(PER, 0)', p: 'k(PER, 0)', s: 'type,fill' },
      { name: 'period off', d: 'k(PER, 1)', p: 'k(PER, 1)', s: 'type,fill' },
      { name: 'tiles', d: 'TILES', p: 'TILES', s: 'fill' },
      { name: 'tile 1', d: 'k(TILES, 0)', p: 'k(TILES, 0)', s: 'fill' },
      { name: 'tile 4', d: 'k(TILES, 3)', p: 'k(TILES, 3)', s: 'fill' },
      { name: 'tile label', d: 'k(TILES, 0, 0)', p: `q('.tl', k(TILES, 0))`, g: 'xyh', s: 'type' },
      { name: 'tile value', d: 'k(TILES, 0, 1)', p: `q('.tv', k(TILES, 0))`, g: 'xyh', s: 'type' },
      { name: 'tile sub', d: 'k(TILES, 0, 2)', p: `q('.ts', k(TILES, 0))`, g: 'xyh', s: 'type' },
      { name: 'table box', d: 'TB.parentElement', p: 'TB.parentElement', s: 'fill' },
      { name: 'th first', d: `q('th', TB)`, p: `q('th', TB)`, s: 'type,fill' },
      { name: 'th model', d: `q('th:nth-child(2)', TB)`, p: `q('th:nth-child(2)', TB)`, s: 'type' },
      { name: 'th cost', d: `q('th:last-child', TB)`, p: `q('th:last-child', TB)`, s: 'type' },
      { name: 'project row', d: 'k(BODY, 0)', p: `q('tr.up', BODY)`, s: 'fill' },
      { name: 'project cell', d: 'k(BODY, 0, 0)', p: `q('tr.up td', BODY)`, s: 'type,fill' },
      { name: 'project chevron', d: `q('button span', k(BODY, 0, 0))`, p: `q('tr.up .chev', BODY)`, g: 'xy', s: 'type' },
      { name: 'project models', d: 'k(BODY, 0, 1)', p: `k(q('tr.up', BODY), 1)`, s: 'type' },
      { name: 'task cell', d: 'k(BODY, 1, 0)', p: `q('tr.ur td', BODY)`, s: 'type,fill' },
      { name: 'task model', d: 'k(BODY, 1, 1)', p: `k(q('tr.ur', BODY), 1)`, s: 'type' },
      { name: 'task number', d: 'k(BODY, 1, 3)', p: `k(q('tr.ur', BODY), 3)`, s: 'type' },
      { name: 'task cost', d: 'k(BODY, 1, -1)', p: `k(q('tr.ur', BODY), -1)`, s: 'type' },
      { name: 'review cell', d: 'k(BODY, 2, 0)', p: `q('tr.ur.rv td', BODY)`, s: 'type' },
      { name: 'review model', d: 'k(BODY, 2, 1)', p: `k(q('tr.ur.rv', BODY), 1)`, s: 'type' },
      { name: 'total cell', d: 'k(BODY, -1, 0)', p: `q('tr.usum td', BODY)`, s: 'type,fill' },
      { name: 'total cost', d: 'k(BODY, -1, -1)', p: `k(q('tr.usum', BODY), -1)`, s: 'type' },
      { name: 'note', d: 'k(TOK, -1)', p: `q('.unote', R)`, s: 'type' },
    ],
  },
  'usage-limits': limitsScreen(LIMITS_DEFAULT),
  // the states of UsageLimitsStates (hot, no data) in the wide cards of the usage window
  'usage-limits-hot': limitsScreen(LIMITS_HOT),
  'usage-limits-none': limitsScreen(LIMITS_NONE),
  'usage-loading': {
    design: null,
    panel: { path: '/?demo=board#usage', ready: `document.querySelector('#upage .ut td.uempty')`,
      routes: async (page) => { await routeState(page, s => { s.limits = limits(LIMITS_DEFAULT); }); await routeUsage(page, true); } },
    pairs: [],
  },

  // ---------- Settings (BoardSplitSettings, SettingsScreen) ----------
  settings: {
    design: { file: 'project/BoardSplitSettings.dc.html', ready: `document.querySelector('main section[aria-labelledby="st-lim"] input[type=radio]')`,
      prelude: `const M = q('main'), NAV = q('nav[aria-label="Разделы настроек"]', M), R = NAV.parentElement, MAIN = k(R, 1);
        const S = (id) => q('section[aria-labelledby="' + id + '"]', M), LG = k(S('st-lim'), 1);`,
      anchor: 'R' },
    panel: { path: '/?demo=board#settings', ready: `document.querySelector('#stocbtn').textContent && document.querySelector('#plugrows').children.length && document.querySelector('#vertext').textContent`,
      prelude: `const R = q('#settings'), NAV = q('#stnav'), MAIN = q('.st-main', R);
        const S = (id) => q('#' + id), LG = q('.st-grid', S('st-lim'));`,
      anchor: 'R' },
    pairs: [
      { name: 'nav', d: 'NAV', p: 'NAV', s: 'fill' },
      { name: 'nav item current', d: 'k(NAV, 0)', p: 'k(NAV, 0)', s: 'type,fill' },
      { name: 'nav item', d: 'k(NAV, 1)', p: 'k(NAV, 1)', s: 'type,fill' },
      { name: 'nav badge', d: 'k(NAV, 3, 1)', p: 'k(NAV, 3, 1)', s: 'type,fill' },
      { name: 'main column', d: 'MAIN', p: 'MAIN', s: 'fill' },
      { name: 'title', d: 'k(MAIN, 0, 0)', p: `q('.st-head h1')`, g: 'xyh', s: 'type' },
      { name: 'title hint', d: 'k(MAIN, 0, 1)', p: `q('.st-head span')`, g: 'xyh', s: 'type' },
      { name: 'general card', d: `S('st-gen')`, p: `S('st-gen')`, s: 'fill' },
      { name: 'general heading', d: `q('h2', S('st-gen'))`, p: `q('h2', S('st-gen'))`, s: 'type' },
      { name: 'language label', d: `q('label', S('st-gen'))`, p: `q('label', S('st-gen'))`, s: 'type' },
      { name: 'language select', d: `q('select', S('st-gen'))`, p: `q('select', S('st-gen'))`, s: 'type,fill' },
      { name: 'language hint', d: `k(S('st-gen'), 1, 3)`, p: `k(q('.st-grid', S('st-gen')), 3)`, g: 'xyh', s: 'type' },
      { name: 'version card', d: `S('st-ver')`, p: `S('st-ver')`, s: 'fill' },
      { name: 'version line', d: `k(S('st-ver'), 1)`, p: `q('#verrow')`, s: 'fill' },
      { name: 'version text', d: `k(S('st-ver'), 1, 0)`, p: `q('.st-ver')`, g: 'xyh', s: 'type' },
      { name: 'update button', d: `q('button', k(S('st-ver'), 1))`, p: `q('#verupd')`, g: 'yh', s: 'type,fill' },
      { name: 'whats new link', d: `q('a', k(S('st-ver'), 1))`, p: `q('#verlink')`, g: 'yh', s: 'type' },
      { name: 'version hint', d: `k(S('st-ver'), 2)`, p: `q('#verhint')`, g: 'xyh', s: 'type' },
      { name: 'plugins', d: `k(S('st-ver'), 3)`, p: `q('#plugrows')`, g: 'xw', s: 'fill' },
      { name: 'plugin row', d: `k(S('st-ver'), 3, 0)`, p: `k(q('#plugrows'), 0)`, g: 'xwh', s: 'fill' },
      { name: 'plugin title', d: `k(S('st-ver'), 3, 0, 0, 0)`, p: `q('#plugrows .st-ptitle')`, g: 'xh', s: 'type' },
      { name: 'plugin state', d: `k(S('st-ver'), 3, 0, 0, 1)`, p: `q('#plugrows .st-pstate')`, g: 'xh', s: 'type' },
      { name: 'plugin button', d: `k(S('st-ver'), 3, 0, 1)`, p: `q('#plugrows button')`, g: 'h', s: 'type,fill' },
      { name: 'node card', d: `S('st-node')`, p: `S('st-node')`, g: 'xw', s: 'fill' },
      { name: 'console card', d: `S('st-con')`, p: `S('st-con')`, g: 'xwh', s: 'fill' },
      { name: 'console heading row', d: `k(S('st-con'), 0)`, p: `q('.st-h2row', S('st-con'))`, g: 'xwh', s: 'fill' },
      { name: 'console new', d: `k(S('st-con'), 0, 1)`, p: `q('.st-new', S('st-con'))`, g: 'h', s: 'type' },
      { name: 'open option on', d: `q('[role=radio]', S('st-con'))`, p: `q('.st-opt', S('st-con'))`, g: 'xwh', s: 'type,fill' },
      { name: 'open option off', d: `qa('[role=radio]', S('st-con'))[1]`, p: `qa('.st-opt', S('st-con'))[1]`, g: 'xwh', s: 'type,fill' },
      { name: 'option dot on', d: `k(q('[role=radio]', S('st-con')), 0)`, p: `q('.st-odot', S('st-con'))`, g: 'wh', s: 'fill' },
      { name: 'option dot off', d: `k(qa('[role=radio]', S('st-con'))[1], 0)`, p: `qa('.st-odot', S('st-con'))[1]`, g: 'wh', s: 'fill' },
      { name: 'option label', d: `k(q('[role=radio]', S('st-con')), 1, 0)`, p: `q('.st-olabel', S('st-con'))`, g: 'h', s: 'type' },
      { name: 'option hint', d: `k(q('[role=radio]', S('st-con')), 1, 1)`, p: `q('.st-opt .st-hint', S('st-con'))`, g: 'h', s: 'type' },
      { name: 'keep tabs', d: `q(':scope > label', S('st-con'))`, p: `q(':scope > label', S('st-con'))`, g: 'xwh', s: 'type' },
      { name: 'keep checkbox', d: `q('input', S('st-con'))`, p: `q('#stkeep')`, g: 'wh' },
      { name: 'limits card', d: `S('st-lim')`, p: `S('st-lim')`, g: 'xwh', s: 'fill' },
      { name: 'limits grid', d: 'LG', p: 'LG', g: 'xwh', s: 'fill' },
      { name: 'claude label', d: 'k(LG, 0)', p: 'k(LG, 0)', g: 'wh', s: 'type' },
      { name: 'claude source', d: 'k(LG, 1)', p: `q('#stlimclaude')`, g: 'h', s: 'type' },
      { name: 'claude fetched', d: 'k(LG, 1, 0)', p: `q('#stlimclaude .st-ok')`, g: 'h', s: 'type' },
      { name: 'opencode label', d: 'k(LG, 2)', p: 'k(LG, 2)', g: 'wh', s: 'type' },
      { name: 'opencode row', d: 'k(LG, 3)', p: 'k(LG, 3)', g: 'wh', s: 'fill' },
      { name: 'opencode source', d: 'k(LG, 3, 0)', p: `q('#stlimoc')`, g: 'h', s: 'type' },
      { name: 'opencode state', d: 'k(LG, 3, 1)', p: `q('#stocstate')`, g: 'h', s: 'type' },
      { name: 'opencode key button', d: `q('button', k(LG, 3))`, p: `q('#stocbtn')`, g: 'h', s: 'type,fill' },
      { name: 'warn label', d: `q('label[for=st-warn]')`, p: `q('label[for=stwarn]')`, g: 'wh', s: 'type' },
      { name: 'warn select', d: `q('#st-warn')`, p: `q('#stwarn')`, g: 'wh', s: 'type,fill' },
      { name: 'warn hint', d: `q('label[for=st-warn]').nextElementSibling.lastElementChild`, p: `q('label[for=stwarn]').nextElementSibling.lastElementChild`, g: 'h', s: 'type' },
      { name: 'pace label', d: `t('span', 'Темп выше цели', LG)`, p: `t('.st-lbl', 'Темп выше цели', LG)`, g: 'wh', s: 'type' },
      { name: 'pace check', d: `t('span', 'Темп выше цели', LG).nextElementSibling`, p: `t('.st-lbl', 'Темп выше цели', LG).nextElementSibling`, g: 'h', s: 'type' },
      { name: 'exhausted label', d: `t('span', 'Исчерпан лимит', LG)`, p: `t('.st-lbl', 'Исчерпан лимит', LG)`, g: 'wh', s: 'type' },
      { name: 'exhausted options', d: `t('span', 'Исчерпан лимит', LG).nextElementSibling`, p: `t('.st-lbl', 'Исчерпан лимит', LG).nextElementSibling`, g: 'h', s: 'fill' },
      { name: 'exhausted option', d: `q('input[type=radio]', LG).parentElement`, p: `q('input[type=radio]', LG).parentElement`, g: 'h', s: 'type' },
      { name: 'exhausted radio', d: `q('input[type=radio]', LG)`, p: `q('input[type=radio]', LG)`, g: 'wh' },
    ],
  },
  // Settings without the opencode key: the design's «Сменить ключ» toggles to its no-key state, the panel gets
  // opencode_key_set: false from a route override of get_machine_settings
  'settings-nokey': {
    design: { file: 'project/BoardSplitSettings.dc.html', ready: `document.querySelector('main section[aria-labelledby="st-lim"] input[type=radio]')`,
      setup: async (page) => { await page.locator('main section[aria-labelledby="st-lim"] button').click(); await page.waitForTimeout(300); },
      prelude: `const M = q('main'), R = q('nav[aria-label="Разделы настроек"]', M).parentElement, LG = k(q('section[aria-labelledby="st-lim"]', M), 1);`,
      anchor: 'R', shot: `q('section[aria-labelledby="st-lim"]', M)` },
    panel: { path: '/?demo=board#settings', ready: `document.querySelector('#stocbtn').textContent === 'Указать ключ'`,
      prelude: `const R = q('#settings'), LG = q('#st-lim .st-grid');`, anchor: 'R', shot: `q('#st-lim')`,
      routes: (page) => routeMachine(page, j => { j.opencode_key_set = false; }) },
    pairs: [
      { name: 'opencode row', d: 'k(LG, 3)', p: 'k(LG, 3)', g: 'xyh', s: 'fill' },
      { name: 'opencode state', d: 'k(LG, 3, 1)', p: `q('#stocstate')`, g: 'xyh', s: 'type' },
      { name: 'opencode key button', d: `q('button', k(LG, 3))`, p: `q('#stocbtn')`, g: 'yh', s: 'type,fill' },
    ],
  },

  // ---------- project settings (gear dialog, ProjectSettings) ----------
  psettings: {
    design: { file: 'project/ProjectSettings.dc.html', ready: `document.querySelector('[role=dialog] #ps-ex') && document.querySelectorAll('[role=dialog] button').length >= 5`,
      prelude: `const R = q('[role=dialog]'), sec = (f) => q('label[for=' + f + ']', R).parentElement;`, anchor: 'R' },
    panel: { path: '/?demo=board', ready: `document.querySelector('[data-psettings]')`,
      setup: async (page) => {
        await page.evaluate(() => openProjSettings(document.querySelector('[data-psettings]').dataset.psettings));
        await page.waitForFunction(() => !document.querySelector('#psbody').hidden && document.querySelector('#rmsel').options.length);
      },
      prelude: `const R = q('#pset .pwin'), sec = (f) => q('label[for=' + f + ']', R).closest('.setting');`, anchor: 'R' },
    pairs: [
      { name: 'dialog', d: 'R', p: 'R', g: 'w', s: 'fill' },
      { name: 'head', d: 'k(R, 0)', p: `q('.dh', R)`, s: 'fill' },
      { name: 'title', d: `q('h2', R)`, p: `q('#psttl')`, g: 'xyh', s: 'type' },
      { name: 'close', d: `q('button[aria-label="Закрыть"]', R)`, p: `q('#psclose')`, s: 'fill' },
      { name: 'reviewer block', d: `sec('ps-rm')`, p: `sec('rmsel')`, g: 'xyw', s: 'fill' },
      { name: 'reviewer label', d: `q('label[for=ps-rm]')`, p: `q('label[for=rmsel]')`, s: 'type' },
      { name: 'reviewer select', d: `q('#ps-rm')`, p: `q('#rmsel')`, g: 'xyh', s: 'type,fill' },
      { name: 'reviewer save', d: `t('button', 'Сохранить', sec('ps-rm'))`, p: `q('#rmsave')`, g: 'ywh', s: 'type,fill' },
      { name: 'reviewer refresh', d: `t('button', 'Обновить', sec('ps-rm'))`, p: `q('#rmrefresh')`, g: 'ywh', s: 'type,fill' },
      { name: 'reviewer hint', d: `k(sec('ps-rm'), 2)`, p: `q('#rmhint')`, s: 'type' },
      { name: 'hint code', d: `q('code', sec('ps-rm'))`, p: `q('#rmhint code')`, g: 'h', s: 'type,fill' },
      { name: 'about block', d: `sec('ps-desc')`, p: `sec('projdesc')`, g: 'xyw', s: 'fill' },
      { name: 'about input', d: `q('#ps-desc')`, p: `q('#projdesc')`, s: 'type,fill' },
      { name: 'about save', d: `t('button', 'Сохранить', sec('ps-desc'))`, p: `q('#descsave')`, s: 'type,fill' },
      { name: 'about hint', d: `k(sec('ps-desc'), 2)`, p: `q('.hint', sec('projdesc'))`, s: 'type' },
      { name: 'tests block', d: `sec('ps-test')`, p: `sec('testcmd')`, g: 'xyw', s: 'fill' },
      { name: 'tests input', d: `q('#ps-test')`, p: `q('#testcmd')`, s: 'type,fill' },
      { name: 'coordinator block', d: `sec('ps-cm')`, p: `sec('cmodel')`, g: 'xw', s: 'fill' },
      { name: 'coordinator select', d: `q('#ps-cm')`, p: `q('#cmodel')`, g: 'xh', s: 'type,fill' },
      { name: 'search block', d: `sec('ps-ex')`, p: `sec('explorer')`, g: 'xw', s: 'fill' },
      { name: 'search select', d: `q('#ps-ex')`, p: `q('#explorer')`, g: 'xh', s: 'type,fill' },
    ],
  },
};
