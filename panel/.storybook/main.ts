import type { StorybookConfig } from "@storybook/svelte-vite";
import type { PluginOption } from "vite";

/** Plugins of vite.config.ts that are only for the page of the app. */
const PAGE_ONLY = ["aiflow-backend-page", "aiflow-licenses"];
const pageOnly = (plugin: PluginOption): boolean => !!plugin && typeof plugin === "object" && "name" in plugin && PAGE_ONLY.includes(plugin.name);

const config: StorybookConfig = {
  framework: "@storybook/svelte-vite",
  stories: ["../src/**/*.stories.svelte"],
  addons: ["@storybook/addon-a11y"],
  core: { disableTelemetry: true },
  // Storybook takes vite.config.ts; the backend's page, its CSP nonce, the proxy and the licence files are not for it.
  viteFinal: (vite) => ({
    ...vite,
    plugins: vite.plugins?.filter((plugin) => !pageOnly(plugin)),
    html: undefined,
    server: { ...vite.server, proxy: undefined },
  }),
};

export default config;
