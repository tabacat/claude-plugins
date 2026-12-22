import { readdirSync, readFileSync } from "node:fs";
import path from "node:path";
import type { Plugin } from "vite";

/** The folder of the npm package that a module belongs to, or null for our own code. */
export function packageOf(module: string): string | null {
  const [, folder] = module.replaceAll("\\", "/").match(/^\0?(.*\/node_modules\/(?:@[^/]+\/)?[^/]+)\//) ?? [];
  return folder ?? null;
}

/** The licence texts of everything that the page contains, in `licenses/` of the build: the fonts and the bundled packages. */
export function licenses(fonts: string): Plugin {
  return {
    name: "aiflow-licenses",
    apply: "build",
    generateBundle(_, bundle) {
      const emit = (fileName: string, file: string) => this.emitFile({ type: "asset", fileName: `licenses/${fileName}`, source: readFileSync(file, "utf8") });
      for (const file of readdirSync(fonts)) if (file.endsWith(".txt")) emit(file, path.join(fonts, file));
      const modules = Object.values(bundle).flatMap((file) => (file.type === "chunk" ? file.moduleIds : []));
      for (const folder of new Set(modules.map(packageOf))) {
        if (!folder) continue;
        const name = folder.slice(folder.lastIndexOf("/node_modules/") + "/node_modules/".length);
        const file = readdirSync(folder).find((entry) => /^licen[cs]e(\.(md|txt))?$/i.test(entry));
        if (!file) this.error(`the package ${name} in the page has no licence file`);
        emit(`LICENSE-${name.replace("@", "").replace("/", "-")}.txt`, path.join(folder, file));
      }
    },
  };
}
