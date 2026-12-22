import type { StorybookConfig } from "@storybook/svelte-vite";
import type { PluginOption } from "vite";

const named = (plugin: PluginOption, name: string): boolean => !!plugin && typeof plugin === "object" && "name" in plugin && plugin.name === name;

const config: StorybookConfig = {
  framework: "@storybook/svelte-vite",
  stories: ["../src/**/*.stories.svelte"],
  addons: ["@storybook/addon-a11y"],
  core: { disableTelemetry: true },
  // Storybook takes vite.config.ts; the backend's page, its CSP nonce and the proxy are not for it.
  viteFinal: (vite) => ({
    ...vite,
    plugins: vite.plugins?.filter((plugin) => !named(plugin, "aiflow-backend-page")),
    html: undefined,
    server: { ...vite.server, proxy: undefined },
  }),
};

export default config;
