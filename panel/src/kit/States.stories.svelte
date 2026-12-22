<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../lib/lang.svelte.ts";
  import EmptyCard from "./EmptyCard.svelte";
  import Icon, { type IconName } from "./Icon.svelte";
  import Skeleton from "./Skeleton.svelte";
  import Spinner from "./Spinner.svelte";
  import Waiting from "./Waiting.svelte";

  const { Story } = defineMeta({ title: "Kit/States" });
  const ICONS: IconName[] = ["chat", "plus", "warn", "close", "chevron", "folder", "gear", "to-rail", "from-rail", "list", "check"];
</script>

<Story name="Waiting" asChild>
  <Waiting title={T("Загружаем проекты…", "Loading projects…")} text={T("Доска появится, как только служба aiflow ответит.", "The panel shows the board as soon as the aiflow service answers.")} />
  <Waiting small title={T("Загружаем проекты…", "Loading projects…")} />
</Story>

<Story name="No connection" asChild>
  <Waiting failed title={T("Служба aiflow не отвечает", "The aiflow service does not answer")} text={T("Повторяем попытку каждые несколько секунд.", "Trying again every few seconds.")} />
  <Waiting failed small title={T("Служба aiflow не отвечает", "The aiflow service does not answer")} />
</Story>

<Story name="Skeletons" asChild>
  <Skeleton kind="board" rows={2} />
  <div class="narrow"><Skeleton kind="cards" rows={3} /><Skeleton kind="line" rows={3} /></div>
</Story>

<Story name="Work goes on" asChild>
  <p class="icons"><Spinner /> {T("Проверяем…", "Checking…")}</p>
</Story>

<Story name="Empty card" asChild>
  <EmptyCard icon="folder" title={T("Проектов пока нет", "No projects yet")}><p>{T("Добавьте папку с репозиторием.", "Add the folder of a repository.")}</p></EmptyCard>
</Story>

<Story name="Icons" asChild>
  <p class="icons">{#each ICONS as name (name)}<span title={name}><Icon {name} size={20} /></span>{/each}</p>
</Story>

<style>
  .narrow { width: 300px; display: flex; flex-direction: column; gap: 16px; margin-top: 20px; }
  .icons { display: flex; gap: 16px; }
</style>
