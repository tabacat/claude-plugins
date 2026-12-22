<script lang="ts">
  import { untrack } from "svelte";
  import type { Attachment } from "svelte/attachments";
  import Button from "../../kit/Button.svelte";
  import DataTable from "../../kit/DataTable.svelte";
  import Dialog from "../../kit/Dialog.svelte";
  import { toast } from "../../kit/toast.svelte.ts";
  import { isSilent, toastFailure } from "../../lib/api.ts";
  import { fullTime } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import LoadFailed from "../LoadFailed.svelte";
  import type { NodesAnswer, ServerNode } from "./types.ts";

  const NAME_MAX = 64;
  const STATE_MS = 300;

  const { api, store, ui } = getPanel();
  let nodes = $state.raw<ServerNode[] | null>(null);
  let error = $state("");
  let asked = 0;
  let sending = false;
  /** The id of the node whose name is edited, and its new name. */
  let renaming = $state<string | null>(null);
  let name = $state("");
  let revoking = $state.raw<ServerNode | null>(null);

  $effect(() => {
    if (ui.tab === "nodes") untrack(load);
  });

  async function load(): Promise<void> {
    const request = ++asked;
    try {
      const answer = await api.get<NodesAnswer>("/api/nodes");
      if (request !== asked) return;
      nodes = answer.nodes ?? [];
      error = "";
    } catch (failure) {
      if (request === asked && !isSilent(failure)) error = (failure as Error).message;
    }
  }

  async function act(what: "approve" | "revoke" | "rename", id: string, body = {}): Promise<void> {
    if (sending) return;
    sending = true;
    try {
      await api.post(`/api/nodes/${encodeURIComponent(id)}/${what}`, body);
      if (what === "rename" && renaming === id) renaming = null;
      toast(what === "approve" ? T("Нода одобрена", "Node approved") : what === "revoke" ? T("Нода отозвана", "Node revoked") : T("Нода переименована", "Node renamed"));
      void load();
      setTimeout(store.load, STATE_MS);
    } catch (failure) {
      toastFailure(failure);
    } finally {
      sending = false;
    }
  }

  function rename(node: ServerNode): void {
    renaming = node.id;
    name = node.name ?? "";
  }

  function saveName(): void {
    const next = name.trim();
    if (!next || next.length > NAME_MAX) return toast(T("Имя ноды — от 1 до 64 символов", "A node name is 1 to 64 characters"));
    void act("rename", renaming!, { name: next });
  }

  function keydown(event: KeyboardEvent): void {
    if (event.key === "Enter") saveName();
    else if (event.key === "Escape") renaming = null;
    else return;
    event.preventDefault();
  }

  const select: Attachment<HTMLInputElement> = (input) => {
    input.focus();
    input.select();
  };

  function status({ status }: ServerNode): string {
    switch (status) {
      case "pending": return T("ждёт одобрения", "pending");
      case "approved": return T("одобрена", "approved");
      case "revoked": return T("отозвана", "revoked");
      default: return status;
    }
  }
  const seen = ({ online, last_seen }: ServerNode) => (online ? T("в сети", "online") : last_seen ? T("был в сети ", "last seen ") + fullTime(last_seen) : "—");
  const approved = ({ approved_at, approved_by }: ServerNode) =>
    approved_at ? T("одобрена ", "approved ") + fullTime(approved_at) + (approved_by ? T(", ", " by ") + approved_by : "") : "";

  const columns = $derived(
    [T("Имя", "Name"), T("Отпечаток ключа", "Key fingerprint"), T("Статус", "Status"), T("В сети", "Online"), T("Версия плагина", "Plugin version"), T("Создана, одобрена", "Created, approved"), ""]
      .map((label) => ({ label })),
  );
</script>

<section aria-labelledby="nodes-title">
  <h2 id="nodes-title">{T("Ноды", "Nodes")}</h2>
  {#if nodes?.length}
    <DataTable {columns} left="all">
      {#each nodes as node (node.id)}
        <tr>
          <td>
            {#if renaming === node.id}
              <span class="edit">
                <input maxlength={NAME_MAX} bind:value={name} aria-label={T("Имя ноды", "Node name")} onkeydown={keydown} {@attach select} />
                <Button variant="primary" onclick={saveName}>{T("Сохранить", "Save")}</Button>
                <Button onclick={() => (renaming = null)}>{T("Отмена", "Cancel")}</Button>
              </span>
            {:else}
              {node.name || node.id}
            {/if}
          </td>
          <td class="mono">{node.fingerprint}</td>
          <td>{status(node)}</td>
          <td><span class={["dot", node.online && "on"]}></span> {seen(node)}</td>
          <td>{node.plugin_version || "—"}</td>
          <td>{#if node.created_at}<div>{fullTime(node.created_at)}</div>{/if}{#if node.approved_at}<div>{approved(node)}</div>{/if}</td>
          <td class="actions">
            {#if node.status === "pending"}<Button variant="primary" onclick={() => act("approve", node.id)}>{T("Одобрить", "Approve")}</Button>{/if}
            {#if node.status === "approved"}<Button variant="danger" onclick={() => (revoking = node)}>{T("Отозвать", "Revoke")}</Button>{/if}
            {#if renaming !== node.id}<Button onclick={() => rename(node)}>{T("Переименовать", "Rename")}</Button>{/if}
          </td>
        </tr>
      {/each}
    </DataTable>
  {:else if nodes && !error}
    <p>{T("Нод пока нет", "No nodes yet")}</p>
  {:else if !error}
    <p role="status">{T("Загрузка…", "Loading…")}</p>
  {/if}
  {#if error}<LoadFailed message={error} onretry={load} />{/if}
</section>

{#if revoking}
  {const { id, name } = $derived(revoking)}
  <Dialog title={T(`Отозвать ноду ${name || id}?`, `Revoke node ${name || id}?`)} submit={T("Отозвать", "Revoke")} cancel={T("Не отзывать", "Keep it")} danger
    onclose={() => (revoking = null)} onsubmit={() => void act("revoke", id)}>
    <p>{T("Нода больше не сможет присылать состояние и получать действия.", "The node can no longer send its state or receive actions.")}</p>
  </Dialog>
{/if}

<style>
  h2 { font-size: 15px; font-weight: 650; margin: 0 0 10px; }
  section > p { color: var(--muted); }
  .edit { display: flex; align-items: center; gap: 6px; }
  input { font-size: 14px; border-color: var(--rule); border-radius: 6px; padding: 3px 8px; width: 14em; }
  .mono { font-family: var(--mono); font-size: 12.5px; overflow-wrap: anywhere; }
  .dot { display: inline-block; width: 10px; height: 10px; border-radius: 50%; background: var(--track); }
  .on { background: var(--done); }
  tr td.actions { white-space: nowrap; }
  .actions :global(button) { margin-right: 6px; }
</style>
