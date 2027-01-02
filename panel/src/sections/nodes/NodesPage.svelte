<script lang="ts">
  import { onDestroy, untrack } from "svelte";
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
  import NodeCard from "./NodeCard.svelte";
  import PairDialog from "./PairDialog.svelte";
  import { Pairing } from "./pairing.svelte.ts";
  import { approvedText, seenText, statusText } from "./texts.ts";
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
  /** The open window with a one-time code. */
  let pairing = $state.raw<Pairing | null>(null);
  onDestroy(() => pairing?.stop());

  $effect(() => {
    if (ui.isTabVisible("nodes")) untrack(load);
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

  async function act(what: "revoke" | "rename", id: string, body = {}): Promise<void> {
    if (sending) return;
    sending = true;
    try {
      await api.post(`/api/nodes/${encodeURIComponent(id)}/${what}`, body);
      if (what === "rename" && renaming === id) renaming = null;
      toast(what === "revoke" ? T("Нода отозвана", "Node revoked") : T("Нода переименована", "Node renamed"));
      void load();
      setTimeout(store.load, STATE_MS);
    } catch (failure) {
      toastFailure(failure);
    } finally {
      sending = false;
    }
  }

  function connect(): void {
    pairing = new Pairing(api, (node) => {
      pairing = null;
      const name = node?.name || node?.id || "";
      toast(T(`Компьютер ${name} подключён`, `Computer ${name} is connected`));
      void load();
      setTimeout(store.load, STATE_MS);
    });
  }

  function closePairing(): void {
    pairing?.stop();
    pairing = null;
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

  const columns = $derived(
    [T("Имя", "Name"), T("Отпечаток ключа", "Key fingerprint"), T("Статус", "Status"), T("В сети", "Online"), T("Версия клиента", "Client version"), T("Создана, подключена", "Created, connected"), ""]
      .map((label) => ({ label })),
  );
</script>

<section aria-labelledby="nodes-title">
  <div class="head">
    <h2 id="nodes-title">{T("Ноды", "Nodes")}</h2>
    <Button variant="primary" onclick={connect}>{T("Подключить компьютер", "Connect a computer")}</Button>
  </div>
  {#if nodes?.length && ui.phone}
    <div class="cards">
      {#each nodes as node (node.id)}
        <NodeCard {node} bind:name={() => (renaming === node.id ? name : null), (value) => (name = value ?? "")}
          onrename={() => rename(node)} onrevoke={() => (revoking = node)} onsave={saveName} oncancel={() => (renaming = null)} />
      {/each}
    </div>
  {:else if nodes?.length}
    <DataTable {columns} left="all">
      {#each nodes as node (node.id)}
        <tr>
          <td>
            {#if renaming === node.id}
              <div class="edit">
                <input maxlength={NAME_MAX} bind:value={name} aria-label={T("Имя ноды", "Node name")} onkeydown={keydown} {@attach select} />
                <Button variant="primary" onclick={saveName}>{T("Сохранить", "Save")}</Button>
                <Button onclick={() => (renaming = null)}>{T("Отмена", "Cancel")}</Button>
              </div>
            {:else}
              {node.name || node.id}
            {/if}
          </td>
          <td class="mono">{node.fingerprint}</td>
          <td>{statusText(node)}</td>
          <td><span class={["dot", node.online && "on"]}></span> {seenText(node)}</td>
          <td>{node.plugin_version || "—"}</td>
          <td>{#if node.created_at}<div>{fullTime(node.created_at)}</div>{/if}{#if node.approved_at}<div>{approvedText(node)}</div>{/if}</td>
          <td><div class="actions">
            <Button variant="danger" onclick={() => (revoking = node)}>{T("Отозвать", "Revoke")}</Button>
            {#if renaming !== node.id}<Button onclick={() => rename(node)}>{T("Переименовать", "Rename")}</Button>{/if}
          </div></td>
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

{#if pairing}
  <PairDialog status={pairing.status} origin={pairing.made?.origin} code={pairing.made?.code} left={pairing.left} error={pairing.error}
    onnew={pairing.create} onclose={closePairing} />
{/if}

{#if revoking}
  {const { id, name } = $derived(revoking)}
  <Dialog title={T(`Отозвать ноду ${name || id}?`, `Revoke node ${name || id}?`)} submit={T("Отозвать", "Revoke")} cancel={T("Не отзывать", "Keep it")} danger
    onclose={() => (revoking = null)} onsubmit={() => void act("revoke", id)}>
    <p>{T("Нода исчезнет из списка и больше не сможет присылать состояние и получать действия. Чтобы вернуть компьютер, подключите его заново с новым кодом.",
      "The node leaves the list and can no longer send its state or receive actions. To bring the computer back, connect it again with a new code.")}</p>
  </Dialog>
{/if}

<style>
  .head { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; margin-bottom: 10px; }
  h2 { font-size: 15px; font-weight: 650; margin: 0; }
  section > p { color: var(--muted); }
  .edit { display: flex; align-items: center; gap: 10px; }
  input { font-size: 14px; border-color: var(--rule); border-radius: 6px; padding: 3px 8px; width: 14em; min-height: 34px; flex: none; }
  .mono { font-family: var(--mono); font-size: 12.5px; overflow-wrap: anywhere; }
  .dot { display: inline-block; width: 10px; height: 10px; border-radius: 50%; background: var(--track); }
  .on { background: var(--done); }
  .cards { display: flex; flex-direction: column; gap: 10px; }
  /* The header of the phone has the title. */
  :global([data-phone]) h2 { display: none; }
  :global([data-phone]) .head :global(.btn) { flex: 1; min-height: 44px !important; }
  .actions { display: flex; }
  .actions :global(button) { margin-right: 6px; }
</style>
