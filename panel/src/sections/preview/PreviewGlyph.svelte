<script lang="ts" module>
  const GLYPHS = {
    reload: "M13 8a5 5 0 1 1-1.6-3.7M13 2.5v3h-3",
    external: "M9 2.5h4.5V7M13.5 2.5L7.5 8.5M12 9.5v3a1 1 0 0 1-1 1H3.5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1h3",
    detach: "M6 2.5h7.5V10M2.5 6h7.5v7.5H2.5z",
  } as const;
  export type PreviewGlyphName = keyof typeof GLYPHS;
</script>

<script lang="ts">
  /** The icons of the preview buttons. */
  let { name }: { name: PreviewGlyphName } = $props();
</script>

<svg viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
  <path d={GLYPHS[name]} />
</svg>

<style>
  svg { display: block; flex: none; }
</style>
