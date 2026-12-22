<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { openProjectSettings } from "../project-settings/index.ts";

  const panel = getPanel();
</script>

<div class="line">
  <span class="text">{T("Те же настройки, что у проекта: модели, ревью, CI, сессии, хранение. Их получают новые проекты при подключении и новые опции при обновлении aiflow; свои значения проектов не меняются.",
    "The same settings as a project's: models, review, CI, sessions, storage. New projects get these values when they are connected, and new options get them when aiflow updates; the projects' own values do not change.")}</span>
  <Button variant="primary" onclick={() => openProjectSettings(panel, null)}>{T("Настройки по умолчанию", "Default settings")}</Button>
</div>
<span class="hint">{T("Хранятся в", "Stored in")} <code>~/.aiflow/config.json</code>{T("; свои значения проекта — в его", "; a project's own values are in its")} <code>.aiflow/config.json</code>.</span>

<style>
  .line { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
  .text { flex: 1 1 420px; font-size: 13px; color: var(--ink-2); }
  .hint { font-size: 12.5px; color: var(--muted); }
  code { font-family: var(--mono-text); color: var(--ink); }
</style>
