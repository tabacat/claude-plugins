<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import type { Project } from "../../lib/types.ts";
  import { hours, stageTimes, type StageId } from "./stats.ts";

  /** Where tasks spend their time: hours in each stage, for the last 30 days. */
  let { projects }: { projects: Project[] } = $props();

  const stages = $derived(stageTimes(projects));
  const longest = $derived(stages.reduce<{ id: StageId; hours: number } | null>((best, { id, hours }) => (hours !== null && hours > (best?.hours ?? -1) ? { id, hours } : best), null));
  const share = (value: number) => Math.round((value / Math.max(1e-9, longest?.hours ?? 0)) * 100);

  const TEXTS: Record<StageId, () => { name: string; about: string }> = {
    design: () => ({ name: T("Дизайн", "Design"), about: T("Дизайнер делает интерфейс; вы смотрите его в предпросмотре и принимаете", "The designer makes the interface; you look at it in the preview and accept it") }),
    plan: () => ({ name: T("План", "Plan"), about: T("Планировщик пишет план; очередь или вы его одобряете", "The planner writes the plan; the queue or you approve it") }),
    human: () => ({
      name: T("Ждёт вас", "Waits for you"),
      about: T("Вопрос планировщика, обсуждение плана, сбой, который решаете вы", "A planner question, a plan discussion, a failure that you resolve"),
    }),
    work: () => ({ name: T("Реализация", "Implementation"), about: T("Исполнитель пишет код и тесты", "The worker writes the code and the tests") }),
    ready: () => ({ name: T("Ждёт ревью", "Waits for review"), about: T("Нет свободного места или ждёт зелёной сборки", "No free slot, or waits for a green build") }),
    review: () => ({
      name: T("Ревью", "Review"), about: T("Раунды ревьюера opencode и правки исполнителя", "Rounds of the opencode reviewer and the worker's fixes"),
    }),
    merge: () => ({ name: T("Мерж", "Merge"), about: T("От одобрения ревью до мержа PR", "From the review approval to the PR merge") }),
  };

  const conclusion = $derived.by(() => {
    if (!longest) return "";
    const name = TEXTS[longest.id]().name.toLowerCase();
    const time = hours(longest.hours);
    return T(`Дольше всего — «${name}»: ${time} на задачу. `, `The longest is “${name}”: ${time} per task. `)
      + (longest.id === "human" ? T("Ответы на вопросы планировщика ускорят очередь сильнее всего.", "Answering the planner's questions speeds the queue up the most.")
        : longest.id === "design" ? T("В этом времени и работа дизайнера, и ожидание вашего ответа.", "It is both the designer's work and waiting for your answer.")
        : T("Это работа сессий, а не ожидание вас.", "This is the sessions' work, not waiting for you."));
  });
</script>

<section aria-labelledby="stages-title">
  <div class="head">
    <h2 id="stages-title">{T("Где задачи проводят время", "Where tasks spend their time")}</h2>
    <span>{T("медиана на задачу · за 30 дней", "median per task · last 30 days")}</span>
  </div>
  {#if longest}
    {#each stages as stage (stage.id)}
      {const text = $derived(TEXTS[stage.id]())}
      <div class="stage" title={text.about}>
        <span class="name">{text.name}</span>
        <span class="track">{#if stage.hours !== null}<i style:width="{share(stage.hours)}%" style:background="var(--stage-{stage.id})"></i>{/if}</span>
        <span class="time">{hours(stage.hours)}</span>
      </div>
    {/each}
    <p class="conclusion">{conclusion}</p>
  {:else}
    <p class="empty">{T("Нет данных за 30 дней", "No data for 30 days")}</p>
  {/if}
</section>

<style>
  section { background: var(--surface); border-radius: 12px; padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; min-width: 0; }
  .head { display: flex; align-items: baseline; gap: 10px 12px; flex-wrap: wrap; }
  h2 { margin: 0; font-size: 15px; font-weight: 650; }
  .head span { margin-left: auto; font-size: 12.5px; color: var(--muted); }
  .stage { display: grid; grid-template-columns: 110px minmax(0, 1fr) 64px; align-items: center; gap: 10px; font-size: 13px; }
  .name { color: var(--ink-2); }
  .track { height: 14px; border-radius: 4px; background: var(--surface-2); display: flex; }
  .track i { border-radius: 4px; }
  .time { font-weight: 600; text-align: right; font-variant-numeric: tabular-nums; }
  p { margin: 0; color: var(--muted); }
  .conclusion { margin-top: 2px; font-size: 12.5px; line-height: 1.45; }
  .empty { font-size: 13px; }
</style>
