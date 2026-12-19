// The design's own data, turned into the answers of the panel API, so the panel shows what the mockup shows.
// Sources: UsageScreen.dc.html (DATA, week), UsageLimits.dc.html (default providers), UsageLimitsStates.dc.html (hot, none).

const WIN_ID = { '5 часов': 'five_hour', 'Неделя': 'week', 'Месяц': 'month' };

// design window → service window (LimitModels): the state as the design computes it
function window(w, now) {
  const secs = w.len * (w.unit === 'h' ? 3600 : 86400);
  const idle = !w.elapsed && !w.used;
  if (idle) return { id: WIN_ID[w.label], state: 'idle', used_percent: 0, resets_at: null, window_seconds: secs, started_at: null, elapsed: null, target_percent: null, runs_out_at: null };
  const used = Math.max(0, Math.min(100, w.used)), target = Math.round(w.elapsed * 100);
  const rate = w.elapsed > 0 ? used / w.elapsed : 0;
  const runOut = rate > 100 ? (100 - used) / rate * secs : null;  // seconds
  const state = used >= 100 ? 'out' : used >= 90 ? 'high' : runOut != null && used > target + 3 ? 'pace' : 'ok';
  const resets = new Date(now + (1 - w.elapsed) * secs * 1000);
  return {
    id: WIN_ID[w.label], state, used_percent: used, resets_at: resets.toISOString(), window_seconds: secs,
    started_at: new Date(resets - secs * 1000).toISOString(), elapsed: w.elapsed, target_percent: target,
    runs_out_at: runOut != null && state !== 'out' ? new Date(now + runOut * 1000).toISOString() : null,
  };
}

export function limits(providers) {
  const now = Date.now();
  return {
    warn_percent: 90,
    providers: providers.map(p => ({
      id: p.name.toLowerCase(), name: p.name, plan: p.plan, source: p.name === 'Claude' ? 'claude_code' : 'opencode_api',
      status: p.windows.length ? 'ok' : 'error', reason: p.windows.length ? null : 'no_key', note: p.note || null,
      fetched_at: new Date(now - 60000).toISOString(), state: null, windows: p.windows.map(w => window(w, now)),
    })),
  };
}

export const LIMITS_DEFAULT = [
  { name: 'Claude', plan: 'Max', windows: [
    { label: '5 часов', used: 3, elapsed: 122 / 300, len: 5, unit: 'h', reset: 'в 12:10' },
    { label: 'Неделя', used: 44, elapsed: 3.5 / 7, len: 7, unit: 'd', reset: 'пн 20:00' } ] },
  { name: 'opencode', plan: 'Go', windows: [
    { label: '5 часов', used: 62, elapsed: 0.4, len: 5, unit: 'h', reset: 'в 12:10' },
    { label: 'Неделя', used: 30, elapsed: 4 / 7, len: 7, unit: 'd', reset: 'пн 20:00' },
    { label: 'Месяц', used: 71, elapsed: 18 / 31, len: 31, unit: 'd', reset: '1 янв' } ] },
];
export const LIMITS_HOT = [
  { name: 'Claude', plan: 'Max', windows: [
    { label: '5 часов', used: 94, elapsed: 0.8, len: 5, unit: 'h', reset: 'в 12:10' },
    { label: 'Неделя', used: 81, elapsed: 5 / 7, len: 7, unit: 'd', reset: 'пн 20:00' } ] },
  { name: 'opencode', plan: 'Go', windows: [
    { label: '5 часов', used: 100, elapsed: 0.7, len: 5, unit: 'h', reset: 'в 12:10' },
    { label: 'Неделя', used: 58, elapsed: 4 / 7, len: 7, unit: 'd', reset: 'пн 20:00' },
    { label: 'Месяц', used: 88, elapsed: 25 / 31, len: 31, unit: 'd', reset: '1 янв' } ] },
];
export const LIMITS_NONE = [
  { name: 'Claude', plan: 'Max', windows: [
    { label: '5 часов', used: 0, elapsed: 0, len: 5, unit: 'h', reset: 'в 12:10' },
    { label: 'Неделя', used: 12, elapsed: 2 / 7, len: 7, unit: 'd', reset: 'пн 20:00' } ] },
  { name: 'opencode', plan: 'Go', windows: [], note: 'opencode не отдал лимиты: нет ключа или сервис недоступен. Расход в «Расходе» считается по журналам.' },
];

// UsageScreen DATA (week): label, model, cycles, input, output, cache read, cache write (thousands of tokens), cost $
const DATA = [
  { key: 'shop-api', tasks: [
    ['api-pagination-fix', 'opus 5.5', 214, 182, 96, 14800, 640, 31.9], ['api-pagination-fix · ревью', 'deepseek v4 · opencode', 58, 410, 22, 1900, 0, 0.9],
    ['login-rate-limit', 'opus 5.5', 167, 140, 71, 11200, 520, 24.6], ['csv-export', 'opus 5.5', 41, 38, 19, 2400, 180, 5.8],
    ['cache-cart-totals', 'sonnet 5.5', 96, 88, 44, 6100, 300, 4.1] ] },
  { key: 'mobile-app', tasks: [
    ['dark-mode', 'opus 5.5', 188, 160, 102, 13300, 610, 29.4], ['offline-cache', 'opus 5.5', 121, 104, 58, 8700, 400, 19.2],
    ['offline-cache · ревью', 'deepseek v4 · opencode', 44, 300, 16, 1400, 0, 0.6], ['push-settings', 'opus 5.5', 22, 21, 9, 1100, 90, 2.7] ] },
  { key: 'billing-worker', tasks: [
    ['invoice-pdf', 'opus 5.5', 142, 120, 66, 9800, 450, 21.7], ['invoice-pdf · ревью', 'deepseek v4 · opencode', 71, 520, 28, 2300, 0, 1.1] ] },
  { key: 'analytics', tasks: [['weekly-report', 'sonnet 5.5', 77, 70, 31, 4600, 260, 3.2]] },
  { key: 'docs-site', tasks: [['search-index-rebuild', 'sonnet 5.5', 39, 35, 14, 2100, 120, 1.5]] },
];
const MODEL = { 'opus 5.5': 'claude-opus-5-5', 'sonnet 5.5': 'claude-sonnet-5-5', 'deepseek v4 · opencode': 'deepseek-v4 · opencode' };

// the answer of /api/usage (UsageReport.Report) with the design's rows
export function usage() {
  const task = (t) => ({ id: t[0].replace(' · ревью', ''), label: t[0], kind: t[0].includes('ревью') ? 'reviewer' : 'task', model: MODEL[t[1]],
    cycles: t[2], input: t[3] * 1000, output: t[4] * 1000, cache_read: t[5] * 1000, cache_write: t[6] * 1000, cost: t[7] });
  const rows = DATA.map(p => ({ project: p.key, name: p.key, tasks: p.tasks.map(task) }));
  const all = rows.flatMap(r => r.tasks), oc = all.filter(t => t.kind === 'reviewer'), cl = all.filter(t => t.kind !== 'reviewer');
  const io = (ts) => ts.reduce((a, t) => a + t.input + t.output + t.cache_write, 0);
  const sum = (k) => all.reduce((a, t) => a + t[k], 0);
  return {
    rows, unpriced: [],
    totals: { claude_tokens: io(cl), opencode_tokens: io(oc), opencode_tasks: oc.length,
      cache_percent: Math.round(sum('cache_read') / (sum('input') + sum('cache_read') + sum('cache_write')) * 100), cost: sum('cost') },
  };
}
