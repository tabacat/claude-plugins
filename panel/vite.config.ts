import path from "node:path";
import { svelte } from "@sveltejs/vite-plugin-svelte";
import { svelteTesting } from "@testing-library/svelte/vite";
import { defineConfig } from "vitest/config";
import { NONCE } from "./dev/page.ts";
import { backendPage, backendProxy } from "./dev/plugin.ts";
import { licenses } from "./scripts/licenses.ts";

/** `npm run dev`: the demo panel of this repository. `npm run dev:service`: the running aiflow service. */
const BACKENDS: Record<string, string> = {
  development: "http://127.0.0.1:8766",
  service: "http://127.0.0.1:8765",
};

export default defineConfig(({ mode }) => {
  const backend = process.env.AIFLOW_PANEL_URL || BACKENDS[mode] || BACKENDS.development!;
  return {
    plugins: [svelte({ configFile: false }), svelteTesting(), backendPage(backend), licenses(path.join(import.meta.dirname, "src/fonts"))],
    // No folder of files copied as they are: the backend serves the manifest and the icons.
    publicDir: false,
    // The page's CSP allows only scripts with the nonce of this answer: the backend puts it in place of the placeholder.
    html: { cspNonce: NONCE },
    server: { host: "127.0.0.1", port: 5173, proxy: backendProxy(backend) },
    build: {
      // The first versions with light-dark(): for older ones the build would rewrite every colour token.
      target: ["chrome123", "edge123", "firefox120", "safari17.5"],
      // A small font as a data: URL is against the CSP.
      assetsInlineLimit: 0,
      chunkSizeWarningLimit: 1000,
    },
    test: {
      environment: "jsdom",
      include: ["src/**/*.test.ts", "dev/**/*.test.ts", "scripts/**/*.test.ts"],
      restoreMocks: true,
    },
  };
});
