<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { answer, json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { settingsRoutes } from "../../fixtures/settings.ts";
  import { ProjectSettingsWindow } from "../project-settings/index.ts";
  import { SettingsPage, SettingsWindows } from "./index.ts";

  const refused = () => json({ error: "the file is read-only" }, 500);
  const never = () => new Promise<never>(() => undefined);
  const { Story } = defineMeta({
    title: "Sections/Settings",
    component: SectionStory,
    args: { Section: SettingsPage, also: ProjectSettingsWindow, tab: "settings", routes: () => settingsRoutes() },
  });
</script>

<!-- The toolbar's mode "Server" shows only the version. -->
<Story name="Page" />
<Story name="Every state of a tool" args={{ mode: "local", routes: () => settingsRoutes({ get_tools: () => answer("toolsStates") }) }} />
<Story name="Connected to a server" args={{ mode: "local", change: (state) => (state.node = { origin: "https://aiflow.example.com", status: "approved", state: "connected", fingerprint: "3f9a 41c7 08be 6d52" }) }} />
<Story name="Revoked by the server" args={{ mode: "local", change: (state) => (state.node = { origin: "https://aiflow.example.com", status: "revoked", state: "the server revoked this node", fingerprint: "3f9a 41c7 08be 6d52" }) }} />
<Story name="Loading" args={{ mode: "local", routes: () => ({ ...settingsRoutes({ get_machine_settings: never, get_tools: never }), "GET /api/version": never }) }} />
<Story name="Error" args={{ mode: "local", fixture: "noprojects", routes: () => ({ ...settingsRoutes({ get_machine_settings: refused, get_tools: refused }), "GET /api/version": refused }) }} />
<Story name="Update available" args={{ mode: "local", routes: () => settingsRoutes({ check_update: () => ({ update: true, latest: "9.9.9", latest_url: "https://example.com/9.9.9" }), update_app: never }) }} />
<Story name="Update in progress" args={{ mode: "local", routes: () => ({
  ...settingsRoutes(), "GET /api/version": () => ({ version: { ...answer("version") as object, updating: { version: "9.9.9", percent: 42, size: 24_500_000 } } }),
}) }} />
<Story name="Update is put together" args={{ mode: "local", routes: () => ({
  ...settingsRoutes(), "GET /api/version": () => ({ version: { ...answer("version") as object, updating: { version: "9.9.9", percent: 0, size: 318_000_000, preparing: true } } }),
}) }} />
<Story name="Every change is refused" args={{ mode: "local", routes: () => settingsRoutes(Object.fromEntries(["set_tick_seconds", "set_ui_port", "set_update_channel", "set_session_open", "set_limits_warn_percent", "set_opencode_key", "set_lang", "check_update", "node_join", "set_tool", "check_tool"].map((name) => [name, refused]))) }} />
<Story name="Wizard of the first run" args={{ mode: "local", Section: SettingsWindows, routes: () => settingsRoutes({ get_tools: () => answer("toolsSetup") }) }} />
<Story name="Wizard, no tools" args={{ mode: "local", Section: SettingsWindows, routes: () => settingsRoutes({ get_tools: () => {
  const { tools } = answer("toolsSetup");
  return { setup_done: false, tools: tools.map((tool) => ({ ...tool, state: "missing", install: tool.install || "npm install -g example-cli" })) };
} }) }} />
