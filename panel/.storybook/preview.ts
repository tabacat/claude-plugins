import type { Preview } from "@storybook/svelte-vite";
import "../src/styles/index.css";
import "./nier.css";
import Stage from "./Stage.svelte";

const toolbar = <I extends string>(title: string, icon: I, items: { value: string; title: string }[]) => ({
  toolbar: { title, icon, items, dynamicTitle: true },
});

const preview: Preview = {
  globalTypes: {
    theme: toolbar("Theme", "mirror", [
      { value: "light", title: "Light" },
      { value: "dark", title: "Dark" },
      { value: "nier", title: "NieR (trial)" },
    ]),
    lang: toolbar("Language", "globe", [
      { value: "ru", title: "Русский" },
      { value: "en", title: "English" },
    ]),
    mode: toolbar("Mode", "browser", [
      { value: "local", title: "Local panel" },
      { value: "server", title: "Server" },
    ]),
  },
  initialGlobals: { theme: "light", lang: "ru", mode: "local" },
  parameters: { layout: "padded", controls: { expanded: true } },
  decorators: [
    (_, { globals }) => ({ Component: Stage, props: { theme: globals.theme, lang: globals.lang, mode: globals.mode } }),
  ],
};

export default preview;
