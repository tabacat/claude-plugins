<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Dialog from "../../kit/Dialog.svelte";
  import { toast } from "../../kit/toast.svelte.ts";
  import { toastFailure } from "../../lib/api.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";

  /** The connection of this computer to an aiflow server. */
  const { api, store } = getPanel();
  const node = $derived(store.state?.node?.origin ? store.state.node : null);
  const revoked = $derived(node?.status === "revoked");
  const failed = $derived(revoked || !!node?.error);

  let address = $state("");
  let joining = $state(false);
  let leaving = $state(false);

  async function join(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const value = address.trim();
    if (!value || joining) return;
    joining = true;
    try {
      const { status } = await api.action<{ status?: string }>({ action: "node_join", value });
      address = "";
      toast(status === "approved" ? T("Подключено к серверу", "Connected to the server") : T("Заявка отправлена: ждёт одобрения на сервере", "Request sent: waits for approval on the server"));
      void store.load();
    } catch (error) {
      toastFailure(error);
    } finally {
      joining = false;
    }
  }

  async function leave(): Promise<void> {
    try {
      await api.action({ action: "node_leave" });
      toast(T("Отключено от сервера", "Disconnected from the server"));
      void store.load();
    } catch (error) {
      toastFailure(error);
    }
  }
</script>

{#if !node || revoked || node.status === "not_joined"}
  <form autocomplete="off" onsubmit={join}>
    <input type="url" placeholder="https://aiflow.example.com" spellcheck="false" aria-label={T("Адрес сервера", "Server address")} bind:value={address} />
    <Button type="submit" variant="primary" disabled={joining}>{T("Подключить", "Connect")}</Button>
  </form>
  <span class="hint">{T("Подключает этот компьютер к серверу aiflow как ноду. Владелец сервера одобряет её у себя; перед одобрением сверьте отпечаток.",
    "Connects this computer to an aiflow server as a node. The server's owner approves it there; compare the fingerprint before approving.")}</span>
{/if}
{#if node}
  <div class={["node", failed && "failed"]}>
    <span class="dot"></span>
    <span class="text"><b>{node.origin}</b>{#if node.state}<span class="state"> · {node.state}</span>{/if}</span>
    <Button variant="danger" class="leave" onclick={() => (leaving = true)}>{T("Отключить", "Disconnect")}</Button>
  </div>
  {#if node.fingerprint}<span class="hint mono">{T("отпечаток ноды: ", "node fingerprint: ")}{node.fingerprint}</span>{/if}
{/if}

{#if leaving}
  <Dialog title={T("Отключиться от сервера?", "Disconnect from the server?")} submit={T("Отключить", "Disconnect")} danger onclose={() => (leaving = false)} onsubmit={() => void leave()}>
    <p>{T("Ключ ноды будет удалён. Чтобы подключиться снова, нужно новое одобрение на сервере.", "The node key is removed. Connecting again needs a new approval on the server.")}</p>
  </Dialog>
{/if}

<style>
  form { display: flex; align-items: center; gap: 8px; }
  input { flex: 1; max-width: 420px; min-width: 0; height: 34px; padding: 0 10px; }
  .hint { font-size: 12.5px; color: var(--muted); }
  .mono { font-family: var(--mono-text); }
  .node { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
  .dot { width: 9px; height: 9px; border-radius: 50%; background: var(--hook-ok); flex: none; }
  .text { font-size: 14px; }
  b { font-weight: 600; }
  .state { color: var(--muted); }
  .failed .dot { background: var(--hook-fail); }
  .failed .text, .failed .state { color: var(--w-fail); }
  .node :global(.leave) { margin-left: auto; }
</style>
