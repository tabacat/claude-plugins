// Screens and element pairs (mockup selector <-> panel selector). "text=..." finds the smallest element with that own text.
const board = [
  { name: 'header', m: 'header', p: 'header.top' },
  { name: 'logo', m: 'text=aiflow', p: '.brand h1' },
  { name: 'status line', m: 'text=служба работает · проектов: 7', p: '.brand .sub' },
  { name: 'tab Задачи', m: 'nav a', p: '.tabs button' },
  { name: 'tab Расход', m: 'text=Расход', p: '.tabs button:nth-child(2)' },
  { name: 'tab Настройки', m: 'text=Настройки', p: '.tabs button:nth-child(5)' },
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
  { name: 'row analytics bar', m: 'span[role="img"][title*="идут"]', p: '.prow:nth-child(2) .pbar' },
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
    shot: 'shots/board', clip: { x: 0, y: 0, width: 1920, height: 1080 } },
  { name: 'narrow', w: 1366, mockup: 'BoardSplitNarrow.dc.html', panel: '?demo=board',
    items: [
      { name: 'header', m: 'header', p: 'header.top' },
      { name: 'logo', m: 'text=aiflow', p: '.brand h1' },
      { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' },
    ], act: { p: async (pg) => { await pg.click('.stepsbtn'); } },
    shot: 'shots/narrow', clip: { x: 0, y: 0, width: 1366, height: 1080 } },
];
const R = { x: 1366 - 400, y: 0, width: 400, height: 1080 };
screens.push(
  { name: 'rail', w: 1920, mockup: 'BoardSplitRail.dc.html', panel: '?demo=board',
    act: { p: async (pg) => { await pg.click('.steps .srail'); } },
    items: [{ name: 'rail', m: 'aside[aria-label*="свёрнуто"]', p: '.railbar' }, { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' }],
    shot: 'shots/rail', clip: { x: 1520, y: 0, width: 400, height: 1080 } },
  { name: 'usage-console', w: 1920, mockup: 'BoardSplitUsageConsole.dc.html', panel: '?demo=board',
    act: { p: async (pg) => { await pg.click('.tabs button:nth-child(2)'); } },
    items: [{ name: 'right column', m: 'aside#steps', p: 'aside.steps' }, { name: 'tab', m: '[role=tab]', p: '.steps .stab' }],
    shot: 'shots/usage-console', clip: { x: 1520, y: 0, width: 400, height: 1080 } },
);
module.exports = { screens };
