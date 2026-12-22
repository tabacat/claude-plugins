<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { keysOf, type Config } from "./config.svelte.ts";
  import ControlField from "./ControlField.svelte";
  import FoldersField from "./FoldersField.svelte";
  import ListField from "./ListField.svelte";
  import RoleField from "./RoleField.svelte";
  import type { ConfigField } from "./types.ts";

  /** One option, or a few that belong together: the name, the default, the controls, the hint and the refusals. */
  let { config, field, forAll }: { config: Config; field: ConfigField; forAll: boolean } = $props();
  const keys = $derived(keysOf(field));
  const changed = $derived(field.kind !== "folders" && !keys.every(config.isDefault));
</script>

<div class="field" role="group" aria-label={field.label}>
  <div class="head">
    <span class="label">{field.label}</span>
    {#if changed}
      <span class="changed"><i></i>{forAll ? T("не как в aiflow", "not as in aiflow") : T("не по умолчанию", "not default")}</span>
      <Button variant="link" class="reset" onclick={() => config.reset(field)}
        aria-label={T(`Сбросить «${field.label}» к значению по умолчанию`, `Reset “${field.label}” to the default`)}>{T("Сбросить", "Reset")}</Button>
      <span class="default">{T("по умолчанию: ", "default: ")}{config.defaultText(field)}</span>
    {/if}
    <code>{keys.join(" · ")}</code>
  </div>
  {#if field.kind === "role"}
    <RoleField {config} {field} />
  {:else if field.kind === "list"}
    <ListField {config} {field} />
  {:else if field.kind === "folders"}
    <FoldersField {config} />
  {:else}
    <div class="controls">{#each field.controls as control (control.key)}<ControlField {config} {control} label={field.label} />{/each}</div>
  {/if}
  {#if field.hint}<p class="hint">{field.hint}</p>{/if}
  {#each keys.filter((key) => config.refusals[key]) as key (key)}
    <p class="refusal" role="alert">{keys.length > 1 ? `${key}: ` : ""}{config.refusals[key]}</p>
  {/each}
</div>

<style>
  .field { padding: 16px 0; }
  .field + :global(.field) { border-top: 1px solid var(--line); }
  .head { display: flex; align-items: baseline; gap: 8px; flex-wrap: wrap; line-height: 1.35; }
  .label { font-size: 14px; font-weight: 600; }
  .changed { display: inline-flex; align-items: center; gap: 5px; font-size: 12px; color: var(--run); font-weight: 500; }
  i { width: 6px; height: 6px; border-radius: 50%; background: var(--run); }
  .head :global(.reset) { min-height: 0; padding: 0 4px; font-size: 12px; color: var(--link); border-radius: 6px; }
  .head :global(.reset:hover) { background: var(--menu-focus); }
  .default { font-size: 12px; color: var(--faint); }
  code { margin-left: auto; font-size: 11.5px; color: var(--faint); overflow-wrap: anywhere; }
  .controls { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 20px; margin-top: 8px; }
  p { margin: 8px 0 0; }
  .hint { font-size: 13px; line-height: 1.5; color: var(--muted); max-width: 760px; }
  .refusal { font-size: 12.5px; color: var(--fail); }
</style>
