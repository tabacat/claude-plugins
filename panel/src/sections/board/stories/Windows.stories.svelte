<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { Routes } from "../../../fixtures/index.ts";
  import type { ActionRequest } from "../../../lib/types.ts";
  import { makeProject } from "../testing.ts";
  import BoardStage from "./BoardStage.svelte";

  const { Story } = defineMeta({ title: "Board/Windows", component: BoardStage, parameters: { layout: "fullscreen" }, args: { data: "rows" } });

  const action = (answer: (request: ActionRequest) => object | Promise<object>): Routes => ({ "POST /api/action": ({ body }) => answer(body as ActionRequest) });
  const never = () => new Promise<object>(() => undefined);
  const dependents = { dependents: [{ id: "cart-export-xlsx", title: "Cart export" }, { id: "guide", title: "Guide", project: "docs-site" }] };
</script>

<Story name="Legend" args={{ prepare: (board) => (board.dialog = { kind: "legend" }) }} />
<Story name="Give a task (server)" args={{ data: () => [makeProject({ name: "webshop", monitor_pid: 1, concurrency: 2, can_design: true })], prepare: (board, key) => (board.dialog = { kind: "enqueue", project: key("webshop") }) }} />
<Story name="Give a task: no UI preview (server)" args={{ prepare: (board, key) => (board.dialog = { kind: "enqueue", project: key("shop-api") }) }} />
<Story name="Amend" args={{ prepare: (board, key) => (board.dialog = { kind: "amend", project: key("shop-api"), task: "cache-cart-totals" }) }} />
<Story name="After" args={{ prepare: (board, key) => (board.dialog = { kind: "after", project: key("shop-api"), task: "cart-export-xlsx" }) }} />
<Story name="Allow paths (local)" args={{ prepare: (board, key) => (board.dialog = { kind: "paths", project: key("shop-api"), task: "login-rate-limit" }) }} />
<Story name="Attach files (local)" args={{ prepare: (board, key) => (board.dialog = { kind: "files", project: key("shop-api"), task: "cache-cart-totals", files: [new File(["total"], "totals.csv")] }) }} />
<Story name="Cancel: asking for the dependents" args={{ routes: action(never), prepare: (board, key) => (board.dialog = { kind: "cancel", project: key("shop-api"), task: "csv-export" }) }} />
<Story name="Cancel with dependents" args={{ routes: action(() => dependents), prepare: (board, key) => (board.dialog = { kind: "cancel", project: key("shop-api"), task: "csv-export" }) }} />
<Story name="More rounds" args={{ data: "goalout", prepare: (board, key) => (board.dialog = { kind: "rounds", project: key("analytics"), task: "funnel-dashboard" }) }} />
<Story name="Script output (local)" args={{ data: "board", routes: { "GET /api/script_log": () => ({ text: "> build\n> vite build\n\nbuilt in 1.2 s\n".repeat(12), truncated: true }) }, prepare: (board, key) => (board.dialog = { kind: "script", project: key("shop-api"), task: "orders-index", index: 0 }) }} />
<Story name="Script output: loading (local)" args={{ data: "board", routes: { "GET /api/script_log": never }, prepare: (board, key) => (board.dialog = { kind: "script", project: key("shop-api"), task: "orders-index", index: 0 }) }} />
<Story name="Add a project (local)" args={{ prepare: (board) => (board.dialog = { kind: "add-project" }) }} />
<Story name="Remove a project (local)" args={{ prepare: (board, key) => (board.dialog = { kind: "forget", project: key("shop-api") }) }} />
