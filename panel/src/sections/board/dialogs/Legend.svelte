<script lang="ts">
  import CiChip from "../../../kit/CiChip.svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";

  let { onclose }: { onclose: () => void } = $props();
  const rows = $derived([
    ["done", T("шаг пройден", "step passed")],
    ["done", T("сессия шага ждёт хода: ход закончен, она жива; щелчок открывает её в консоли", "a step session is idle: its turn is over, it lives on; a click opens it in the console")],
    ["run", T("идёт: сессия работает", "running: a session is working")],
    ["wait", T("ждёт вас: одобрить, ответить, разрешить", "waiting for you: approve, answer, allow")],
    ["fail", T("застряла: нужен человек, затем «Повторить»", "stuck: needs a human, then “Retry”")],
    ["hold", T("на паузе", "paused")],
    ["queue", T("в очереди: ждёт свободного места", "queued: waiting for a free slot")],
    ["blocked", T("ждёт другие задачи", "waiting for other tasks")],
    ["merged", T("смержена", "merged")],
    ["ok", T("выполнена или ответ дан, без PR", "done or answered without a PR")],
  ]);
</script>

<Dialog title={T("Что значат индикаторы", "What the indicators mean")} width={560} {onclose}>
  <ul>
    {#each rows as [kind, text], index (index)}<li><i class={kind}></i>{text}</li>{/each}
    <li class="ci">
      <CiChip state="ok" label="CI" counts={{ ok: 2, run: 1 }} />
      {T("CI/CD — метка у задачи и у основной ветки: круг показывает проверки по состояниям (зелёный — прошли, красный — упали, синий — идут), число — прошло из всех; наведение показывает проверки",
        "CI/CD — the chip of a task and of the main branch: the ring shows the checks by state (green — passed, red — failed, blue — running), the number — passed of all; hover shows the checks")}
    </li>
  </ul>
  <p class="note">{T("Метка «держит…» и зависимости в бруске подсвечивают связанные задачи.", "The “holds…” chip and the dependencies in a brick highlight the related tasks.")}</p>
  <p class="foot">
    {T("Пауза — у каждого проекта своя: работающие сессии доделают ход, новые не стартуют. Добавить проект —", "Pause is per project: running sessions finish their turn, new ones do not start. To add a project, run")}
    <code>aiflow up</code>{T(" в его каталоге; остановить службу и эту панель —", " in its folder; to stop the service and this panel,")}
    <code>aiflow down</code>{T("; работающие сессии и тогда доделают ход, остановить сессию — снять её задачу.", ". Running sessions finish their turn even then; to stop a session, cancel its task.")}
  </p>
</Dialog>

<style>
  ul { margin: 0; padding: 0; list-style: none; display: flex; flex-direction: column; gap: 8px; font-size: 13.5px; color: var(--ink-2); }
  li { display: flex; align-items: center; gap: 6px; }
  .ci { align-items: flex-start; }
  i { width: 18px; height: 10px; border-radius: 3px; flex: none; }
  .done { background: var(--step); }
  .run { background: var(--run); }
  .wait { background: var(--wait-fill); box-shadow: inset 0 0 0 1.5px var(--wait-ring); }
  .fail { background: var(--fail-fill); box-shadow: inset 0 0 0 1.5px var(--fail-ring); }
  .hold { background: repeating-linear-gradient(135deg, var(--hold-a) 0 3px, var(--hold-b) 3px 6px); box-shadow: inset 0 0 0 1px var(--track); }
  .queue { background: var(--surface-2); box-shadow: inset 0 0 0 1px var(--track); }
  .blocked { background: var(--blocked-bg); border: 1.5px dashed var(--faint); box-sizing: border-box; }
  .merged { background: var(--merged-fill); }
  .ok { background: var(--ok-fill); box-shadow: inset 0 0 0 1px var(--w-done); }
  .note { color: var(--muted); font-size: 12.5px; }
  .foot code { font-size: 12.5px; }
</style>
