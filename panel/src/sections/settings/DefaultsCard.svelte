<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { openProjectSettings } from "../project-settings/index.ts";

  const panel = getPanel();
</script>

<div class="line">
  <span class="text">{T("Для новых проектов; настройки существующих не меняются.",
    "For new projects; existing projects keep their own values.")}</span>
  <Button variant="primary" onclick={() => openProjectSettings(panel, null)}>{T("Настройки по умолчанию", "Default settings")}</Button>
</div>

<style>
  .line { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
  .text { flex: 1 1 320px; font-size: 13px; color: var(--muted); }
</style>
