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
    { value: "panel", label: T("В консоли панели", "In the panel console"), text: T("Вкладка внутри панели", "Tab inside the panel") },
    { value: "terminal", label: T("Во внешнем терминале", "In an external terminal"), text: T("Отдельное окно; в панели — только просмотр", "External window; panel is view-only") },
  ]} />
<Checkbox checked={values?.console_keep_tabs ?? false} disabled={!values} onchange={(event) => settings.save("console_keep_tabs", event.currentTarget.checked)}>
  {T("Помнить открытые вкладки консолей", "Remember open console tabs")}
</Checkbox>
<Checkbox checked={values?.console_close_finished ?? false} disabled={!values} onchange={(event) => settings.save("console_close_finished", event.currentTarget.checked)}>
  {T("Закрывать вкладку завершённой задачи (кроме закреплённых)", "Close tab of a finished task (except pinned)")}
</Checkbox>
