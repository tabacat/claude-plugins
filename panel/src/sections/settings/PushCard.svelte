<script lang="ts">
  import { untrack } from "svelte";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { push } from "./push.svelte.ts";
  import PushSettings from "./PushSettings.svelte";

  const panel = getPanel();
  const { store, ui } = panel;
  const own = push(panel);
  const projects = $derived((store.state?.projects ?? []).map(({ key, name, node }) => ({ key, name, computer: node?.name || node?.id || "" })));

  // Each time the page shows: the last try can have failed.
  $effect(() => {
    if (ui.isTabVisible("settings")) void untrack(own.start);
  });
  $effect(() => (ui.isTabVisible("settings") && own.state === "on" ? untrack(own.watch) : undefined));
</script>

<PushSettings state={own.state} choice={own.choice} {projects} busy={own.busy} error={own.error} note={own.note}
  onenable={own.enable} ondisable={own.disable} ontest={own.test} onchoose={own.choose} />
