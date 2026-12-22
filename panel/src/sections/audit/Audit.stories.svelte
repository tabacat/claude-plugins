<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { audit } from "../../fixtures/server.ts";
  import { AuditPage } from "./index.ts";

  const before = (url: string) => new URL(url, "http://panel").searchParams.get("before");
  const { Story } = defineMeta({ title: "Sections/Audit log", component: SectionStory, args: { Section: AuditPage, tab: "audit", mode: "server" } });
</script>

<Story name="Page" args={{ routes: () => ({ "GET /api/audit": ({ url }) => audit(before(url)) }) }} />
<Story name="The next page fails" args={{ routes: () => ({ "GET /api/audit": ({ url }) => (before(url) ? json({ error: "the database is locked" }, 500) : audit()) }) }} />
<Story name="Empty" args={{ routes: () => ({ "GET /api/audit": () => ({ rows: [] }) }) }} />
<Story name="Loading" args={{ routes: () => ({ "GET /api/audit": () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ routes: () => ({ "GET /api/audit": () => json({ error: "the database is locked" }, 500) }) }} />
