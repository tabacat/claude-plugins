<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { answer, json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { settingsRoutes } from "../../fixtures/settings.ts";
  import type { Panel } from "../../lib/panel.svelte.ts";
  import { openProjectSettings, ProjectSettingsWindow } from "./index.ts";

  const project = (panel: Panel) => openProjectSettings(panel, panel.server ? "n1/shop-api" : "shop-api");
  const refused = () => json({ error: "two options are wrong", fields: { base_branch: "there is no such branch", max_rounds: "a number from 1 to 20" } }, 400);
  const { Story } = defineMeta({
    title: "Sections/Project settings",
    component: SectionStory,
    parameters: { layout: "fullscreen" },
    args: { Section: ProjectSettingsWindow, routes: () => settingsRoutes(), prepare: project },
  });
</script>

<!-- "Models" has the role rows, "Folders" the attached folders. -->
<Story name="Project" />
<Story name="Defaults for all projects" args={{ mode: "local", prepare: (panel: Panel) => openProjectSettings(panel, null) }} />
<Story name="A tool that is not there" args={{ routes: () => settingsRoutes({ get_project_config: () => answer("projectConfigTools") }) }} />
<Story name="Save is refused" args={{ routes: () => settingsRoutes({ set_project_config: refused }) }} />
<Story name="Loading" args={{ routes: () => settingsRoutes({ get_project_config: () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ routes: () => settingsRoutes({ get_project_config: () => json({ error: "the file is not JSON" }, 500) }) }} />
