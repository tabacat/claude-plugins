<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../../lib/lang.svelte.ts";
  import ConfigGroup from "./ConfigGroup.svelte";
  import ConfigMenu, { type MenuItem } from "./ConfigMenu.svelte";

  const { Story } = defineMeta({ title: "Sections/Project settings/Groups", parameters: { layout: "fullscreen" } });

  const ROLES: [id: string, ru: string, en: string, rows: [ru: string, en: string][]][] = [
    ["planner", "Планировщик", "Planner", [["Сложные задачи", "Complex tasks"], ["Простые задачи", "Simple tasks"], ["Окно контекста", "Context window"], ["Срок кэша", "Cache lifetime"]]],
    ["designer", "Дизайнер", "Designer", [["Модель", "Model"], ["Окно контекста", "Context window"]]],
    ["worker", "Исполнитель", "Worker", [["Лёгкие задачи", "Trivial tasks"], ["Обычные задачи", "Simple tasks"], ["Сложные задачи", "Complex tasks"], ["Effort на Opus", "Effort on Opus"], ["Окно контекста", "Context window"], ["Срок кэша", "Cache lifetime"]]],
    ["reviewer", "Ревьюер", "Reviewer", [["Модель", "Model"], ["Срок кэша", "Cache lifetime"]]],
    ["talk", "Обсуждение и вопросы", "Discussion and questions", [["Обсуждение идеи", "Idea discussion"], ["Вопрос о коде", "Question about the code"]]],
    ["coordinator", "Координатор", "Coordinator", [["Модель", "Model"]]],
    ["goal", "Цель", "Goal", [["Модель", "Model"]]],
  ];
  const REST: [ru: string, en: string, count: number][] = [["Цели", "Goals", 2], ["План и ревью", "Plan and review", 15], ["CI и мерж", "CI and merge", 14], ["Сессии задач", "Task sessions", 13],
    ["Защищённые пути", "Protected paths", 1], ["Уведомления", "Notifications", 2], ["Хранение", "Retention", 3]];
  const items = (dirty: number): MenuItem[] => [
    { id: "gen", title: T("Общее", "General"), count: 7, dirty: 0 },
    { id: "folders", title: T("Папки", "Folders"), count: 1, dirty: 0 },
    { id: "models", title: T("Модели", "Models"), count: 35, dirty, groups: ROLES.map(([id, ru, en, rows]) => ({ id, title: T(ru, en), count: rows.length, dirty: id === "worker" ? dirty : 0 })) },
    ...REST.map(([ru, en, count]) => ({ id: en, title: T(ru, en), count, dirty: 0 })),
  ];
</script>

<script lang="ts">
  const groups: Record<string, ConfigGroup> = $state({});
</script>

{#snippet view(dirty: number)}
  <div class="scrim">
    <div class="window">
      <header>{T("Настройки проекта — shop-api", "Project settings — shop-api")}</header>
      <div class="main">
        <ConfigMenu items={items(dirty)} current="models" onpick={(_, group) => group && groups[group]?.reveal()} />
        <div class="body">
          <h3>{T("Модели", "Models")}</h3>
          {#each ROLES as [id, ru, en, rows] (id)}
            <ConfigGroup title={T(ru, en)} bind:this={groups[id]}>
              {#each rows as [ruRow, enRow] (enRow)}<div class="row">{T(ruRow, enRow)}</div>{/each}
            </ConfigGroup>
          {/each}
        </div>
      </div>
      <footer></footer>
    </div>
  </div>
{/snippet}

<!-- A press on a role in the menu scrolls to its group and lights it up. The rows are placeholders. -->
<Story name="Window" asChild>{@render view(0)}</Story>
<Story name="Changed options" asChild>{@render view(2)}</Story>

<style>
  .scrim { position: fixed; inset: 0; background: var(--scrim); display: flex; justify-content: center; align-items: center; padding: 24px 20px; }
  .window { width: 1080px; max-width: 100%; height: 100%; max-height: 1200px; background: var(--surface); border-radius: 12px; box-shadow: var(--sh-dialog); display: flex; flex-direction: column; overflow: hidden; }
  header { flex: none; padding: 18px 24px 16px; font-size: 18px; font-weight: 700; border-bottom: 1px solid var(--step); }
  .main { flex: 1; min-height: 0; display: flex; }
  .body { flex: 1; min-width: 0; overflow-y: auto; background: var(--surface-2); padding: 20px 24px 28px; }
  h3 { margin: 0 0 12px; font-size: 16px; font-weight: 700; }
  .row { height: 92px; padding: 16px 0; font-size: 14px; font-weight: 600; }
  .row + .row { border-top: 1px solid var(--line); }
  footer { flex: none; height: 57px; border-top: 1px solid var(--step); }
</style>
