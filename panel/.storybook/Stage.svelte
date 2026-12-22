<script lang="ts">
  import type { Snippet } from "svelte";
  import { setLang, type Lang } from "../src/lib/lang.svelte.ts";
  import Toast from "../src/kit/Toast.svelte";
  import { stage, type Mode } from "./stage.svelte.ts";

  /** Around every story: the toolbar's theme, language and mode. */
  let { theme, lang, mode, children }: { theme: string; lang: Lang; mode: Mode; children: Snippet } = $props();

  $effect.pre(() => {
    document.documentElement.dataset.theme = theme;
  });
  $effect.pre(() => setLang(lang));
  $effect.pre(() => {
    stage.mode = mode;
  });
</script>

{@render children()}
<Toast />
