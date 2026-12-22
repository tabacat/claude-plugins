<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Icon from "../../kit/Icon.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import type { ProjectFolder } from "../../lib/types.ts";
  import { diskStatus, roleName } from "./folders.ts";
  import type { Folder } from "./types.ts";

  interface Props {
    folder: Folder;
    /** What the service found; absent until the path is saved. */
    disk: ProjectFolder | undefined;
    /** It was opened just now. */
    opened: boolean;
    onopen: () => void;
    onedit: () => void;
    ondetach: () => void;
  }
  let { folder, disk, opened, onopen, onedit, ondetach }: Props = $props();
  const { server } = getPanel();
  const { label, path, description, access, roles } = $derived(folder);
  const status = $derived(diskStatus(disk));
</script>

<div class={["card", status.kind]} role="group" aria-label={label}>
  <div class="head">
    <Icon name="folder" />
    <b>{label}</b>
    <span class={["access", access]}>{access === "write" ? T("чтение и запись", "read and write") : T("только чтение", "read-only")}</span>
    <span class="roles">{T("получают: ", "receive: ")}{roles.map(roleName).join(", ") || T("никто", "nobody")}</span>
    <span class="actions">
      {#if !server}
        <Button disabled={status.kind !== "found"} aria-label={T(`Открыть папку ${label} в проводнике`, `Open the folder ${label} in the file explorer`)} onclick={onopen}>{T("Открыть", "Open")}</Button>
      {/if}
      <Button aria-label={T(`Изменить папку ${label}`, `Edit the folder ${label}`)} onclick={onedit}>{T("Изменить", "Edit")}</Button>
      <Button variant="icon" class="detach" title={T("Отключить папку", "Detach the folder")} aria-label={T(`Отключить папку ${label}`, `Detach the folder ${label}`)} onclick={ondetach}><Icon name="close" size={12} /></Button>
    </span>
  </div>
  <code>{path}</code>
  {#if description}<div class="about">{description}</div>{/if}
  <div class="status">
    <i></i><span class="text">{status.text}</span>
    {#if status.kind === "missing"}<Button variant="link" class="path" onclick={onedit}>{T("Указать другой путь", "Set another path")}</Button>{/if}
    <span class="opened" role="status">{opened ? T("· открыта в проводнике", "· opened in the file explorer") : ""}</span>
  </div>
</div>

<style>
  .card { border-radius: 10px; padding: 12px 14px; background: var(--row-soft); --mark: var(--st-ok); }
  .missing { background: var(--fail-soft); --mark: var(--fail-ring); }
  .unknown { --mark: var(--st-off); }
  .head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  .head > :global(svg) { color: var(--muted); }
  .missing .head > :global(svg) { color: var(--fail-ring); }
  b { font-size: 14px; font-weight: 600; }
  .access { font-size: 11.5px; font-weight: 500; padding: 2px 8px; border-radius: 10px; background: var(--step); color: var(--ink-2); }
  .access.write { background: var(--wait-fill); color: var(--wait-text); }
  .roles { font-size: 12.5px; color: var(--muted); }
  .actions { margin-left: auto; display: flex; align-items: center; gap: 4px; }
  .actions :global(.detach) { width: 30px; height: 30px; min-height: 0; padding: 0; }
  .actions :global(.detach:hover) { background: var(--fail-soft); color: var(--fail); }
  code { display: block; margin-top: 6px; font-size: 12.5px; overflow-wrap: anywhere; }
  .about { margin-top: 4px; font-size: 13px; line-height: 1.45; color: var(--ink-2); }
  .status { margin-top: 7px; display: flex; align-items: center; gap: 8px; flex-wrap: wrap; font-size: 12.5px; }
  i { width: 7px; height: 7px; border-radius: 50%; background: var(--mark); }
  .text { color: var(--ink-2); }
  .missing .text { color: var(--fail-text); font-weight: 500; }
  .status :global(.path) { min-height: 24px; padding: 0 6px; border-radius: 8px; color: var(--link); }
  .status :global(.path:hover) { background: var(--menu-focus); }
  .opened { color: var(--muted); }
</style>
