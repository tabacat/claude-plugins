<script lang="ts" module>
  const GLYPHS = {
    wide: [16, 1.4, "M9.5 2.5h4v4M6.5 13.5h-4v-4M13.5 2.5l-4 4M2.5 13.5l4-4"],
    narrow: [16, 1.4, "M6.5 2.5v4h-4M9.5 13.5v-4h4M2.5 2.5l4 4M13.5 13.5l-4-4"],
    "tear-off": [16, 1.4, "M6 2.5h7.5V10M2.5 6h7.5v7.5H2.5z"],
    external: [16, 1.4, "M9 2.5h4.5V7M13.5 2.5L7.5 8.5M12 9.5v3a1 1 0 0 1-1 1H3.5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1h3"],
    attach: [16, 1.5, "M13 7.5l-5.3 5.3a3.2 3.2 0 0 1-4.5-4.5L8.6 3a2.1 2.1 0 0 1 3 3L6.3 11.3a1 1 0 0 1-1.5-1.5L9.6 5"],
    send: [16, 1.5, "M8 13V3M3.5 7.5L8 3l4.5 4.5"],
    pin: [10, 1.5, "M3.5 1.5h3l-.5 3 1.5 1.5h-5L4 4.5zM5 6v2.5"],
    close: [10, 1.5, "M2 2l6 6M8 2l-6 6"],
    down: [10, 1.5, "M2 3.5l3 3 3-3"],
    right: [10, 1.4, "M3.5 2l3 3-3 3"],
    unfold: [12, 1.5, "M4 2.5l3.5 3.5L4 9.5"],
  } as const;
  export type GlyphName = keyof typeof GLYPHS;
</script>

<script lang="ts">
  /** The small icons of the consoles. */
  let { name }: { name: GlyphName } = $props();
  const [size, width, path] = $derived(GLYPHS[name]);
</script>

<svg viewBox="0 0 {size} {size}" width={size} height={size} fill="none" stroke="currentColor" stroke-width={width} stroke-linecap="round"
  stroke-linejoin="round" aria-hidden="true"><path d={path} /></svg>

<style>
  svg { display: block; flex: none; }
</style>
