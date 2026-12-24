<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../lib/lang.svelte.ts";
  import Checkbox from "./Checkbox.svelte";
  import Choices from "./Choices.svelte";
  import Field from "./Field.svelte";
  import ListBox from "./ListBox.svelte";
  import OptionCards from "./OptionCards.svelte";
  import Segments from "./Segments.svelte";
  import Switch from "./Switch.svelte";

  const { Story } = defineMeta({ title: "Kit/Fields" });
  const MODELS = [
    { value: "", label: "default" },
    { value: "large-4", label: "large-4", group: "Large" },
    { value: "large-3", label: "large-3", group: "Large" },
    { value: "small-4", label: "small-4", group: "Small" },
  ];
</script>

<script lang="ts">
  let on = $state(true);
  let level = $state<"low" | "medium" | "high">("medium");
  let merge = $state<"auto" | "manual">("auto");
  let model = $state("large-4");
  let period = $state<"7" | "30" | "90">("7");
  let text = $state("feature/search");
  let checked = $state(true);
</script>

<Story name="Text" asChild>
  <div class="stack">
    <Field bind:value={text} aria-label={T("Ветка", "Branch")} />
    <Field mono value="src/App" aria-label={T("Папка", "Folder")} />
    <Field type="number" width="84px" value={30} hint={T("мин", "min")} aria-label={T("Время", "Time")} />
    <Field placeholder={T("Не задано", "Not set")} aria-label={T("Имя", "Name")} />
    <Field readonly value="webshop" aria-label={T("Имя", "Name")} />
  </div>
</Story>

<Story name="Switch" asChild>
  <div class="row">
    <Switch checked={on} label={T("Уведомления", "Notifications")} onchange={(value) => (on = value)} />
    <Switch checked={false} disabled label={T("Недоступно", "Not available")} onchange={() => undefined} />
    <Checkbox bind:checked>{T("Показывать всегда", "Always show")}</Checkbox>
  </div>
</Story>

<Story name="Choices" asChild>
  <Choices label="Effort" value={level} onchange={(value) => (level = value)}
    options={[{ value: "low", label: "low" }, { value: "medium", label: "medium" }, { value: "high", label: "high", off: true, title: T("Модель не умеет", "The model has no such level") }]} />
</Story>

<Story name="Segments" asChild>
  <Segments label={T("Период", "Period")} value={period} onchange={(value) => (period = value)}
    options={[{ value: "7", label: T("Неделя", "Week") }, { value: "30", label: T("30 дней", "30 days") }, { value: "90", label: T("90 дней", "90 days") }]} />
</Story>

<Story name="Option cards" asChild>
  <OptionCards label={T("Мерж", "Merge")} value={merge} onchange={(value) => (merge = value)} options={[
    { value: "auto", label: T("Сразу", "At once"), text: T("PR мержится, когда ревью его одобрило", "The PR merges when the review approves it") },
    { value: "manual", label: T("Вручную", "By hand") },
  ]} />
</Story>

{#snippet cards(disabled: boolean)}
  <OptionCards row {disabled} label={T("Мерж", "Merge")} value={merge} onchange={(value) => (merge = value)}
    options={[{ value: "auto", label: T("Сразу", "At once") }, { value: "manual", label: T("Вручную", "By hand") }]} />
{/snippet}
<Story name="Option cards in a row" asChild>{@render cards(false)}</Story>
<Story name="Option cards, disabled" asChild>{@render cards(true)}</Story>

<Story name="List" asChild>
  <div class="row tall">
    <ListBox label={T("Модель", "Model")} value={model} options={MODELS} onchange={(value) => (model = value)} />
    <ListBox label={T("Модель", "Model")} value={model} options={MODELS} onchange={(value) => (model = value)} mono free={(query) => query.includes("-")}
      note={T("Свою модель можно вписать", "You can enter a model of your own")}
      search={T("Найти или вписать модель", "Find or enter a model")} empty={T("Ничего не найдено", "Nothing found")} />
    <ListBox label={T("Модель", "Model")} value="retired-1" options={MODELS} onchange={(value) => (model = value)} warn />
    <div class="low"><ListBox up label={T("Модель", "Model")} value={model} options={MODELS} onchange={(value) => (model = value)} /></div>
  </div>
</Story>

<Story name="List as wide as its row" asChild>
  <div class="wide tall"><ListBox fill label={T("Модель", "Model")} value={model} options={MODELS} onchange={(value) => (model = value)} /></div>
</Story>

<style>
  .stack { display: flex; flex-direction: column; gap: 10px; max-width: 320px; }
  .row { display: flex; flex-wrap: wrap; align-items: center; gap: 16px; }
  .tall { align-items: flex-start; min-height: 340px; }
  .low { align-self: flex-end; }
  .wide { display: flex; max-width: 520px; }
</style>
