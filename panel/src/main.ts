import { mount } from "svelte";
import Frame from "./frame/Frame.svelte";
import { setLang, toLang } from "./lib/lang.svelte.ts";
import { Panel } from "./lib/panel.svelte.ts";
import "./styles/index.css";

/** What the backend put into the page: see index.html. */
const meta = (name: string): string => document.querySelector<HTMLMetaElement>(`meta[name="aiflow-${name}"]`)?.content ?? "";

const mode = meta("mode") === "server" ? "server" : "local";
setLang(toLang(meta("lang")));
const preview = location.pathname === "/preview" ? location.search : null;
mount(Frame, {
  target: document.getElementById("app")!,
  props: { panel: new Panel({ mode, token: meta("token"), terminal: meta("terminal"), preview, desktop: window.aiflowDesktop, hash: location.hash }) },
});

// The worker shows the page "the service is not running". The server needs none, and in development it would serve old files.
if (import.meta.env.PROD && mode === "local") navigator.serviceWorker?.register("/sw.js").catch(() => undefined);
