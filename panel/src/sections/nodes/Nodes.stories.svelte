<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { nodes } from "../../fixtures/server.ts";
  import { NodesPage } from "./index.ts";

  const { Story } = defineMeta({ title: "Sections/Nodes", component: SectionStory, args: { Section: NodesPage, tab: "nodes", mode: "server" } });
</script>

<Story name="Page" args={{ routes: () => ({ "GET /api/nodes": nodes, "POST /api/nodes/n3/approve": () => ({}), "POST /api/nodes/n1/revoke": () => json({ error: "the node is busy" }, 409) }) }} />
<Story name="Empty" args={{ routes: () => ({ "GET /api/nodes": () => ({ nodes: [] }) }) }} />
<Story name="Loading" args={{ routes: () => ({ "GET /api/nodes": () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ routes: () => ({ "GET /api/nodes": () => json({ error: "the database is locked" }, 500) }) }} />
