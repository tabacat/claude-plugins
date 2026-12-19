// Screens and element pairs (mockup selector <-> panel selector). "text=..." finds the smallest element with that own text.
// shots: cropped screenshots written to shots/<name>-mockup.png and shots/<name>-panel.png.
const board = [
  { name: 'header', m: 'header', p: 'header.top' },
  { name: 'logo', m: 'text=aiflow', p: '.brand h1' },
  { name: 'status line', m: 'text=служба работает · проектов: 7', p: '.brand .sub' },
  { name: 'tab Задачи', m: 'nav a', p: '.tabs button' },
  { name: 'tab Расход', m: 'text=Расход', p: '.tabs button:nth-child(2)' },
  { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' },
  { name: 'coordinator', m: 'text=Координатор', p: '.coordbtn' },
  { name: 'help ?', m: 'button[aria-label="Что значат индикаторы"]', p: '.helpbtn' },
  { name: 'Проекты h2', m: 'h2', p: '.plist .ph h2' },
  { name: 'add project +', m: 'button[aria-label="Добавить проект"]', p: '.plist .ph .addp' },
  { name: 'sort select', m: '#sp-sort', p: '.plist .ph select' },
  { name: 'row All projects', m: 'text=Все проекты', p: '.prow.sel .pn' },
  { name: 'row analytics name', m: 'text=analytics', p: '.prow:nth-child(2) .pn' },
  { name: 'row analytics sub', m: 'text=цель: круг 2/10 · задач: 2', p: '.prow:nth-child(2) .psub' },
  { name: 'row analytics +', m: 'button[aria-label="Дать задачу в analytics"]', p: '.prow:nth-child(2) .pi' },
  { name: 'limits', m: 'section', p: '.plimits' },
  { name: 'limits link', m: 'text=Подробно ›', p: '.plimits .lk' },
  { name: 'right column', m: 'aside#steps', p: 'aside.steps' },
  { name: 'right tabs', m: '[role=tablist]', p: '.steps .stabs' },
  { name: 'tab Текущие шаги', m: '[role=tab]', p: '.steps .stab' },
  { name: 'scope switch', m: '[role=radiogroup]', p: '.steps .seg' },
  { name: 'group Цели', m: 'text=Цели', p: '#steplist h3.goal' },
  { name: 'group Ждут вас', m: 'text=Ждут вас', p: '#steplist h3.wait' },
];

const screens = [
  { name: 'board', w: 1920, mockup: 'BoardSplit.dc.html', panel: '?demo=board', items: board,
    shots: [
      { name: 'board-left', clip: { x: 0, y: 0, width: 640, height: 1080 } },
      { name: 'board-right', clip: { x: 1520, y: 0, width: 400, height: 1080 } },
    ] },
  { name: 'narrow', w: 1366, mockup: 'BoardSplitNarrow.dc.html', panel: '?demo=board',
    act: { p: async (pg) => { await pg.click('.stepsbtn'); } },
    items: [
      { name: 'header', m: 'header', p: 'header.top' },
      { name: 'logo', m: 'text=aiflow', p: '.brand h1' },
      { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' },
      { name: 'drawer', m: 'aside#steps', p: 'aside.steps' },
      { name: 'drawer tabs', m: '[role=tablist]', p: '.steps .stabs' },
    ],
    shots: [{ name: 'narrow', clip: { x: 0, y: 0, width: 1366, height: 600 } }] },
  { name: 'rail', w: 1920, mockup: 'BoardSplitRail.dc.html', panel: '?demo=board',
    act: { p: async (pg) => { await pg.click('.steps .srail'); } },
    items: [{ name: 'rail', m: 'aside[aria-label*="свёрнуто"]', p: '.railbar' }, { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' }],
    shots: [{ name: 'rail', clip: { x: 1520, y: 0, width: 400, height: 600 } }] },
  // the mockup shows the Usage page with a console open in the right column (760 px); the panel needs the same state
  { name: 'usage-console', w: 1920, mockup: 'BoardSplitUsageConsole.dc.html', panel: '?demo=board',
    act: { p: async (pg) => { await pg.click('.coordbtn'); await pg.waitForTimeout(1500); await pg.click('.tabs button:nth-child(2)'); } },
    items: [{ name: 'right column', m: 'aside#steps', p: 'aside.steps' }, { name: 'tab', m: '[role=tab]', p: '.steps .stab' }],
    shots: [{ name: 'usage-console', clip: { x: 1100, y: 0, width: 820, height: 600 } }] },
];
module.exports = { screens };
