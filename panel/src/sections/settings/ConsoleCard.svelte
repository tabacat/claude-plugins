<script lang="ts">
  import Checkbox from "../../kit/Checkbox.svelte";
  import OptionCards from "../../kit/OptionCards.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { machine } from "./machine.svelte.ts";

  const settings = machine(getPanel());
  const { values } = $derived(settings);
</script>

<OptionCards label={T("Где открывать сессии", "Where sessions open")} value={values?.session_open ?? ""} disabled={!values}
  onchange={(value) => settings.save("session_open", value === "terminal" ? "terminal" : "panel")} options={[
    { value: "panel", label: T("В консоли панели", "In the panel console"), text: T("Щелчок по задаче открывает её сессию вкладкой в правой колонке. Внешний терминал — в меню «⋯» задачи.",
      "A click on a task opens its session as a tab in the right column. The external terminal is in the task's “⋯” menu.") },
    { value: "terminal", label: T("Во внешнем терминале", "In an external terminal"), text: T("Как раньше: вкладка Windows Terminal с чатом сессии. Консоль панели — только просмотр.",
      "As before: a Windows Terminal tab with the session chat. The panel console is view-only.") },
  ]} />
<Checkbox checked={values?.console_keep_tabs ?? false} disabled={!values} onchange={(event) => settings.save("console_keep_tabs", event.currentTarget.checked)}>
  {T("Помнить открытые вкладки консолей между запусками панели", "Remember open console tabs between panel launches")}
</Checkbox>
<Checkbox checked={values?.console_close_finished ?? false} disabled={!values} onchange={(event) => settings.save("console_close_finished", event.currentTarget.checked)}>
  {T("Закрывать вкладку задачи (чат или терминал), когда задача завершена; закреплённые остаются", "Close the tab of a task (chat or terminal) when the task is finished; pinned tabs stay")}
</Checkbox>
