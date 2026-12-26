// Screenshots for the root README: node readme-shots.mjs [--panel http://127.0.0.1:8766] [--out ../../docs/img]
// Start the demo panel with the English interface first:
//   AIFLOW_LANG=en dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8766
// The demo fixture keeps Russian task titles, descriptions and questions, so every JSON answer of the panel goes
// through the map below (page.route); a visible Cyrillic letter that the map misses fails the run.
import { chromium } from 'playwright';
import fs from 'node:fs';
import path from 'node:path';

const a = process.argv.slice(2), opt = {};
for (let i = 0; i < a.length; i += 2) opt[a[i].replace(/^--/, '')] = a[i + 1];
const PANEL = opt.panel || 'http://127.0.0.1:8766';
const OUT = path.resolve(opt.out || path.join(import.meta.dirname, '../../docs/img'));

// Russian fragment -> English. Longer fragments are replaced first.
const MAP = {
  'CI не удалось починить': 'CI could not be fixed',
  'CI падает на test_cart_totals — тест не из этой задачи.': 'CI fails on test_cart_totals — the test is not from this task.',
  'CSV-выгрузка заказов': 'CSV export of orders',
  'Claude Code запретил действие': 'Claude Code denied an action',
  'PDF-счета с QR-кодом оплаты': 'PDF invoices with a payment QR code',
  'SQL витрины для дашборда воронки': 'Mart SQL for the funnel dashboard',
  'после_merge': 'after_merge',
  ': ревью': ': review',
  ': реализация': ': implementation',
  ': снята': ': cancelled',
  ': обсуждение плана': ': plan discussion',
  ': смержено': ': merged',
  ': ждёт ревью': ': waiting for review',
  ': планирование': ': planning',
  ': в очереди': ': queued',
  ': нужен человек': ': needs a human',
  ': цель: идёт круг задач': ': goal: a round of tasks is running',
  'Вебхук возвратов': 'Refund webhook',
  'Витрина воронки продаж': 'Sales funnel mart',
  'Внутреннее': 'Internal',
  'Выгрузки CRM': 'CRM exports',
  'Дашборд воронки продаж: от визита до оплаты': 'Sales funnel dashboard: from visit to payment',
  'Еженедельный отчёт по воронке': 'Weekly funnel report',
  'Ждёт свободного места: до 2 сессий параллельно.': 'Waits for a free slot: up to 2 sessions in parallel.',
  'Индекс заказов по дате': 'Orders index by date',
  'Какие события слать по умолчанию?': 'Which events should be sent by default?',
  'Кеш ленты без сети': 'Offline feed cache',
  'Кешировать итоги корзины': 'Cache cart totals',
  'Лимит попыток входа': 'Login attempt limit',
  'Магазин': 'Shop',
  'Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md': 'Panel mockup: check it for interface tasks. What to change is in HANDOFF.md',
  'Настройки push-уведомлений': 'Push notification settings',
  'Недельный отчёт и SQL для дашборда.': 'Weekly report and SQL for the dashboard.',
  'Обсудить и одобрить план: три варианта формата дат.': 'Discuss and approve the plan: three date format options.',
  'Определения метрик воронки': 'Funnel metric definitions',
  'Пагинация в API заказов': 'Pagination in the orders API',
  'Пересборка поискового индекса': 'Search index rebuild',
  'Пишет запросы витрины и тесты на них.': 'Writes the mart queries and tests for them.',
  'Пишет тесты для totals_cache.py': 'Writes tests for totals_cache.py',
  'Подсказки в поиске товаров': 'Product search suggestions',
  'Реальные обезличенные заказы для интеграционных тестов': 'Real anonymised orders for integration tests',
  'Ревью прошло; мерж ждёт зелёной сборки develop.': 'Review passed; the merge waits for a green develop build.',
  'Собирает запрос к витрине заказов; тесты отчёта пишутся.': 'Builds the query to the orders mart; the report tests are being written.',
  'Собрать события воронки в витрину.': 'Collect funnel events into a mart.',
  'Собрать события воронки в витрину: события, витрина, тесты.': 'Collect funnel events into a mart: events, mart, tests.',
  'События воронки в хранилище': 'Funnel events in the warehouse',
  'Спека метрик': 'Metrics spec',
  'Ставки НДС из справочника': 'VAT rates from the reference',
  'Старый API корзины': 'Old cart API',
  'Сырые выгрузки CRM за 2026 — образцы для тестов витрины': 'Raw CRM exports for 2026 — samples for the mart tests',
  'Тесты витрины воронки': 'Funnel mart tests',
  'Тёмная тема настроек': 'Dark theme for settings',
  'Фикстуры заказов': 'Order fixtures',
  'вопрос планировщика: какие события слать по умолчанию?': 'planner question: which events should be sent by default?',
  'посмотрите упавший тест и решите: чинить здесь или отдельной задачей': 'look at the failing test and decide: fix it here or as a separate task',
  'ревью и мерж продолжатся сами, когда сборка базовой ветки позеленеет': 'review and merge will continue by themselves when the base branch build turns green',
  'ревьюер и исполнитель не договорились за отведённые раунды': 'the reviewer and the worker did not agree within the allowed rounds',
  'сессия закончила ход без отчёта': 'the session ended its turn without a report',
  'сессия просит решения': 'the session asks for a decision',
  'круг 2 из 10: идут weekly-report, funnel-sql': 'round 2 of 10: weekly-report, funnel-sql are running',
  'круг 2 из 10: идут задачи круга': 'round 2 of 10: the round tasks are running',
  'на паузе: очередь проекта остановлена': 'paused: the project queue is stopped',
  'одобренный PR не мержится': 'the approved PR does not merge',
  'проверки CI не появились': 'CI checks did not appear',
  'защищённые пути': 'protected paths',
  'обсуждение плана': 'plan discussion',
  'ждёт исполнителя': 'waiting for a worker',
  'ждёт ревью': 'waiting for review',
  'нужен человек': 'needs a human',
  'планирование': 'planning',
  'реализация': 'implementation',
  'ревью плана': 'plan review',
  'р1 · правки': 'r1 · fixes',
  'р1 · ревью': 'r1 · review',
  'р2 · ревью': 'r2 · review',
  'в очереди': 'queued',
  'смержено': 'merged',
  'снята': 'cancelled',
  'ревью, раунд 2': 'review, round 2',
  'Читаю дифф PR: 4 файла, +120 −18.': 'Reading the PR diff: 4 files, +120 −18.',
  'Проверяю курсор страницы на пустом списке…': 'Checking the page cursor on an empty list…',
  'ревью': 'review',
  'мерж': 'merge',
  'План': 'Plan',
  'Реализация': 'Implementation',
  'Ревью': 'Review',
};
const KEYS = Object.keys(MAP).sort((x, y) => y.length - x.length);
const tr = s => KEYS.reduce((t, k) => t.split(k).join(MAP[k]), s);
const deep = v => typeof v === 'string' ? tr(v) : Array.isArray(v) ? v.map(deep) : v && typeof v === 'object'
  ? Object.fromEntries(Object.entries(v).map(([k, x]) => [k, deep(x)])) : v;

const terminalLeft = new Set();
/**
 * The socket of the page brings the board and the news of the chats: each message goes through the map. What comes for
 * the chat of the session `held` stays away.
 */
async function live(page, held) {
  await page.routeWebSocket(/\/api\/live\?/, ws => {
    const server = ws.connectToServer(), subs = new Set();
    server.onMessage(m => {
      const message = JSON.parse(m);
      if (!subs.has(message.sub)) ws.send(JSON.stringify(deep(message)));
    });
    ws.onMessage(m => {
      const { type, sub, sid } = JSON.parse(m);
      if (type === 'chat' && sid === held) subs.add(sub);
      server.send(m);
    });
  });
}

async function english(page) {
  await live(page);
  // the terminal of the console is a WebSocket: its frames go through the same map
  await page.routeWebSocket(/\/(ws|term)/, ws => {
    const server = ws.connectToServer();
    server.onMessage(m => {
      const text = tr(typeof m === 'string' ? m : m.toString('utf8'));
      // the xterm canvas has no DOM text: the translated frames are what it draws
      for (const line of text.split(/\r?\n/)) if (/[А-Яа-яЁё]/.test(line)) terminalLeft.add(line.replace(/\x1b\[[0-9;]*m/g, '').trim());
      ws.send(typeof m === 'string' ? text : Buffer.from(text, 'utf8'));
    });
    ws.onMessage(m => server.send(m));
  });
  await page.route(u => u.pathname.startsWith('/api/'), async route => {
    const r = await route.fetch();
    if (!(r.headers()['content-type'] || '').includes('json')) return route.fulfill({ response: r });
    await route.fulfill({ response: r, json: deep(await r.json()) });
  });
}

// the page must show no Cyrillic text; the terminal draws on a canvas, so its frames are checked as they pass
async function noCyrillic(page, name) {
  if (terminalLeft.size) throw new Error(`${name}: Cyrillic text left in the terminal:\n  ` + [...terminalLeft].join('\n  '));
  const bad = await page.evaluate(() => {
    const out = [], w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n; (n = w.nextNode());) if (/[А-Яа-яЁё]/.test(n.textContent) && n.parentElement && n.parentElement.offsetParent) out.push(n.textContent.trim().slice(0, 80));
    for (const e of document.querySelectorAll('[placeholder]')) if (/[А-Яа-яЁё]/.test(e.getAttribute('placeholder'))) out.push(e.getAttribute('placeholder'));
    return out;
  });
  if (bad.length) throw new Error(`${name}: Cyrillic text left:\n  ` + [...new Set(bad)].join('\n  '));
}

// The task rows of the board: they are there once the first state came.
const BOARD = `document.querySelector('button[data-head]')`;
// The chat of the demo's session, in the console next to the board.
async function openChat(page) {
  await page.locator('[data-row$="search-suggest"] button[data-head]').click();
  await page.locator('.chat:visible .box textarea').waitFor();
  await page.getByTitle(/^Change the model/).waitFor();
}

// The demo session waits for the answer to its question. The chat shots show another moment of it: the user has stopped
// the answer to a second message (so it can be edited) and writes the next one.
const SESSION = 'opencode-5e1a2b3c';
function stoppedTurn({ status, events, ...rest }) {
  const last = events.at(-1);
  let seq = last.seq;
  const at = new Date().toISOString();
  const E = (kind, fields) => ({ v: 1, seq: ++seq, at, turn: 2, kind, ...fields });
  return {
    ...rest,
    status: { ...status, status: 'idle', waiting_for: null, edit: { turn: 2, rewind: true } },
    events: [
      ...events.filter(e => e.kind !== 'ask'),
      E('turn_start', { model: status.model, effort: status.effort, agent: 'build' }),
      E('user', { id: 'msg_u2', source: 'panel', text: 'Sort the suggestions by popularity and add the brands.' }),
      E('text', { id: 'prt_x3', text: 'Adding a popularity rank to `search/suggest.py` first.' }),
      E('turn_end', { reason: 'interrupted' }),
    ],
  };
}

async function patchChat(page) {
  await page.route(u => u.pathname === `/api/session/${SESSION}/history`, async route => {
    const r = await route.fetch();
    await route.fulfill({ response: r, json: stoppedTurn(deep(await r.json())) });
  });
  await live(page, SESSION); // it would bring the original status back
}

async function typeMessage(page) {
  const field = page.locator('.chat:visible .box textarea');
  await field.click();
  await page.keyboard.type('Sort by **popularity**, and keep `limit` at 8.');
  await page.keyboard.press('Shift+Enter');
  await page.keyboard.type('> New products first');
  await page.keyboard.press('Shift+Enter');
  await page.keyboard.type('That is for later: popular ones go first.');
}

const SHOTS = {
  panel: { url: '/?demo=board', ready: BOARD, viewport: [1920, 1080] },
  stats: { url: '/?demo=board#stats', ready: `document.querySelectorAll('[data-day]').length > 20`, viewport: [1800, 1308] },
  console: {
    url: '/?demo=console', viewport: [1920, 1080], ready: BOARD,
    async setup(page) {
      await openChat(page);
      await page.waitForTimeout(1200);
      await page.mouse.move(5, 5);
    },
  },
  chat: {
    url: '/?demo=console', viewport: [1920, 800], ready: BOARD, element: '.place.chat:visible', before: patchChat,
    async setup(page) {
      await openChat(page);
      await page.getByRole('button', { name: 'Edit', exact: true }).waitFor();
      await typeMessage(page);
      await page.mouse.move(5, 5);
    },
  },
  'chat-model': {
    url: '/?demo=console', viewport: [1920, 800], ready: BOARD, element: '.place.chat:visible', before: patchChat,
    async setup(page) {
      await openChat(page);
      await page.getByRole('button', { name: 'Edit', exact: true }).waitFor();
      await page.locator('[aria-haspopup="dialog"][title^="Change the model"]').click();
      await page.getByRole('dialog').getByText('deepseek/deepseek-v4-lite').first().waitFor();
      await page.mouse.move(5, 5);
    },
  },
  settings: {
    url: '/?demo=board#settings', viewport: [1920, 1080], ready: `/aiflow \\S/.test(document.querySelector('#settings-version .version')?.textContent) && document.querySelector('#settings-tools .rows')`,
    async setup(page) { await page.evaluate(() => document.querySelector('#settings-tools').scrollIntoView()); await page.waitForTimeout(300); },
  },
};

const only = opt.only ? opt.only.split(',') : Object.keys(SHOTS);
const browser = await chromium.launch({ channel: 'msedge' });
let failed = false;
for (const name of only) {
  const sc = SHOTS[name];
  const ctx = await browser.newContext({ viewport: { width: sc.viewport[0], height: sc.viewport[1] }, colorScheme: 'light', locale: 'en-US', bypassCSP: true });
  await ctx.addInitScript(() => { try { localStorage.setItem('aiflow.lang', 'en'); localStorage.setItem('aiflow.theme', 'light'); } catch (e) {} });
  const page = await ctx.newPage();
  await english(page);
  try {
    if (sc.before) await sc.before(page); // after english(): the later route wins
    await page.goto(PANEL + sc.url);
    await page.waitForFunction(sc.ready, null, { timeout: 20000 });
    if (sc.setup) await sc.setup(page);
    await page.waitForTimeout(700);
    // the panel's bilingual label (a fixed Russian / English pair in the page)
    await page.evaluate(() => {
      const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
      for (let n; (n = w.nextNode());) if (n.textContent.includes('Язык интерфейса / ')) n.textContent = n.textContent.replace('Язык интерфейса / ', '');
    });
    // the page itself does not scroll, only the centre of the dock
    if (name !== 'settings') await page.evaluate(() => document.querySelector('.dock > .centre').scrollTo(0, 0));
    await noCyrillic(page, name);
    fs.mkdirSync(OUT, { recursive: true });
    const file = path.join(OUT, `${name}.png`);
    if (sc.element) await page.locator(sc.element).screenshot({ path: file });
    else await page.screenshot({ path: file });
    console.log('written ' + name + '.png');
  } catch (e) { failed = true; console.error(e.message); }
  await page.unrouteAll({ behavior: 'ignoreErrors' });
  await ctx.close();
}
await browser.close();
process.exit(failed ? 1 : 0);
