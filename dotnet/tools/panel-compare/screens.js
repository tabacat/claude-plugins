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

// ---- board centre (project header, task rows, bricks) ----
const t = (name, s, p) => ({ name, m: `text=${s}`, p: `text=${p || s}` });
// rows: [id, mockup nth of the id text, panel nth] — the demo data orders rows differently from the mockup
const rowItems = (id, mn, pn, extra) => {
  const rel = { m: 'text=' + id + '@' + mn, p: 'text=' + id + '@' + pn };
  const r = (name, m, p) => ({ name: id + ' ' + name, m, p: p || m, rel });
  return [
    { name: id + ' id', m: rel.m, p: rel.p, rel },
    ...extra(r),
  ];
};
const projectItems = [
  // "shop-api" is also in the left list: the second match in the mockup is the header, the panel header link has a class
  { name: 'project name', m: 'text=shop-api@1', p: '.phead a' },
  { name: 'base line', m: 'span[style*="height: 34px"][style*="gap: 5px"]', p: '.phead .base', rel: { m: 'text=shop-api@1', p: '.phead a' } },
  { name: 'base main', m: 'text=main', p: '.phead .base b:first-of-type', rel: { m: 'text=shop-api@1', p: '.phead a' } },
  { name: 'queue chip', m: 'box=Очередь идёт', p: 'box=Очередь идёт' },
  { name: 'button Дать задачу', m: 'box=Дать задачу', p: 'box=Дать задачу' },
  { name: 'button Пауза очереди', m: 'box=Пауза очереди', p: 'box=Пауза очереди' },
  { name: 'button Убрать', m: 'box=Убрать', p: 'box=Убрать' },
  ...rowItems('login-rate-limit', 0, 1, (r) => [
    r('title', 'text=Лимит попыток входа'), r('holds', 'box=держит 1'), r('stuck', 'text=застряла'), r('PR', 'box=PR #57'),
    r('tokens', 'text=96k токенов · $0.31'), r('brick state', 'text=Ждёт ревью'), r('brick retry', 'box=Повторить'),
    r('brick paths', 'box=Разрешить пути…'), r('all steps', 'box=Все шаги@0', 'box=Все шаги@4'),
  ]),
  ...rowItems('csv-export', 0, 0, (r) => [
    r('title', 'text=CSV-выгрузка заказов'), r('state', 'text=ждёт вас'), r('PR', 'box=PR #56'), r('brick state', 'text=Обсуждение'),
    r('brick approve', 'box=Одобрить план'),
  ]),
  ...rowItems('api-pagination-fix', 0, 0, (r) => [
    r('title', 'text=Пагинация в API заказов'), r('state', 'text=идёт@0', 'text=идёт@2'), r('PR', 'box=PR #58'), r('brick state', 'text=Ревью'),
    r('round p1', 'text=p1'), r('round p2', 'text=p2'),
  ]),
  ...rowItems('cache-cart-totals', 0, 0, (r) => [
    r('title', 'text=Кешировать итоги корзины'), r('brick state', 'text=Реализация'),
  ]),
  ...rowItems('refund-webhook', 0, 0, (r) => [
    r('title', 'text=Вебхук возвратов'), r('brick state', 'text=В очереди'),
  ]),
];
const clickProject = async (pg) => { await pg.click('.prow:has(.pn:text-is("shop-api"))'); };
screens.push(
  { name: 'project', w: 1920, mockup: 'BoardSplitProject.dc.html', panel: '?demo=board', act: { p: clickProject }, items: projectItems,
    shots: [{ name: 'project', clip: { x: 320, y: 64, width: 1200, height: 860 } }] },
);

const centre = { x: 320, y: 64, width: 1200, height: 1016 };
const simple = (name, mockup, panel, act, items) => ({ name, w: 1920, mockup, panel, act, items: items || [], shots: [{ name, clip: centre }] });
screens.push(
  simple('goal', 'BoardSplitGoal.dc.html', '?demo=goal', { p: async (pg) => { await pg.click('text=Журнал кругов'); } }, (() => { const rel = { m: 'box=Журнал кругов', p: 'box=Журнал кругов' }; const grel = { m: 'text=funnel-dashboard', p: 'text=funnel-dashboard' }; const g = (name, s, s2) => ({ name, m: s, p: s2 || s, rel: grel }); return [
    { name: 'goal id', m: grel.m, p: grel.p, rel: grel }, g('goal title', 'text=Дашборд воронки продаж: от визита до оплаты'),
    // the demo goal has other numbers and round texts than the mockup, so the panel side is picked by class
    g('goal chip', 'box=цель · круг 2 из 10 · сделано 3/5', '.goal-group > .tl1 .chip.pill'), g('goal word', 'text=идёт@0', '.goal-group > .tl1 .tword'),
    g('goal dates', 'text=создана вчера · работа с 22:10', '.goal-group > .tl1 .tdates'),
    g('goal brick state', 'text=Ждёт круг 2', '.goal-group .gbwrap .bn'), g('goal brick count', 'text=идут 2 из 2', '.goal-group .gbwrap .bt'),
    g('past round', 'text=Круг 1: 3 задачи, все смержены', '.gpast > span:last-child'), g('round tasks head', 'div[style*="padding-top: 2px"]', '.gcur'),
    g('pill 1', 'box=круг 2 · одобряет очередь@0', '.gcard .chip.pill@0'), g('pill 2', 'box=круг 2 · одобряет очередь@1', '.gcard .chip.pill@1'),
    g('task 1 id', 'text=weekly-report', '.gcard .tid@0'), g('task 2 id', 'text=funnel-sql', '.gcard .tid@1'),
    { name: 'log button', m: rel.m, p: rel.p, rel },
    { name: 'round 1 button', m: 'box=решение@0', p: 'box=решение@0', rel },
    { name: 'round 1 head', m: 'text=Круг 1 · все смержены', p: 'text=Круг 1 · все смержены', rel },
    { name: 'round 1 tasks', m: 'text=задачи: funnel-events, funnel-mart, funnel-tests', p: 'text=задачи: funnel-events, funnel-mart, funnel-tests', rel },
    { name: 'note', m: 'text=Задачи цели идут без вас: их планы одобряет очередь. Цель позовёт, если ей нужен человек.', p: 'text=Задачи цели идут без вас: их планы одобряет очередь. Цель позовёт, если ей нужен человек.', rel },
    { name: 'close', m: 'button[aria-label=Закрыть]', p: 'button[aria-label=Закрыть]', rel },
  ]; })()),
  simple('goalhuman', 'BoardSplitGoalHuman.dc.html', '?demo=goalhuman', { p: async (pg) => { await pg.click('.goal-group .thead'); await pg.waitForTimeout(1500); } }, (() => { const rel = { m: 'text=funnel-dashboard', p: 'text=funnel-dashboard' }; const g = (name, s) => ({ name, m: s, p: s, rel }); return [
    { name: 'goal id', m: rel.m, p: rel.p, rel }, { ...g('goal chip', 'box=цель · круг 3 из 10 · сделано 5/5'), p: '.goal-group > .tl1 .chip.pill' },
    g('goal word', 'text=ждёт вас'), { ...g('goal dates', 'text=создана вчера · работа с 22:10'), p: '.goal-group > .tl1 .tdates' },
    g('goal log button', 'box=Журнал кругов'), g('brick state', 'text=Нужен человек'), g('brick wait', 'text=ждёт 20 мин'),
    g('brick button', 'box=Ответить'),
  ]; })()),
  simple('loading', 'BoardSplitLoading.dc.html', '?demo=loading'),
  simple('offline', 'BoardSplitOffline.dc.html', '?demo=offlinestale', { p: async (pg) => { await pg.waitForSelector('#offline:not([hidden])', { timeout: 20000 }); await pg.waitForTimeout(300); } }, [
    { name: 'status line', m: 'header div div:nth-child(2)', p: '.brand .sub' },
    { name: 'banner', m: 'div[role=alert]', p: '#offline' },
    { name: 'banner head', m: 'text=Служба не отвечает.', p: '#offtext b' },
    { name: 'banner code', m: 'code', p: '#offnote code' },
    { name: 'retry button', m: 'box=Повторить сейчас', p: '#offretry' },
    { name: 'left column', m: 'aside[aria-label="Проекты"]', p: 'aside.plist' },
    { name: 'right column', m: 'aside#steps', p: 'aside.steps' },
  ]),
  simple('empty', 'BoardSplitEmpty.dc.html', '?demo=empty'),
  simple('noprojects', 'BoardSplitNoProjects.dc.html', '?demo=noprojects', null, (() => { const rel = { m: 'text=Проектов пока нет', p: 'text=Проектов пока нет' }; return [
    { name: 'title', m: rel.m, p: rel.p, rel },
    { name: 'button', m: 'box=Добавить проект', p: 'box=Добавить проект', rel },
    { name: 'hint', m: 'text=Или «+» у заголовка «Проекты» слева. Пока можно спросить координатора — кнопка наверху слева.', p: 'text=Или «+» у заголовка «Проекты» слева. Пока можно спросить координатора — кнопка наверху слева.', rel },
    { name: 'card', m: 'main section', p: '.empty-card', rel },
  ]; })()),
  simple('addproject', 'BoardSplitAddProject.dc.html', '?demo=board', { p: async (pg) => { await pg.click('.plist .ph .addp'); } }, (() => { const rel = { m: 'text=Добавить проект@0', p: 'text=Добавить проект@0' }; return [
    { name: 'title', m: rel.m, p: rel.p, rel },
    { name: 'label folder', m: 'text=Папка с репозиторием', p: 'text=Папка с репозиторием', rel },
    { name: 'label name', m: 'text=Имя проекта', p: 'text=Имя проекта' },
    { name: 'label base', m: 'text=Базовая ветка', p: 'text=Базовая ветка', rel: { m: 'text=Имя проекта', p: 'text=Имя проекта' } },
    { name: 'label sessions', m: 'text=Сессий сразу', p: 'text=Сессий сразу', rel: { m: 'text=Имя проекта', p: 'text=Имя проекта' } },
    { name: 'pick folder', m: 'box=Выбрать папку…', p: 'box=Выбрать папку…', rel: { m: 'text=Папка с репозиторием', p: 'text=Папка с репозиторием' } },
    { name: 'cancel', m: 'box=Отмена', p: 'box=Отмена' },
    { name: 'submit', m: 'box=Добавить проект@1', p: 'box=Добавить проект@1' },
    { name: 'hint', m: 'text=То же, что', p: 'text=То же, что' },
  ]; })()),
);

module.exports = { screens };
