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
  // billing-worker: red develop — the warning line and the hold chip with the «упавшая сборка» link (no underline)
  { name: 'red alert', m: 'span[style*="max-width: 760px"]', p: '.alert.warn' },
  { name: 'red alert text', m: 'text=Ветка develop красная: задачи планируются и пишутся как обычно, ревью и мерж — после зелёной сборки.', p: '.alert.warn' },
  { name: 'hold chip', m: 'box=Ревью и мерж ждут: ветка develop красная · упавшая сборка', p: '.chip.q-paused:has(a)' },
  { name: 'hold chip link', m: 'box=Ревью и мерж ждут: ветка develop красная · упавшая сборка', p: '.chip.q-paused a' },
];

// ---- project groups of the left column (BoardSplit, mockup v2.4): «Магазин» expanded, «Внутреннее» collapsed ----
// The collapse state of the panel is kept by the service: the expanded entry opens «Внутреннее» through the chevron and
// the drag entry closes it again, so the screens run in this order. The drag state is set with dragstart/dragover on a
// shared DataTransfer (billing-worker of «Магазин» over the ungrouped analytics), without a drop.
const groupsClip = { x: 0, y: 0, width: 320, height: 1080 };
const groupItems = [
  { name: 'group Магазин name', m: 'text=Магазин', p: '.pgroup .gn@0' },
  { name: 'group Внутреннее name', m: 'text=Внутреннее', p: '.pgroup .gn@1' },
  { name: 'group Магазин chevron', m: 'button[aria-label="Свернуть группу Магазин"]', p: 'button.gtog[aria-label="Свернуть группу Магазин"]' },
];
const dragOver = (from, to) => async (pg) => {
  const dt = await pg.evaluateHandle(() => new DataTransfer());
  await pg.locator(from).first().dispatchEvent('dragstart', { dataTransfer: dt });
  await pg.waitForTimeout(200);
  await pg.locator(to).first().dispatchEvent('dragenter', { dataTransfer: dt });
  await pg.locator(to).first().dispatchEvent('dragover', { dataTransfer: dt });
  await pg.waitForTimeout(300);
};
const groupScreens = () => [
  { name: 'groups-collapsed', w: 1920, mockup: 'BoardSplit.dc.html', panel: '?demo=board', items: groupItems,
    shots: [{ name: 'groups-collapsed', clip: groupsClip }] },
  { name: 'groups-expanded', w: 1920, mockup: 'BoardSplit.dc.html', panel: '?demo=board',
    act: {
      m: async (pg) => { await pg.click('button[aria-label="Развернуть группу Внутреннее"]'); },
      p: async (pg) => { await pg.click('button.gtog[aria-label="Развернуть группу Внутреннее"]'); await pg.waitForTimeout(800); },
    },
    items: [...groupItems, { name: 'member infra', m: 'text=infra', p: '.prow.ingrp.last .pn' }],
    shots: [{ name: 'groups-expanded', clip: groupsClip }] },
  { name: 'groups-drag', w: 1920, mockup: 'BoardSplit.dc.html', panel: '?demo=board',
    act: {
      m: dragOver('[draggable="true"]:has-text("billing-worker")', 'div[role=button]:has-text("analytics")'),
      p: async (pg) => {
        const open = pg.locator('button.gtog[aria-label="Свернуть группу Внутреннее"]');
        if (await open.count()) { await open.click(); await pg.waitForTimeout(800); }
        await dragOver('.pgrip[data-drag="billing-worker"]', '.prow[data-dropkey="analytics"]')(pg);
      },
    },
    items: [
      { name: 'target sub', m: 'text=+ billing-worker — новая группа', p: '.prow.drop .psub' },
      { name: 'drop box', m: 'text=Перетащите сюда, чтобы убрать billing-worker из группы', p: '.pdropbox' },
    ],
    shots: [{ name: 'groups-drag', clip: groupsClip }] },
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
  ...groupScreens(),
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

// ---- overlays: dialogs, the «⋯» menu, the «?» legend, the toast ----
// Every pair is measured from the dialog (menu, toast) box, so a component board that draws it at 0,0 compares with
// the panel that draws it over the page. Mockup dialogs: div[role=dialog], several per board -> "@n" picks the n-th.
const BAD = 'в папке нет git-репозитория — выберите корень репозитория или выполните git init';
const dlg = (n, ok, extra) => {
  const rel = { m: `div[role=dialog]@${n}`, p: '.dialog' };
  const r = (name, m, p) => ({ name, m, p, rel });
  return [
    { name: 'dialog', m: rel.m, p: rel.p },
    r('title', `div[role=dialog] h2@${n}`, '.dialog h2'),
    r('close', `div[role=dialog] button[aria-label="Закрыть"]@${n}`, '.dialog .dh button'),
    r('cancel', `box=Отмена@${n}`, '.dialog .df button:not([type=submit])'),
    r('ok', `box=${ok}`, '.dialog .df button[type=submit]'),
    ...(extra || []).map(([name, m, p]) => r(name, m, p)),
  ];
};
const removeExtra = (pn) => [
  ['text', `div[role=dialog] p@${pn}`, '.dialog p'], ['note', `div[role=dialog] p@${pn + 1}`, '.dialog .note'],
  ['note code', `div[role=dialog] code@0`, '.dialog .note code'],
];
const openRemove = async (pg) => { await clickProject(pg); await pg.waitForTimeout(500); await pg.click('.phead button:text-is("Убрать")'); };
// a task menu item of the shop-api board: opens the «⋯» menu of the task, then clicks the item
const viaMenu = (id, item) => async (pg) => {
  await clickProject(pg); await pg.waitForTimeout(500);
  await pg.click(`.menu-btn[aria-label$=" ${id}"]`); await pg.waitForTimeout(300);
  if (item) await pg.click(`.task-menu ${item}`);
};
const dialogShot = (name, m) => [{ name, clip: { m, p: { x: 680, y: 220, width: 560, height: 520 } } }];
const ov = (part, n, ok, act, extra) => ({ name: 'overlays', part, w: 1920, mockup: 'StatesOverlays.dc.html', panel: '?demo=board', act: { p: act }, items: dlg(n, ok, extra) });
screens.push(
  { name: 'remove', w: 1920, mockup: 'BoardSplitRemove.dc.html', panel: '?demo=board', act: { p: openRemove },
    items: dlg(0, 'Убрать проект', removeExtra(0)), shots: [{ name: 'remove', clip: centre }] },
  { name: 'dialog', w: 1920, mockup: 'Dialog.dc.html', panel: '?demo=board', act: { p: openRemove },
    items: dlg(0, 'Убрать проект', removeExtra(0)), shots: dialogShot('dialog', { x: 0, y: 0, width: 560, height: 520 }) },
  { name: 'addproject-bad', w: 1920, mockup: 'BoardSplitAddProject.dc.html', panel: '?demo=board',
    act: {
      m: async (pg) => { await pg.click('text=Выбрать папку…'); },
      p: async (pg) => { await pg.click('.plist .ph .addp'); await pg.fill('#addp-dir', 'C:\\Users\\me\\Downloads\\notes'); await pg.press('#addp-dir', 'Enter'); },
    },
    items: [
      ...dlg(0, 'Добавить проект@1').filter(it => it.name !== 'cancel' && it.name !== 'ok'),
      { name: 'cancel', m: 'box=Отмена', p: 'box=Отмена', rel: { m: 'div[role=dialog]', p: '.dialog' } },
      { name: 'submit', m: 'box=Добавить проект@1', p: 'box=Добавить проект@1', rel: { m: 'div[role=dialog]', p: '.dialog' } },
      { name: 'checks box', m: `box=${BAD}`, p: `box=${BAD}`, rel: { m: 'div[role=dialog]', p: '.dialog' } },
      { name: 'checks text', m: `text=${BAD}`, p: `text=${BAD}`, rel: { m: 'div[role=dialog]', p: '.dialog' } },
      { name: 'checks mark', m: 'span[style*="width: 14px; font-weight: 700"]', p: '.pchecks .m', rel: { m: `text=${BAD}`, p: `text=${BAD}` } },
      { name: 'hint', m: 'text=То же, что', p: 'text=То же, что', rel: { m: 'div[role=dialog]', p: '.dialog' } },
    ],
    shots: [{ name: 'addproject-bad', clip: centre }] },
  // StatesOverlays: remove(0), give(1), give-goal(2), after(3), amend(4), paths(5). The give dialogs open only on the
  // server panel (the local «Дать задачу» opens the coordinator chat), so they are not paired here.
  // the board also captions each dialog: «Убрать проект» occurs first as the caption
  ov('remove', 0, 'Убрать проект@1', openRemove, removeExtra(0)),
  ov('after', 3, 'Сохранить', viaMenu('csv-export', '[data-after]'), [
    ['hint', 'div[role=dialog] p@3', '.dialog p.hint'],
    ['list', 'div[role=dialog] label:has(input[type=checkbox])@0', '.dialog .checks.after label@0'],
    ['list id', 'text=csv-export@0', '.dialog .checks.after label b@0'],
  ]),
  ov('amend', 4, 'Отправить правку', viaMenu('api-pagination-fix', '[data-amend]'), [
    ['hint', 'div[role=dialog] p@4', '.dialog p.hint'],
    ['label', 'text=Что дополнить', 'text=Что дополнить'],
    ['textarea', 'div[role=dialog] textarea@2', '.dialog textarea'],
  ]),
  ov('paths', 5, 'Разрешить', async (pg) => { await clickProject(pg); await pg.waitForTimeout(500); await pg.click('button:text-is("Разрешить пути…")'); }, [
    ['text', 'div[role=dialog] p@5', '.dialog p.paths'],
    ['path row', 'div[role=dialog] label:has(code)@0', '.dialog .checks.paths label@0'],
    ['path code', 'div[role=dialog] label code@0', '.dialog .checks.paths code@0'],
  ]),
);
// the shots of the overlays board: one per dialog of the panel and the whole mockup board once
screens.filter(s => s.name === 'overlays').forEach((s) => { s.shots = [{ name: 'overlays-' + s.part, clip: { m: { x: 0, y: 0, width: 1800, height: 1100 }, p: { x: 680, y: 160, width: 560, height: 620 } } }]; });

const menuRel = { m: 'div[role=menu]', p: '.task-menu' };
const mi = (name, m, p) => ({ name, m, p: p || m, rel: menuRel });
const toastRel = { m: 'div[role=status]', p: '#toast' };
screens.push(
  { name: 'menu', w: 1920, mockup: 'Menu.dc.html', panel: '?demo=board', act: { p: viaMenu('login-rate-limit') },
    items: [
      { name: 'menu', m: menuRel.m, p: menuRel.p },
      mi('item Разрешить пути', 'box=Разрешить пути…', '.task-menu [data-allow]'), mi('item После', 'box=После…', '.task-menu [data-after]'),
      mi('item Пауза', 'box=Пауза'), mi('item Снять', 'box=Снять'),
      // the separator above «Снять»: the demo task has no sessions, so the panel menu has only this one
      mi('separator', 'div[role=separator]@1', '.task-menu .menu-sep:last-of-type'),
    ],
    shots: [{ name: 'menu', clip: { m: { x: 0, y: 0, width: 260, height: 400 }, p: { x: 1240, y: 300, width: 280, height: 460 } } }] },
  { name: 'legend', w: 1920, mockup: 'Legend.dc.html', panel: '?demo=board', act: { p: async (pg) => { await pg.click('#helpbtn'); } },
    items: (() => { const rel = { m: 'div[role=dialog]', p: '.tlegend' }; const r = (name, m, p) => ({ name, m, p: p || m, rel }); return [
      { name: 'window', m: rel.m, p: rel.p },
      r('title', 'h2', '.tlegend h2'), r('close', 'button[aria-label="Закрыть"]', '.tlegend .dh button'),
      r('swatch list', 'div[role=dialog] > div:nth-child(2)', '.tlegend .sw'),
      r('first row', 'text=шаг пройден', 'text=шаг пройден'),
      r('swatch', 'div[role=dialog] i@0', '.tlegend .lsw@0'),
      r('note', 'text=Метка «держит…» и зависимости в бруске подсвечивают связанные задачи.', '.tlegend p.lgnote'),
      r('foot code', 'code@0', '.tlegend p.foot code@0'),
    ]; })(),
    shots: [{ name: 'legend', clip: { m: { x: 0, y: 0, width: 580, height: 640 }, p: { x: 660, y: 140, width: 600, height: 800 } } }] },
  { name: 'toast', w: 1920, mockup: 'Toast.dc.html', panel: '?demo=board',
    // the page modules keep toast to themselves: a module script with the page nonce imports it (an older page
    // with one classic script still has the global)
    act: { p: async (pg) => { await pg.evaluate(() => {
      if (typeof toast === 'function') { toast('Задача csv-export снята', { label: 'Вернуть', run() {} }); return; }
      const s = document.createElement('script');
      s.type = 'module';
      s.nonce = document.querySelector('script[nonce]').nonce;
      s.textContent = 'import { toast } from "./js/core.js"; toast("Задача csv-export снята", { label: "Вернуть", run() {} });';
      document.body.appendChild(s);
    }); } },
    items: [
      { name: 'toast', m: toastRel.m, p: toastRel.p },
      { name: 'text', m: 'text=Задача csv-export снята', p: 'text=Задача csv-export снята', rel: toastRel },
      { name: 'undo', m: 'box=Вернуть', p: '#toast button', rel: toastRel },
    ],
    shots: [{ name: 'toast', clip: { m: { x: 0, y: 0, width: 440, height: 60 }, p: { x: 262, y: 1000, width: 440, height: 70 } } }] },
);

// ---- controls: buttons, chips and the «⋯» menu items in every state (StatesControls, Button, Chip) ----
// The panel draws a button in one state at a time, so the panel side builds a fixture with the panel's own classes: one
// element per variant and state, fixed at the top-left. A state is called by the item ("pre"): hover, focus, mouse down.
// Positions on the boards differ, so every pair is measured from itself (x/y = 0) and only the size and style count.
const BUTTONS = [['primary', 'Дать задачу', 'primary'], ['secondary', 'Пауза очереди', ''], ['danger', 'Убрать', 'danger'], ['ghost', 'Открыть сессию', 'ghost'], ['quiet', 'Отмена', 'quiet']];
const STATES = ['default', 'hover', 'focus', 'disabled'];
const CHIPS = [
  // [mockup text, panel html class list, tag, mockup index]
  ['PR #58', 'chip pr', 'a'], ['PR #56', 'chip pr pr-draft', 'a'], ['PR #41', 'chip pr pr-merged', 'a'], ['PR #39', 'chip pr pr-closed', 'a'],
  ['cache-cart-totals · идёт', 'chip pill dep-run', 'span'], ['csv-export · ждёт вас', 'chip pill dep-wait', 'span'],
  ['login-rate-limit · застряла', 'chip pill dep-fail', 'span'], ['search-index · на паузе', 'chip pill dep-hold', 'span'],
  ['money-format ✓ смержена', 'chip pill dep-done', 'span'], ['держит 2 задачи@0', 'chip pill holds', 'button'], ['держит 2 задачи@1', 'chip pill holds on', 'button'],
  ['цель · раунд 2 из 10', 'chip pill goal', 'span'], ['web :5173', 'chip pill serve', 'a'], ['Очередь идёт', 'chip q-on', 'span'],
  ['Очередь на паузе', 'chip q-paused', 'span'], ['3@0', 'cnt', 'span'],
];
const chipId = (i) => `fxc-${i}`;
const installFixture = async (pg, { buttons, chips }) => {
  await pg.evaluate(({ buttons, chips, BUTTONS, STATES, CHIPS }) => {
    const box = document.createElement('div');
    box.id = 'fx';
    box.style.cssText = 'position:fixed;left:0;top:0;z-index:9999;background:#fff;padding:12px;min-height:150px;display:flex;flex-wrap:wrap;align-items:flex-start;gap:12px;width:1100px';
    let h = '';
    if (buttons) for (const [v, label, cls] of BUTTONS) for (const s of STATES) {
      const b = `<button type="button" id="fx-${v}-${s}" class="${cls}"${s === 'disabled' ? ' disabled' : ''}>${label}</button>`;
      h += v === 'ghost' ? `<span style="background:#f6e3c4;color:#5c3a06;padding:8px;border-radius:8px;display:inline-block">${b}</span>` : b;
    }
    if (chips) CHIPS.forEach(([t, cls, tag], i) => { h += `<${tag} id="fxc-${i}" class="${cls}"${tag === 'button' ? ' type="button"' : tag === 'a' ? ' href="#"' : ''}>${tag === 'span' && cls === 'cnt' ? t.replace(/@\d+$/, '') : t.replace(/@\d+$/, '')}</${tag}>`; });
    box.innerHTML = h;
    document.body.appendChild(box);
  }, { buttons, chips, BUTTONS, STATES, CHIPS });
};
const selfRel = (it) => ({ ...it, rel: { m: it.m, p: it.p } });
const state = {
  default: undefined,
  hover: (id) => async (pg) => { await pg.hover(id); },
  // the keyboard ring needs keyboard modality: a key press first, then focus
  focus: (id) => async (pg) => { await pg.keyboard.press('Shift'); await pg.focus(id); },
  pressed: (id) => async (pg) => { await pg.hover(id); await pg.mouse.down(); },
};
// button cells of StatesControls: default, hover, focus, disabled, loading (the panel has no loading state)
const buttonItems = () => BUTTONS.flatMap(([v, label]) => STATES.map((s, si) => selfRel({
  name: `${v} ${s}`, m: `box=${label}@${si}`, p: `#fx-${v}-${s}`,
  ...(state[s] ? { pre: { p: state[s](`#fx-${v}-${s}`) } } : {}),
})));
// the mockup draws no pressed state: the panel pressed button is compared with the drawn hover one
const pressedItems = () => BUTTONS.map(([v, label]) => selfRel({ name: `${v} pressed (vs hover)`, m: `box=${label}@1`, p: `#fx-${v}-hover`, pre: { p: state.pressed(`#fx-${v}-hover`) } }));
const chipItems = () => CHIPS.map(([t], i) => selfRel({ name: t.replace(/@\d+$/, ''), m: `box=${t}`, p: `#${chipId(i)}` }));
const ctlAct = (o) => ({ p: async (pg) => { await installFixture(pg, o); } });
const ctlClip = (x, y, width, height) => ({ m: { x, y, width, height }, p: { x: 0, y: 0, width: 1100, height: 150 } });
screens.push(
  { name: 'controls', w: 1440, h: 1300, mockup: 'StatesControls.dc.html', panel: '?demo=board', act: ctlAct({ buttons: true }), items: buttonItems(),
    shots: [{ name: 'controls', clip: ctlClip(56, 150, 1328, 420) },
      // hover and keyboard focus together: the secondary row (the board draws every state of the row at once)
      { name: 'controls-states', clip: { m: { x: 230, y: 262, width: 830, height: 56 }, p: { x: 480, y: 0, width: 620, height: 60 } },
        pre: { p: async (pg) => { await pg.hover('#fx-secondary-hover'); await pg.keyboard.press('Shift'); await pg.focus('#fx-secondary-focus'); } } }] },
  { name: 'controls-pressed', w: 1440, h: 1300, mockup: 'StatesControls.dc.html', panel: '?demo=board', act: ctlAct({ buttons: true }), items: pressedItems(),
    // the mockup hover cell of the secondary row against the panel secondary button held down
    shots: [{ name: 'controls-pressed', clip: { m: { x: 450, y: 262, width: 200, height: 56 }, p: { x: 620, y: 0, width: 200, height: 60 } },
      pre: { p: async (pg) => { await pg.hover('#fx-secondary-hover'); await pg.mouse.down(); } } }] },
  { name: 'chips', w: 1440, h: 1300, mockup: 'StatesControls.dc.html', panel: '?demo=board', act: ctlAct({ chips: true }), items: chipItems(),
    shots: [{ name: 'chips', clip: { m: { x: 56, y: 590, width: 800, height: 420 }, p: { x: 0, y: 0, width: 1100, height: 100 } } }] },
  { name: 'button', w: 400, h: 200, mockup: 'Button.dc.html', panel: '?demo=board', act: ctlAct({ buttons: true }),
    items: [selfRel({ name: 'primary default', m: 'button', p: '#fx-primary-default' })],
    shots: [{ name: 'button', clip: { m: { x: 0, y: 0, width: 200, height: 60 }, p: { x: 0, y: 0, width: 200, height: 60 } } }] },
  { name: 'chip', w: 400, h: 200, mockup: 'Chip.dc.html', panel: '?demo=board', act: ctlAct({ chips: true }),
    items: [selfRel({ name: 'PR #58', m: 'span', p: '#fxc-0' })],
    shots: [{ name: 'chip', clip: { m: { x: 0, y: 0, width: 200, height: 60 }, p: { x: 0, y: 0, width: 200, height: 60 } } }] },
);

// menu items: normal, focus (keyboard), disabled, danger — the first menu of the board has the focused «Разрешить пути…»
// "undo" restores what a pre changed in the DOM (the cleanup of compare.js only releases the mouse and the focus)
const menuItem = (name, m, p, pre, undo) => selfRel({ name, m, p, ...(pre ? { pre: { p: pre } } : {}), ...(undo ? { undo: { p: undo } } : {}) });
screens.push(
  { name: 'controls-menu', w: 1920, h: 1300, mockup: 'StatesControls.dc.html', panel: '?demo=board',
    act: { p: viaMenu('login-rate-limit') },
    items: [
      menuItem('item normal (Пауза)', 'box=Пауза@0', 'box=Пауза'),
      menuItem('item focus (Разрешить пути…)', 'box=Разрешить пути…@0', '.task-menu [data-allow]', async (pg) => { await pg.keyboard.press('Shift'); await pg.focus('.task-menu [data-allow]'); }),
      menuItem('item hover (Пауза, vs normal)', 'box=Пауза@0', 'box=Пауза', async (pg) => { await pg.hover('.task-menu .menu-item:has-text("Пауза")'); }),
      // (the mockup draws no hover item: the hover look is read from the panel only)
      menuItem('item danger (Снять)', 'box=Снять@0', '.task-menu .menu-item.danger'),
      menuItem('item disabled (Снять)', 'box=Снять@1', '.task-menu .menu-item.danger', async (pg) => { await pg.evaluate(() => { document.querySelector('.task-menu .menu-item.danger').disabled = true; }); }, async (pg) => { await pg.evaluate(() => { document.querySelector('.task-menu .menu-item.danger').disabled = false; }); }),
      menuItem('meta (Сессии)', 'text=2', '.task-menu .mmeta'),
    ],
    shots: [{ name: 'controls-menu', clip: { m: { x: 56, y: 900, width: 500, height: 380 }, p: { x: 1230, y: 740, width: 290, height: 280 } },
      pre: { p: async (pg) => { await pg.keyboard.press('Shift'); await pg.focus('.task-menu [data-allow]'); } } }] },
);

// ---- the «Все шаги» window, task rows, bricks and goals (BoardSplitConsolePast, StatesRows, StatesBricks, StatesGoals, TaskRow, Brick, GoalRow) ----
// The task rows of the mockup are drawn by id (TaskRow root: id="<task>"), the panel rows carry data-row="<project>|<task>", so
// every element is measured from its row (x/y = the offset inside the row) and the order of the rows does not matter.
// The panel demo scenario "rows" (DemoFixture.RowsBoard) has a task in every state of the mockup board.
const PAGINATION = 'api-pagination-fix';
const popRel = { m: 'div[role=dialog]', p: '.steppop' };
const pop = (name, m, p) => ({ name, m, p, rel: popRel });
const popRows = Array.from({ length: 8 }, (_, i) => {
  const rm = `div[role=dialog] > div@${i + 1}`, rp = `.steppop .sprow@${i}`;
  return [
    pop(`step ${i + 1}`, rm, rp), pop(`step ${i + 1} mark`, `div[role=dialog] > div:nth-child(${i + 2}) > span:nth-child(1)`, `.steppop > div:nth-child(${i + 2}) .spmark`),
    pop(`step ${i + 1} name`, `div[role=dialog] > div:nth-child(${i + 2}) > span:nth-child(2) > span:nth-child(1)`, `.steppop > div:nth-child(${i + 2}) .spname`),
    pop(`step ${i + 1} sub`, `div[role=dialog] > div:nth-child(${i + 2}) > span:nth-child(2) > span:nth-child(2)`, `.steppop > div:nth-child(${i + 2}) .spsub`),
    pop(`step ${i + 1} links`, `div[role=dialog] > div:nth-child(${i + 2}) > span:nth-child(3)`, `.steppop > div:nth-child(${i + 2}) .splinks`),
  ];
}).flat();
screens.push(
  { name: 'allsteps', w: 1920, mockup: 'BoardSplitConsolePast.dc.html', panel: '?demo=rows',
    act: {
      m: async (pg) => { await pg.click(`#${PAGINATION} button[title^="Все шаги"]`); await pg.evaluate(() => document.querySelector('div[role=dialog]').scrollIntoView({ block: 'center' })); },
      // the console opens on the session of round 1 fixes («f1» of the mockup), then the window of the row opens over it
      p: async (pg) => {
        const btn = `.trow[data-row$="|${PAGINATION}"] .allsteps`;
        await pg.click(btn); await pg.click('.steppop .splink:has-text("р1 правки")'); await pg.waitForTimeout(800);
        await pg.click(btn); await pg.waitForTimeout(300); await pg.evaluate(() => document.querySelector('.steppop').scrollIntoView({ block: 'center' }));
      },
    },
    items: [
      pop('window', popRel.m, popRel.p), pop('header', 'div[role=dialog] > div:first-child', '.steppop .sph'), pop('title', 'div[role=dialog] > div:first-child > span', '.steppop .sph b'),
      pop('close', 'div[role=dialog] button[aria-label=Закрыть]', '.steppop .spx'), ...popRows,
      ...Array.from({ length: 8 }, (_, j) => pop(`link ${j + 1}`, `div[role=dialog] button@${j + 1}`, `.steppop .splink@${j}`)),
      { name: 'button Все шаги', m: `#${PAGINATION} button[title^="Все шаги"]`, p: `.trow[data-row$="|${PAGINATION}"] .allsteps`, rel: { m: `#${PAGINATION}`, p: `.trow[data-row$="|${PAGINATION}"]` } },
    ],
    shots: [{ name: 'allsteps', clip: { x: 0, y: 0, width: 1920, height: 1080 } }] },
  // the session of another step (the planner of «План») is open in the console: the filled link, the blue dot and frame of «Все шаги»
  { name: 'allsteps-other', w: 1920, mockup: 'BoardSplitConsolePast.dc.html', panel: '?demo=rows',
    act: {
      m: async (pg) => {
        const btn = `#${PAGINATION} button[title^="Все шаги"]`;
        await pg.click(btn); await pg.locator('div[role=dialog] button').nth(1).click(); await pg.waitForTimeout(800);
        await pg.click(`#${PAGINATION} button[title*="Все шаги"]`); await pg.waitForTimeout(300); await pg.evaluate(() => document.querySelector('div[role=dialog]').scrollIntoView({ block: 'center' }));
      },
      p: async (pg) => {
        const btn = `.trow[data-row$="|${PAGINATION}"] .allsteps`;
        await pg.click(btn); await pg.locator('.steppop .splink').first().click(); await pg.waitForTimeout(800);
        await pg.click(btn); await pg.waitForTimeout(300); await pg.evaluate(() => document.querySelector('.steppop').scrollIntoView({ block: 'center' }));
      },
    },
    items: [pop('window', popRel.m, popRel.p), { name: 'button Все шаги', m: `#${PAGINATION} button[title*="Все шаги"]`, p: `.trow[data-row$="|${PAGINATION}"] .allsteps`, rel: { m: `#${PAGINATION}`, p: `.trow[data-row$="|${PAGINATION}"]` } }],
    shots: [{ name: 'allsteps-other', clip: { x: 0, y: 0, width: 1920, height: 1080 } }] },
);

const rowOf = (id) => ({ m: `#${id}`, p: `.trow[data-row$="|${id}"]` });
const rowItem = (id, name, m, p) => ({ name: `${id} ${name}`, m: `#${id} ${m}`, p: `${rowOf(id).p} ${p}`, rel: rowOf(id) });
const BRICK_M = '> div:nth-child(2) > div > div > .sc-host > div';
// the parts every row has: the first line (dot, head, word, dates, right side), the brick and the «Все шаги» button
const rowParts = (id) => [
  { name: `${id} row`, m: rowOf(id).m, p: rowOf(id).p },
  rowItem(id, 'line 1', '> div:nth-child(1)', '.tl1'), rowItem(id, 'dot', '> div:nth-child(1) > span:first-child', '.tdot'),
  rowItem(id, 'head', '> div:nth-child(1) > button', '.thead'), rowItem(id, 'id', '> div:nth-child(1) > button > span:nth-child(1)', '.thead .tid'),
  rowItem(id, 'title', '> div:nth-child(1) > button > span:nth-child(2)', '.thead .ttitle'),
  rowItem(id, 'word', '> div:nth-child(1) > span[title]@0', '.tword'), rowItem(id, 'dates', '> div:nth-child(1) > span:nth-last-child(2)', '.tdates'),
  rowItem(id, 'right', '> div:nth-child(1) > span:last-child', '.tright'), rowItem(id, 'line 2', '> div:nth-child(2)', '.bwrap'),
  rowItem(id, 'brick', BRICK_M, '.brick.cur'), rowItem(id, 'brick name', `${BRICK_M} > div:first-child > span:nth-child(1)`, '.brick.cur .bn'),
  rowItem(id, 'brick time', `${BRICK_M} > div:first-child > span:nth-child(2)`, '.brick.cur .bt'),
  rowItem(id, 'all steps', 'button[title^="Все шаги"]', '.allsteps'),
];
const ROWS_IDS = ['cache-cart-totals', 'csv-export', 'login-rate-limit', 'cart-export-xlsx', PAGINATION, 'cart-badge-count', 'search-index-rebuild', 'webhook-retries', 'money-format', 'legacy-coupons'];
screens.push(
  { name: 'rows', w: 2080, h: 3300, mockup: 'StatesRows.dc.html', panel: '?demo=rows',
    act: { p: async (pg) => { await pg.click('.ended-toggle'); } },
    items: [...ROWS_IDS.flatMap(rowParts), rowItem('cache-cart-totals', 'goal chip', '.sc-host span:has(> span.sc-interp)@0', '.chip.pill.goal')],
    shots: [{ name: 'rows', clip: { m: { x: 0, y: 100, width: 1440, height: 1500 }, p: { x: 320, y: 64, width: 1200, height: 1500 } } }] },
);

// the row states of StatesRows that are not a task state: the highlight of the related rows (focus, dim; the mockup draws a second
// row of the same task for each, so the rows are taken by their index) and the open menu of a row
const rowSelf = (name, m, id) => selfRel({ name, m, p: `.trow[data-row$="|${id}"]` });
screens.push(
  { name: 'rowfocus', w: 2080, h: 3300, mockup: 'StatesRows.dc.html', panel: '?demo=rows',
    act: { p: async (pg) => { await pg.click(`.trow[data-row$="|${PAGINATION}"] .chip.holds`); await pg.waitForTimeout(300); } },
    items: [rowSelf('focus row', `#${PAGINATION}@1`, PAGINATION), rowSelf('dim row', '#webhook-retries@1', 'webhook-retries')],
    shots: [{ name: 'rowfocus', clip: { m: { x: 0, y: 2120, width: 1440, height: 310 }, p: { x: 320, y: 64, width: 1200, height: 1500 } } }] },
  // the loading row: a bar for the line and three bricks, the panel draws them in the skeleton of a project (?demo=loading)
  { name: 'rowloading', w: 2080, h: 3300, mockup: 'StatesRows.dc.html', panel: '?demo=loading',
    items: (() => { const rel = { m: '#loading', p: '.skel .trow' }; return [
      { name: 'loading row', m: rel.m, p: rel.p, rel }, { name: 'loading line', m: '#loading span@0', p: '.skel .trow .sk.line', rel },
      ...[0, 1, 2].map(i => ({ name: `loading brick ${i + 1}`, m: `#loading span@${i + 1}`, p: `.skel .trow .skb i@${i}`, rel })),
    ]; })(),
    shots: [{ name: 'rowloading', clip: { m: { x: 0, y: 2430, width: 1440, height: 160 }, p: { x: 320, y: 64, width: 1200, height: 300 } } }] },
  { name: 'rowmenu', w: 2080, h: 3300, mockup: 'StatesRows.dc.html', panel: '?demo=rows',
    act: { p: async (pg) => { await pg.click(`.menu-btn[aria-label$=" ${PAGINATION}"]`); await pg.waitForTimeout(300); } },
    items: [rowSelf('menu row', `#${PAGINATION}@2`, PAGINATION),
      { name: 'menu', m: `#${PAGINATION} [role=menu]@0`, p: '.task-menu', rel: { m: `#${PAGINATION}@2`, p: `.trow[data-row$="|${PAGINATION}"]` } },
      selfRel({ name: 'menu button', m: `#${PAGINATION} button[aria-haspopup=menu]@2`, p: `.trow[data-row$="|${PAGINATION}"] .menu-btn` })],
    shots: [{ name: 'rowmenu', clip: { m: { x: 0, y: 2590, width: 1440, height: 420 }, p: { x: 320, y: 64, width: 1200, height: 1500 } } }] },
);

// StatesGoals: one goal row per state, the panel shows one state per demo scenario (n = the row of the board, 0 deciding,
// 1 waiting, 2 human, 3 reached, 4 out). Each item is measured against the goal id of its row
const goalState = (name, demo, n, chip, ended) => {
  const root = ended ? '[data-row$="|funnel-dashboard"]' : '.goal-group';
  const rel = { m: `text=funnel-dashboard@${n}`, p: root + ' .tid' };
  const g = (nm, m, p) => ({ name: `${name} ${nm}`, m, p, rel });
  return { name, w: 2080, h: 2200, mockup: 'StatesGoals.dc.html', panel: `?demo=${demo}`,
    act: ended ? { p: async (pg) => { await pg.click('.ended-toggle'); } } : undefined,
    items: [{ name: `${name} id`, m: rel.m, p: rel.p, rel },
      g('title', `text=Дашборд воронки продаж: от визита до оплаты@${n}`, root + ' .ttitle'),
      g('chip', 'box=' + chip, root + ' .chip.pill'), g('word', `span[title^="Сессия цели"]@${n}`, root + ' .tword'),
      g('dates', `text=создана вчера · работа с 22:10@${n}`, root + ' .tdates')],
    shots: [{ name, clip: { m: { x: 0, y: 40 + n * 230, width: 1440, height: 230 }, p: { x: 320, y: 64, width: 1200, height: 400 } } }] };
};
screens.push(goalState('goals-deciding', 'goaldeciding', 0, 'цель · круг 2 из 10 · сделано 3/3'), goalState('goals-reached', 'goalreached', 3, 'цель · круг 3 из 10 · сделано 6/6', true), goalState('goals-out', 'goalout', 4, 'цель · круг 10 из 10 · сделано 9/12'));

// StatesBricks draws the bricks in fixed cells, the panel stretches them over the row: the sizes of the cell are not compared, only
// the text of each brick (name, time, note) and its colours; every kind of the mockup is paired with the row of the "rows" scenario
// that has the brick of the same kind (the root of the brick is taken through its name)
const brickKind = (kind, mname, id, extra = []) => [
  selfRel({ name: `${kind} name`, m: `text=${mname}@${extra[0] || 0}`, p: `.trow[data-row$="|${id}"] .brick.cur .bn` }),
  selfRel({ name: `${kind} time`, m: `text=${extra[1]}`, p: `.trow[data-row$="|${id}"] .brick.cur .bt` }),
];
screens.push(
  { name: 'bricks', w: 2080, h: 3300, mockup: 'StatesBricks.dc.html', panel: '?demo=rows',
    act: { p: async (pg) => { await pg.click('.ended-toggle'); } },
    items: [
      ...brickKind('run', 'Реализация', 'cache-cart-totals', [1, '18 мин']),
      ...brickKind('wait', 'Обсуждение', 'csv-export', [0, 'ждёт 3 ч']),
      ...brickKind('queue', 'Очередь', 'cart-badge-count', [1, '3-я']),
      ...brickKind('hold', 'Реализация', 'search-index-rebuild', [2, 'на паузе']),
      ...brickKind('fail', 'Реализация · CI', 'login-rate-limit', [0, '45 мин']),
      ...brickKind('cancelled', 'Снята на ревью', 'legacy-coupons', [0, '10 дек']),
      ...brickKind('blocked', 'Очередь', 'cart-export-xlsx', [0, 'стоит 25 мин']),
      // note, action buttons and the dot of the hooks
      ...[['run', 'Пишет тесты для totals_cache.py.', 'cache-cart-totals'], ['wait', 'Обсудить и одобрить план: нужен выбор формата дат.', 'csv-export'],
        ['fail', 'CI падает на test_cart_totals — тест не из этой задачи.', 'login-rate-limit'], ['queue', 'Начнётся, когда освободится сессия.', 'cart-badge-count'],
        ['hold', 'Очередь продолжит с того же места.', 'search-index-rebuild']].map(([k, text, id]) => selfRel({ name: `${k} note`, m: `text=${text}`, p: `.trow[data-row$="|${id}"] .brick.cur .note` })),
      selfRel({ name: 'ci chip', m: 'button[aria-haspopup=dialog]@0', p: '.trow[data-row$="|api-pagination-fix"] .ci-chip' }),
      selfRel({ name: 'ci chip (hover cell)', m: 'button[aria-haspopup=dialog]@1', p: '.trow[data-row$="|api-pagination-fix"] .ci-chip' }),
      selfRel({ name: 'wait action', m: 'box=Одобрить план', p: '.trow[data-row$="|csv-export"] .bacts button@0' }),
      selfRel({ name: 'fail action', m: 'box=Повторить@0', p: '.trow[data-row$="|login-rate-limit"] .bacts button@0' }),
      selfRel({ name: 'hold action', m: 'box=Продолжить', p: '.trow[data-row$="|search-index-rebuild"] .bacts button@0' }),
    ],
    shots: [{ name: 'bricks', clip: { m: { x: 0, y: 100, width: 1440, height: 1000 }, p: { x: 320, y: 64, width: 1200, height: 1500 } } }] },
);

// the Events tab (EventsScreen): the mockup page is 1400 px wide at the top-left of its board, the panel page is centred in the
// centre column. Everything is measured from the h1; the demo events (and their count) are not the mockup's, so only the
// look of the heading, the day groups, the cards and a row is compared. The panel tab is opened through the hash.
const evRel = { m: 'h1', p: '#events h1' };
const ev = (name, m, p) => ({ name, m, p, rel: evRel });
screens.push(
  { name: 'events', w: 1920, mockup: 'EventsScreen.dc.html', panel: '?demo=board#events',
    items: [
      { name: 'title', m: evRel.m, p: evRel.p, rel: evRel },
      ev('count', 'h1 + span', '#evcount'),
      ev('first day heading', 'h2@0', '#evlist h2@0'), ev('second day heading', 'h2@1', '#evlist h2@1'),
      ev('first card', 'ol@0', '#evlist ol@0'), ev('first row', 'li@0', '#evlist li@0'), ev('second row', 'li@1', '#evlist li@1'),
      ev('first time', 'time@0', '#evlist time@0'),
    ],
    shots: [{ name: 'events', clip: { m: { x: 0, y: 0, width: 1920, height: 1080 }, p: { x: 0, y: 0, width: 1920, height: 1080 } } }] },
);

module.exports = { screens };
