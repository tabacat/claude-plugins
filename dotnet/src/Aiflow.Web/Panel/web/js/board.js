// The board: task rows of every project.
// Moved from the inline script of ui.html; it only declares (no init: it had no top-level statements).
import { S } from "./state.js";
import { CHEV, SERVER, T, esc, prButton, showEnded } from "./core.js";
import { cyclesTitle, cyclesTotal, dis, fullTime, newestCreatedFirst, newestFirst, num, rowMoney, time, tokens } from "./actions.js";
import { waitActs } from "./usage.js";
import { goalTag, isClosed, isEnded, serveChip } from "./columns.js";
import { GOAL_WORD, goalBrick, goalChip, goalCur, goalLog, goalOpen, goalRound, goalRounds, roundResult, tasksWord } from "./goals.js";
import { holdsChip, refOf, related, stateOf, stepCount } from "./deps.js";
import { amChip, amHook, ciChip } from "./ci.js";
import { SS_ICON, bricks, extSid, headItem, openedKey, ssAttrs, stepsWin } from "./bricks.js";

export function renderBoard(p) {
  const k = esc(p.key);
  let html = "";
  // завершённые задачи (смержено, выполнено, снято) — свёрнутым списком под активными
  // вопрос с ответом ничего не ждёт: он сворачивается вместе с завершёнными, но его ещё можно дополнить
  // задачи цели этой доски — внутри группы цели, не отдельными строками (у снятой или достигнутой цели — только закрытые)
  const goalRows = new Map(p.tasks.filter(t => t.kind === "goal" && t.goal_info).map(t => [t.id, t]));
  const isKid = t => !!t.goal && goalRows.has(t.goal) && (!isEnded(goalRows.get(t.goal)) || isEnded(t));
  const goalsFirst = (a, b) => (a.goal_info ? 0 : 1) - (b.goal_info ? 0 : 1);
  const active = p.tasks.filter(t => !isEnded(t) && !isKid(t)).sort((a, b) => goalsFirst(a, b) || newestCreatedFirst(a, b));
  const ended = p.tasks.filter(t => isEnded(t) && !isKid(t)).sort(newestFirst);
  if (!p.tasks.length) {
    html += `<div class="empty">${SERVER ? T("Задач нет. Нажмите «Дать задачу» и заполните форму.",
      "No tasks. Press “Give a task” and fill in the form.") : T("Задач нет. Нажмите «Дать задачу» и напишите в открывшемся чате, что сделать.",
      "No tasks. Press “Give a task” and write in the chat that opens what to do.")}</div>`;
  } else if (!active.length) {
    html += `<div class="empty">${T("Активных задач нет.", "No active tasks.")}</div>`;
  }
  const rel = S.hl ? related(S.hl) : null;
  // даты строки: создана, обновлена, когда последний раз шла работа
  const datesOf = (t) => {
    // у задачи из очень старой версии даты создания может не быть: тогда только обновление
    const upd = t.updated_at || t.created_at;
    // когда по задаче последний раз шла работа (сессия писала, ревьюер читал): «обновлена» — только смена стадии
    const worked = t.active_at ? ` · <span title="${T("Сессия или ревью последний раз работали", "The session or the review last worked")} ${esc(fullTime(t.active_at))}">${T("работа в", "active at")} ${esc(time(t.active_at))}</span>` : "";
    return !upd ? ""
      : t.created_at ? `<span class="tdates" title="${T("Создана", "Created")} ${esc(fullTime(t.created_at))}; ${T("обновлена", "updated")} ${esc(fullTime(upd))}">${T("создана", "created")} ${esc(time(t.created_at))} · ${T("обновлена", "updated")} ${esc(time(upd))}${worked}</span>`
      : `<span class="tdates" title="${T("Обновлена", "Updated")} ${esc(fullTime(upd))}">${T("обновлена", "updated")} ${esc(time(upd))}${worked}</span>`;
  };
  // Все действия задачи — в меню «⋯»
  const menuOf = (t) => {
    const id = esc(t.id), me = refOf(p.key, t.id);
    const mi = (attrs, label, title, extra = "", meta = "") => `<button type="button" role="menuitem" class="menu-item${extra}" ${attrs} title="${title}"><span>${label}</span>${meta ? `<span class="mmeta">${meta}</span>` : ""}</button>`;
    const items = [];
    const nses = SERVER ? 0 : (t.sessions || []).length;  // переписку читает только служба: журналы на её диске
    if (nses) items.push(mi(`data-sessions="${id}" data-project="${k}"`, T("Сессии", "Sessions"), T("Переписка сессий задачи — только чтение", "The task's session transcripts — read only"), "", nses));
    if (!SERVER && t.reviewer_session) items.push(mi(`data-act="open_reviewer" data-project="${k}" data-id="${id}"`, T("Ревьюер", "Reviewer"), T("Открыть сессию ревьюера opencode в терминале", "Open the opencode reviewer session in a terminal")));
    // внешний терминал — редкое действие: claude attach в Windows Terminal, а не консоль панели
    const ext = SERVER ? "" : extSid(t);
    if (ext) items.push(mi(`data-ext="${esc(ext)}" data-project="${k}" data-id="${id}"`, T("Во внешнем терминале", "In an external terminal"), T("Открыть текущую сессию в Windows Terminal (claude attach)", "Open the current session in Windows Terminal (claude attach)")));
    if (!isClosed(t)) {
      if (items.length) items.push(`<div class="menu-sep" role="separator"></div>`);
      if (t.asks_paths && !SERVER) items.push(mi(`data-allow="${id}" data-project="${k}"`, T("Разрешить пути…", "Allow paths…"), T("Задаче нужен защищённый путь", "The task needs a protected path") + (t.wants_paths && t.wants_paths.length ? ": " + esc(t.wants_paths.join(", ")) : "")));
      if (["new", "planning", "plan_check", "plan_review", "approved", "discussing", "needs_human"].includes(t.state)) items.push(mi(`data-after="${id}" data-project="${k}"`, T("После…", "After…"), T("Начать задачу после другой", "Start the task after another one") + (t.depends_on && t.depends_on.length ? T(". Сейчас ждёт: ", ". Now waits for: ") + esc(t.depends_on.join(", ")) : "")));
      if (!SERVER) items.push(mi(`data-files="${id}" data-project="${k}"`, T("Добавить файлы…", "Add files…"), T("Приложить файлы с этого компьютера: они лягут в папку задачи, а её сессия получит их пути", "Attach files from this computer: they go to the task folder, and its session gets their paths")));
      items.push(mi(`data-amend="${id}" data-project="${k}"`, T("Дополнить…", "Amend…"), T("Добавить правку к идущей задаче", "Add a change to the running task"), "", t.amend_pending ? esc(t.amend_pending) + T(" ждёт", " pending") : ""));
      items.push(mi(`data-act="${t.hold ? "unhold" : "hold"}" data-project="${k}" data-id="${id}"${dis(p.key, t.id)}`, t.hold ? T("Продолжить", "Resume") : T("Пауза", "Pause"), t.hold ? T("Снять задачу с паузы: очередь продолжит её с того же места", "Resume the task: the queue continues it from where it stopped") : T("Поставить задачу на паузу: очередь не запускает и не будит её сессии, идущий ход доработает", "Pause the task: the queue does not start or wake its sessions, a running turn finishes")));
      items.push(`<div class="menu-sep" role="separator"></div>`);
      items.push(mi(`data-cancel="${id}" data-project="${k}"${dis(p.key, t.id)}`, T("Снять", "Cancel"), T("Остановить сессии задачи и закрыть её PR", "Stop the task's sessions and close its PR"), " danger"));
    }
    const mk = me, open = S.openMenu === mk;
    return items.length ? `<div class="menu-wrap"><button type="button" class="menu-btn" data-menu="${esc(mk)}" aria-haspopup="menu" aria-expanded="${open}" title="${T("Действия задачи", "Task actions")}" aria-label="${T("Действия задачи", "Task actions")} ${id}">⋯</button>${open ? `<div class="task-menu" role="menu" aria-label="${T("Действия задачи", "Task actions")} ${id}">${items.join("")}</div>` : ""}</div>` : "";
  };
  // kid — подпись задачи круга внутри группы цели («круг 2 · одобряет очередь») вместо метки цели
  const row = (t, kid) => {
    const st = stateOf(p, t), id = esc(t.id), me = refOf(p.key, t.id);
    const live = st.kind === "run" && t.session && t.session.state === "working";
    const dot = `<span class="tdot ${st.dot}">${live ? `<span class="halo"></span>` : ""}</span>`;
    // голова строки — id и название одной кнопкой: открывает текущую сессию задачи в консоли (Enter — сам button).
    // Сессий в session_steps нет, а сессия задачи есть — open_session по задаче, как раньше; на сервере — просто текст
    const opened = openedKey(p, t), target = SERVER ? null : headItem(t);
    const pv = target && target.key !== opened ? target.key : "";
    const headTip = (t.session_now ? T(`Открыть консоль: ${t.session_now.label}`, `Open the console: ${t.session_now.label}`) : T("Открыть консоль сессии", "Open the session console")) + " (Enter)";
    const headIn = `<span class="tid">${id}</span><span class="ttitle">${esc(t.title)}</span>`;
    const term = `<span class="tterm" aria-hidden="true">${SS_ICON}</span>`;
    const headCls = `thead${opened ? " con" : ""}`;
    // у открытой задачи без сессий голова тоже открывает консоль: вкладка «сессии ещё нет» сама оживёт, когда сессия начнётся
    const noneYet = !SERVER && !(t.session && t.session.id) && !isClosed(t) && t.state !== "answered";
    const head = target ? `<button type="button" class="${headCls}" ${ssAttrs(p, t, target.key)} title="${esc(headTip)}">${headIn}${term}</button>`
      : !SERVER && (t.session && t.session.id || noneYet) ? `<button type="button" class="${headCls}" data-act="open_session" data-project="${k}" data-id="${id}" title="${esc(headTip)}">${headIn}${term}</button>`
      : `<span class="thead" title="${esc(t.title)}">${headIn}</span>`;
    const sw = stepsWin(p, t, st, opened);
    // слово состояния — простое и одного цвета с бруском; подробная метка стадии — в подсказке
    const sc = stepCount(t);
    const word = `<span class="tword ${st.wcls}" data-tip="${esc(t.label)}">${esc(st.word)}</span>`
      + (sc ? `<span class="tstep" data-tip="${esc(T(`Шаг ${sc.n} из ${sc.total}: `, `Step ${sc.n} of ${sc.total}: `) + S.STATIONS[t.stage])}">${sc.n}/${sc.total}</span>` : "");
    const dates = datesOf(t);
    const srv = (t.serve || []).filter(s => s.alive).map(serveChip).join("");
    const use = t.tokens ? `<span class="tuse num"${cyclesTotal(t) ? ` data-tip="${T("Всего циклов", "Total cycles")}: ${num(cyclesTotal(t))}. ${esc(cyclesTitle(t))}"` : ""}>${tokens(t.tokens)}${T(" токенов", " tokens")}${t.cost ? " · " + rowMoney(t.cost) : ""}</span>` : "";
    const pr = t.pr ? (t.pr_url ? prButton(t) : `<span class="chip pr pr-draft">PR #${esc(t.pr)}</span>`) : "";
    // метка CI — в бруске шага «Ждёт ревью» и «Ревью»; окно проверок открывается по ней
    const ci = (!isEnded(t) && [4, 5].includes(t.stage ?? 0) ? ciChip(me, t) : "")
      + (amHook(t) ? amChip(me, t) : "");  // после мержа: на шаге «Мерж», пока скрипты идут, и на «Готово», чтобы вывод остался доступен
    const menu = menuOf(t);
    const cls = rel ? (me === S.hl ? " focus" : rel.has(me) ? "" : " dim") : "";
    const answer = t.answer ? `<div class="tnote" title="${esc(t.answer)}">${esc(t.answer)}</div>` : "";
    // кнопки в бруске — те же, что у задачи в «Ждут вас» (без «Снять»: оно в меню «⋯»), и «Продолжить» у задачи на паузе
    const wa = t.needs ? waitActs(p, t) : null;
    const acts = (wa ? wa.main.join("") + wa.open : "")
      + (t.hold && !isClosed(t) ? `<button type="button" class="s primary" data-act="unhold" data-project="${k}" data-id="${id}"${dis(p.key, t.id)}>${T("Продолжить", "Resume")}</button>` : "");
    return `<div class="trow${cls}" data-row="${esc(me)}">
      <div class="tl1">${dot}${head}${kid ? `<span class="chip pill goal">${esc(kid)}</span>` : goalTag(t)}${holdsChip(p, t)}${word}${dates}
        <div class="tright">${srv}${use}${pr}${menu}</div></div>
      <div class="bwrap"><div class="bricks">${bricks(p, t, st, { ci, acts }, opened, pv)}${sw.btn}</div>${sw.pop}</div>${answer}</div>`;
  };
  // Группа цели (макет GoalRow): строка цели, брусок её сессии и «Журнал кругов»; под ними прошлые круги строкой
  // и задачи текущего круга обычными строками. Достигнутая и снятая цель свёрнута
  const goalGroup = (t) => {
    const g = t.goal_info, id = esc(t.id), me = refOf(p.key, t.id), n = goalRound(t), cur = goalCur(p, t, n);
    const opened = openedKey(p, t), target = SERVER ? null : headItem(t);
    const headTip = T("Открыть сессию цели в консоли", "Open the goal session in the console");
    const headIn = `<span class="tid">${id}</span><span class="ttitle">${esc(t.title)}</span>`;
    const term = `<span class="tterm" aria-hidden="true">${SS_ICON}</span>`;
    const head = target ? `<button type="button" class="thead${opened ? " con" : ""}" ${ssAttrs(p, t, target.key)} title="${esc(headTip)}">${headIn}${term}</button>`
      : !SERVER && t.session && t.session.id ? `<button type="button" class="thead" data-act="open_session" data-project="${k}" data-id="${id}" title="${esc(headTip)}">${headIn}${term}</button>`
      : `<span class="thead" title="${esc(t.title)}">${headIn}</span>`;
    const [w, wcls] = GOAL_WORD[g.state] || GOAL_WORD.deciding;
    const word = `<span class="tword ${wcls}" title="${esc(T("Сессия цели: ", "The goal session: ") + T(...w))}">${esc(T(...w))}</span>`;
    const open = goalOpen.has(me) ? goalOpen.get(me) : !(g.state === "reached" || g.state === "stopped");
    const toggle = `<button type="button" class="gtoggle" data-gtoggle="${esc(me)}" aria-expanded="${open}" aria-label="${open ? T("Свернуть задачи цели", "Collapse the goal's tasks") : T("Показать задачи цели", "Show the goal's tasks")}">${CHEV}</button>`;
    const lg = goalLog(p, t, n);
    let kids = "";
    if (open) {
      const past = goalRounds(p, t, n).filter(e => e.round < n).map(e => `<div class="gpast"><span class="gok" aria-hidden="true">✓</span><span>${esc(T(`Круг ${e.round}: `, `Round ${e.round}: `)
        + (e.total ? tasksWord(e.total) + ", " + roundResult(e) : T("задач не было", "no tasks")))}</span></div>`).join("");
      // задачи текущего круга и незакрытые задачи прошлых кругов — обычные строки; isKid: незакрытая задача
      // достигнутой или снятой цели — обычная активная строка доски, здесь её нет, чтобы не показать дважды
      const mine = p.tasks.filter(c => isKid(c) && c.goal === t.id && ((c.goal_round || 1) === n || !isEnded(c))).sort(newestCreatedFirst);
      const none = g.state === "reached" ? T("Все круги закрыты.", "All rounds are closed.")
        : g.state === "human" ? T(`Круг ${n} начнётся после вашего ответа.`, `Round ${n} starts after your answer.`)
        : g.state === "deciding" ? T(`Задачи круга ${n} появятся, когда сессия цели их поставит.`, `The tasks of round ${n} appear when the goal session queues them.`)
        : g.state === "waiting" ? T(`Задачи круга ${n} идут: ${cur.running}.`, `The tasks of round ${n} are running: ${cur.running}.`)
        : T("Задач в этом круге нет.", "No tasks in this round.");
      kids = `<div class="gkids">${past}` + (mine.length
        ? `<div class="gcur">${T(`Круг ${n} · задачи`, `Round ${n} · tasks`)}</div><div class="gcard">${mine.map(c => row(c, T(`круг ${c.goal_round || n} · одобряет очередь`, `round ${c.goal_round || n} · the queue approves`))).join("")}</div>`
        : `<div class="gnone">${esc(none)}</div>`) + `</div>`;
    }
    const cls = rel ? (me === S.hl ? " focus" : rel.has(me) ? "" : " dim") : "";
    return `<div class="goal-group${cls}" data-row="${esc(me)}">
      <div class="tl1"><span class="glead">${toggle}${head}<span class="chip pill goal">${esc(goalChip(t, n))}</span>${word}</span>${datesOf(t)}<div class="tright">${menuOf(t)}</div></div>
      <div class="gbwrap"><div class="bricks">${goalBrick(p, t, n, cur)}${lg.btn}</div>${lg.pop}</div>${kids}</div>`;
  };
  const any = (t) => t.goal_info ? goalGroup(t) : row(t);
  html = `<div class="rows">${html}${active.map(any).join("")}</div>`;
  let tail = "";
  if (ended.length) {
    const open = showEnded.has(p.key);
    const count = (state) => ended.filter(t => t.state === state).length;
    const parts = [["merged", T("смержено", "merged")], ["done", T("выполнено", "done")], ["answered", T("ответ дан", "answered")], ["cancelled", T("снято", "cancelled")]]
      .filter(([st]) => count(st)).map(([st, name]) => `${name} ${count(st)}`).join(", ");
    tail = `<button type="button" class="ended-toggle" data-toggle-ended="${k}" aria-expanded="${open}">${CHEV} ${T("Завершённые задачи", "Finished tasks")}: ${ended.length} (${parts})</button>`
      + (open ? `<div class="rows ended">${ended.map(any).join("")}</div>` : "");
  }
  return html + tail;
}
