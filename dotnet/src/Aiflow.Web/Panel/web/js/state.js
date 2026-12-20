// The state shared by several modules: variables that more than one module reads and some module reassigns.
// Imported bindings are read-only, so these live here as fields; each keeps the initial value it had in ui.html.

export const S = {
  // core.js
  LANG: undefined,
  STATIONS: undefined,
  last: null,
  // dialogs.js
  // Пункт меню исчезает вместе с меню: тогда фокус вернётся на кнопку «⋯» той задачи (её селектор)
  focusBack: null,
  // actions.js
  projSort: "name",
  // columns.js
  // Выбранный проект ("" — все): на доске остаётся только он. Помним между открытиями панели.
  selProj: "",
  // Выбранная группа проектов (её id, "" — нет): на доске — её проекты. С selProj не совмещается.
  selGroup: "",
  // "all" | "one" | "group"
  stepScope: undefined,
  // Выезжающая панель «Текущие шаги» (уже 1440px) открыта: в памяти страницы, фоновые перерисовки её не трогают
  stepsOpen: false,
  // goals.js
  // Открытый «Журнал кругов» ("проект|id") — одно окно на доску, как «Все шаги»; свёрнутые и раскрытые группы целей
  openGoalLog: null,
  // deps.js
  // подсветка: выбранная задача и всё, что с ней связано зависимостями в обе стороны
  hl: null,
  gotoHlTimer: 0,
  // ci.js
  ciRef: null,
  ciPinned: false,
  // bricks.js
  // Открытое окно «Все шаги» ("проект|id"): одно на доску, переживает фоновые перерисовки, как меню «⋯»
  openSteps: null,
  // render.js
  pendingState: null,
  // Открытое меню «⋯» задачи ("проект|id"): переживает фоновые перерисовки панели
  openMenu: null,
  // version.js
  verOk: false,
  verNoProj: false,
  // psettings.js
  psKey: null,
  // tabs.js
  tab: undefined,
  // console.js
  conDocking: null,
  // console-panel.js
  conPickOpen: undefined,
  // boot.js
  // Обновляемся и в фоне, только реже. Так было: в фоне панель не обновлялась совсем, а браузер в Windows считает
  // скрытым и окно, которое просто перекрыто другим, — панель за окном терминала стояла, пока на неё не переключишься.
  lastLoad: 0,
};
