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

// ---------- session console (BoardSplitConsole*, BoardSplitCoordinator, SessionConsole, SessionConsoleStates) ----------
// The design draws the console in the right column of BoardSplit (a tab of the aside) or as SessionConsole alone;
// the panel's console is #cbody inside aside#steps. The demo panel (/?demo=console) has the tasks of DemoFixture.
const CON_D = `const A = q('aside#steps'), TL = q('[role=tablist]', A), S = q('section[aria-label^="Консоль сессии"]', A);`;
const CON_P = `const A = q('#steps'), TL = q('.stabs', A), S = q('#cbody');`;
const CON_PARTS_D = `const H = k(S, 0), TAB = q('[role=tab][aria-selected=true]', TL) && q('[role=tab][aria-selected=true]', TL).parentElement,
  PK = q('button[aria-haspopup=listbox]', H), ACTS = k(H, -1), LOG = q('[role=log]', S), FOOT = k(S, -1);`;
const CON_PARTS_P = `const H = q('#chead'), TAB = q('.ctab.on', TL), PK = q('.cpickbtn', H), ACTS = q('.cacts', H), LOG = q('#clog'), FOOT = q('#cfoot'), OUT = q('#ctext') && !q('#ctext').hidden && q('#ctext').offsetParent ? q('#ctext') : LOG;`;
const CON_READY_D = `document.querySelector('aside#steps section[aria-label^="Консоль сессии"] [role=log] > div')`;
const CON_READY_P = `document.querySelector('[data-act=open_session]') && document.querySelector('#coordbtn')`;

// The demo server keeps the terminals that earlier runs opened and the panel restores their tabs: close them first,
// so the tab strip holds only the console of the screen
async function closeTabs(page) {
  await page.waitForTimeout(700);
  await page.evaluate(() => document.querySelectorAll('#ctabs .cx').forEach(b => b.click()));
  await page.waitForTimeout(300);
}
// open the console of a task row in the demo panel; `more` goes on (pick a session, widen)
function openCon(task, more) {
  return async (page) => {
    await closeTabs(page);
    const sel = `[data-act=open_session][data-id="${task}"], [data-act=open_reviewer][data-id="${task}"], button.thead[data-id="${task}"]`;
    await page.waitForSelector(sel, { state: 'attached' });
    await page.evaluate((s) => document.querySelector(s).click(), sel);
    await page.waitForFunction(() => !document.querySelector('#cbody').hidden && document.querySelector('#chead .cstate'));
    await page.waitForTimeout(900);
    if (more) await more(page);
    await page.mouse.move(5, 5);  // no hover on the buttons
    await page.waitForTimeout(200);
  };
}
const openCoord = async (page) => {
  await closeTabs(page);
  await page.click('#coordbtn');
  await page.waitForFunction(() => !document.querySelector('#cbody').hidden && document.querySelector('#chead .cstate'));
  await page.waitForTimeout(900);
  await page.mouse.move(5, 5);
  await page.waitForTimeout(200);
};
const clickWide = async (page) => { await page.click('#chead [data-cact=wide]'); await page.waitForTimeout(400); };
const openPicker = async (page) => { await page.click('#chead .cpickbtn'); await page.waitForTimeout(300); };
// api-pagination-fix as the design's BoardSplit draws its session list: План, Обсуждение, Реализация, then the rounds
// (р1 ревью, р1 правки done; р2 ревью running). The demo has all of them except «Обсуждение», which is inserted here
function paginationRibbon(page) {
  return routeState(page, s => {
    for (const p of s.projects || []) for (const t of p.tasks || []) {
      if (t.id !== 'api-pagination-fix') continue;
      const items = t.session_steps.items, i = items.findIndex(x => x.role === 'planner');
      if (i < 0) continue;
      items.splice(i + 1, 0, { ...items[i], key: 'disc', sid: 'demo-disc', label: 'Обсуждение', step: items[i].step + 1 });
    }
  });
}

// the geometry of the console block: tab strip, header, body, input line
function conPairs({ tab = true, picker = true, stop = false, bar = false, foot = true, list = false, model = true } = {}) {
  const out = [];
  if (tab) out.push(
    { name: 'column', d: 'A', p: 'A', g: 'wh', s: 'fill' },
    { name: 'tab strip', d: 'TL', p: 'TL', g: 'xywh', s: 'fill' },
    // the count after «Текущие шаги» and the task name are data (13 steps / 8; the task of the demo): widths and the x of
    // what follows them are not compared where the text differs
    { name: 'steps tab', d: 'k(TL, 0)', p: `q('#stepstab')`, g: 'xyh', s: 'type,fill' },
    { name: 'console tab', d: 'TAB', p: 'TAB', g: 'yh', s: 'fill' },
    { name: 'tab button', d: 'k(TAB, 0)', p: 'k(TAB, 0)', g: 'yh', s: 'type' },
    { name: 'tab dot', d: 'k(TAB, 0, 0)', p: `q('.cdot', TAB)`, g: 'wh', s: 'fill' },
    { name: 'tab role', d: 'k(TAB, 0, -1)', p: `q('.r', TAB)`, g: 'yh', s: 'type' },
    { name: 'tab close', d: 'k(TAB, 1)', p: `q('.cx', TAB)`, g: 'ywh', s: 'fill' },
    { name: 'collapse button', d: 'k(TL, -1)', p: `q('#stepsrail')`, g: 'xywh' },
  );
  out.push(
    { name: 'console', d: 'S', p: 'S', g: tab ? 'xywh' : 'xw', s: 'fill' },
    { name: 'head', d: 'H', p: 'H', g: tab ? 'xywh' : 'xw', s: 'fill' },
    { name: 'head dot', d: 'k(H, 0)', p: `q('.cdot', H)`, g: 'xywh' },
    { name: 'task', d: 'k(H, 1)', p: `q('.ctask', H)`, g: 'xyh', s: 'type' },
  );
  if (picker) out.push(
    { name: 'picker', d: 'PK', p: 'PK', g: 'yh', s: 'type,fill' },
    { name: 'picker label', d: 'k(PK, 0)', p: `q('.pl', PK)`, g: 'yh', s: 'type' },
    { name: 'picker role', d: 'k(PK, 1)', p: `q('.pr', PK)`, g: 'yh', s: 'type' },
    { name: 'picker count', d: 'k(PK, 2)', p: `q('.pn', PK)`, g: 'yh', s: 'type' },
    { name: 'picker arrow', d: 'k(PK, 3)', p: `q('svg', PK)`, g: 'wh', s: 'color' },
    { name: 'state word', d: 'PK.nextElementSibling', p: `q('.cstate', H)`, g: 'yh', s: 'type' },
  ); else out.push(
    { name: 'role', d: 'k(H, 2)', p: `q('.crole, .cpickbtn', H)`, g: 'xyh', s: 'type' },
    { name: 'state word', d: 'k(H, 3)', p: `q('.cstate', H)`, g: 'yh', s: 'type' },
  );
  // the panel's «Вынести в окно» icon (a feature the design does not draw) widens the actions: the x of the group is
  // not compared, the buttons are measured from the right edge
  out.push({ name: 'actions', d: 'ACTS', p: 'ACTS', g: 'yh', s: 'fill' });
  if (stop) out.push({ name: 'interrupt', d: 'k(ACTS, 0)', p: `q('.cbtn', ACTS)`, g: 'wh', s: 'type,fill' });
  out.push(
    { name: 'wide button', d: 'k(ACTS, -1)', p: `q('[data-cact=wide]', ACTS)`, g: 'xywh', s: 'fill' },
    { name: 'wide icon', d: `q('svg', k(ACTS, -1))`, p: `q('svg', q('[data-cact=wide]', ACTS))`, g: 'xywh' },
  );
  if (list) out.push(
    { name: 'list', d: `q('[role=listbox]', S)`, p: `q('.cpick', S)`, g: 'xywh', s: 'fill' },
    { name: 'list group', d: `k(q('[role=listbox]', S), 0)`, p: `q('.cpick .pg')`, g: 'xywh', s: 'type,fill' },
    { name: 'list option', d: `k(q('[role=listbox]', S), 1)`, p: `q('.cpick .po')`, g: 'xywh', s: 'type,fill' },
    { name: 'list option dot', d: `k(q('[role=listbox]', S), 1, 0)`, p: `q('.cpick .po .cdot')`, g: 'xywh', s: 'fill' },
    { name: 'list option label', d: `k(q('[role=listbox]', S), 1, 1)`, p: `q('.cpick .po .pt')`, g: 'xyh', s: 'type' },
    { name: 'list open option', d: `q('[role=option][aria-selected=true]', S)`, p: `q('.cpick .po.on')`, g: 'xywh', s: 'type,fill' },
    { name: 'list open option meta', d: `k(q('[role=option][aria-selected=true]', S), -1)`, p: `q('.cpick .po.on .pm')`, g: 'yh', s: 'type' },
  );
  if (bar) out.push(
    { name: 'elsewhere bar', d: `q('[role=status]', S)`, p: `q('#cbar')`, g: 'xywh', s: 'type,fill' },
    { name: 'bar text', d: `k(q('[role=status]', S), 0)`, p: `q('#cbar .txt')`, g: 'xyh', s: 'type' },
    { name: 'take button', d: `q('button', q('[role=status]', S))`, p: `q('#cbar button')`, g: 'yh', s: 'type,fill' },
  );
  // what the eye sees as the output: #ctext (the transcript of a session without a terminal) covers #clog when it is shown.
  // The output's padding (12/14/8) is the inset of the terminal host in the panel, so the box is compared, not the padding
  // (the terminal draws on a canvas, so its text has no element to measure: its font, 14 px Cascadia Mono at line-height 1,
  // is listed in the PR as a deliberate difference)
  out.push({ name: 'output', d: 'LOG', p: `OUT`, g: 'xywh', s: 'color' });
  if (foot && foot !== 'none') out.push(
    { name: 'input block', d: 'FOOT', p: 'FOOT', g: 'xwh', s: 'fill' },
    // the line's own colour is the design's inherited #1c211d, which every text in it overrides: the hint is compared below
    { name: 'input line', d: 'k(FOOT, 0)', p: `q('.cin', FOOT)`, g: 'xwh', s: 'fill' },
    { name: 'input mark', d: 'k(FOOT, 0, 0)', p: `q('.gt', FOOT)`, g: 'xywh', s: 'type' },
    { name: 'input hint', d: 'k(FOOT, 0, 1)', p: `k(q('.cin', FOOT), 1)`, g: 'xwh', s: 'type' },
    ...(stop ? [{ name: 'input caret', d: 'k(FOOT, 0, 2)', p: `k(q('.cin', FOOT), 2)`, g: 'xywh', s: 'fill' }] : []),
    { name: 'meta', d: 'k(FOOT, 1)', p: `q('.cmeta', FOOT)`, g: 'xwh', s: 'type' },
    { name: 'meta session', d: 'k(FOOT, 1, -1)', p: `q('.cmeta .sid', FOOT)`, g: 'yh', s: 'type' },
  );
  if (foot && model) out.push(
    { name: 'meta model', d: 'k(FOOT, 1, 0)', p: `k(q('.cmeta', FOOT), 0)`, g: 'xyh', s: 'type' },
    // context share and cost with tokens: the spans after the model, in the mockup's order
    { name: 'meta context', d: 'k(FOOT, 1, 1)', p: `[...q('.cmeta', FOOT).querySelectorAll('span:not(.sid)')][1]`, g: 'xyh', s: 'type' },
    { name: 'meta cost', d: 'k(FOOT, 1, 2)', p: `[...q('.cmeta', FOOT).querySelectorAll('span:not(.sid)')][2]`, g: 'xyh', s: 'type' },
  );
  return out;
}
// a screen of BoardSplit with the console open ↔ the demo panel with the task's console open
function conScreen(file, openPanel, opts, designSetup, routes) {
  return {
    design: { file, ready: CON_READY_D, setup: designSetup, prelude: `${CON_D}\n${CON_PARTS_D}`, anchor: 'A', shot: 'A' },
    panel: { path: '/?demo=console', ready: CON_READY_P, setup: openPanel, routes, prelude: `${CON_P}\n${CON_PARTS_P}`, anchor: 'A', shot: 'A' },
    pairs: conPairs(opts),
  };
}
const designPicker = async (page) => { await page.click('section[aria-label^="Консоль сессии"] button[aria-haspopup=listbox]'); await page.waitForTimeout(300); };
// SessionConsoleStates: a card holds a SessionConsole of 560 px; the panel's column is 760 wide, so the grid of the
// design is widened to three columns of 760
const statesSetup = async (page) => {
  await page.evaluate(() => { const g = document.querySelector('div[style*="grid-template-columns"]'); g.style.width = 'auto'; g.style.gridTemplateColumns = 'repeat(3, 760px)'; });
  await page.waitForTimeout(300);
};
function statesScreen(card, openPanel, opts) {
  return {
    design: { file: 'project/SessionConsoleStates.dc.html', viewport: { width: 2400, height: 800 },
      ready: `document.querySelectorAll('section[aria-label^="Консоль сессии"] [role=log]').length === 3`, setup: statesSetup,
      prelude: `const S = qa('section[aria-label^="Консоль сессии"]')[${card}], TL = null;\n${CON_PARTS_D.replace("const H = k(S, 0), TAB = q('[role=tab][aria-selected=true]', TL) && q('[role=tab][aria-selected=true]', TL).parentElement,", 'const H = k(S, 0), TAB = null,')}`,
      anchor: 'S', shot: 'S' },
    panel: { path: '/?demo=console', ready: CON_READY_P, setup: openPanel, prelude: `const S = q('#cbody'), TL = null;\n${CON_PARTS_P.replace(", TAB = q('.ctab.on', TL)", ', TAB = null')}`, anchor: 'S', shot: 'S' },
    // the card is 560 px high, the panel's column 1080: what hangs on the bottom edge is compared by x, w and h only
    pairs: conPairs({ tab: false, ...opts }).map(x => x.name === 'console' || x.name === 'output' ? { ...x, g: 'xw' }
      : ['input mark', 'meta', 'meta model', 'meta context', 'meta cost', 'meta session'].includes(x.name) ? { ...x, g: (x.g || '').replace('y', '') } : x),
  };
}

// SessionViewer: the dialog of a session's transcript (1100×860 on both sides, so the 3vh / 2vw padding is the design's 26 / 22)
const viewerSetup = async (page) => {
  await page.waitForSelector('[data-act=open_session][data-id="cache-cart-totals"]', { state: 'attached' });
  await page.evaluate(async () => {
    const s = await (await fetch('/api/state')).json();
    const p = s.projects.find(x => (x.tasks || []).some(t => t.id === 'cache-cart-totals'));
    openSessions(p.key, 'cache-cart-totals');
  });
  await page.waitForSelector('#viewer:not([hidden]) #vmsgs .msg');
  await page.waitForTimeout(500);
};
const VIEWER = {
  design: { file: 'project/SessionViewer.dc.html', viewport: { width: 1100, height: 860 }, ready: `document.querySelector('[role=dialog] h2') && document.querySelector('[role=dialog] button')`,
    prelude: `const O = q('[role=dialog]').parentElement, B = q('[role=dialog]'), VH = k(B, 0), VM = k(B, 1);`, anchor: 'O', shot: 'O' },
  panel: { path: '/?demo=console', viewport: { width: 1100, height: 860 }, ready: CON_READY_P, setup: viewerSetup,
    prelude: `const O = q('#viewer'), B = q('#viewer .box'), VH = q('.vhead', B), VM = q('#vmsgs', B);`, anchor: 'O', shot: 'O' },
  pairs: [
    { name: 'dialog', d: 'B', p: 'B', g: 'xyw', s: 'fill' },
    { name: 'head', d: 'VH', p: 'VH', g: 'xywh', s: 'fill' },
    { name: 'title', d: `q('h2', VH)`, p: `q('.ttl', VH)`, g: 'xyh', s: 'type' },
    { name: 'select', d: `q('select', VH)`, p: `q('select', VH)`, g: 'yh', s: 'type,fill' },
    { name: 'close', d: `q('button', VH)`, p: `q('#vclose', VH)`, g: 'yh', s: 'type,fill' },
    { name: 'messages', d: 'VM', p: 'VM', g: 'xyw', s: 'fill' },
    { name: 'user message', d: `k(VM, 0)`, p: `q('.msg.user', VM)`, g: 'xw', s: 'type,fill' },
    { name: 'user time', d: `k(VM, 0, 0)`, p: `q('.msg.user .when', VM)`, g: 'xyh', s: 'type' },
    { name: 'assistant message', d: `k(VM, 1)`, p: `q('.msg.assistant', VM)`, g: 'xw', s: 'type,fill' },
    { name: 'tool message', d: `k(VM, 2)`, p: `q('.msg.tool', VM)`, g: 'xw', s: 'type,fill' },
    { name: 'tool time', d: `k(VM, 2, 0)`, p: `q('.msg.tool .when', VM)`, g: 'xyh', s: 'type' },
    { name: 'assistant time', d: `k(VM, 1, 0)`, p: `q('.msg.assistant .when', VM)`, g: 'xyh', s: 'type' },
  ],
};

export const SCREENS = {
  // ---------- session console ----------
  'console-viewer': VIEWER,
  'console': conScreen('project/BoardSplitConsole.dc.html', openCon('cache-cart-totals'), { stop: true }),
  'console-ask': conScreen('project/BoardSplitConsoleAsk.dc.html', openCon('push-settings'), {}),
  'console-wide': conScreen('project/BoardSplitConsoleWide.dc.html', openCon('cache-cart-totals', clickWide), { stop: true }),
  'console-past': conScreen('project/BoardSplitConsolePast.dc.html', openCon('api-pagination-fix', async (page) => {
    await openPicker(page); await page.click('[data-cpick="r1-fix"]'); await page.waitForTimeout(900);
  }), {}, undefined, paginationRibbon),
  // the list of api-pagination-fix (6 sessions) is the mockup's; the panel's demo task has the same steps through the route
  'console-picker': conScreen('project/BoardSplitConsole.dc.html', openCon('api-pagination-fix', openPicker), { list: true, stop: true }, designPicker, paginationRibbon),
  'console-coordinator': conScreen('project/BoardSplitCoordinator.dc.html', openCoord, { picker: false, stop: true, model: false }),
  'console-states-ask': statesScreen(0, openCon('push-settings'), { picker: false }),
  'console-states-elsewhere': statesScreen(1, openCon('csv-export'), { picker: false, bar: true }),
  'console-states-idle': statesScreen(2, openCon('refund-webhook'), { picker: false }),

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
