/** The values that the backend writes into the page. The build leaves the placeholders in place, the dev server fills them. */
export const NONCE = "__AIFLOW_NONCE__";

const METAS = {
  __AIFLOW_TOKEN__: "aiflow-token",
  __AIFLOW_LANG__: "aiflow-lang",
  __AIFLOW_MODE__: "aiflow-mode",
  __AIFLOW_TERMINAL__: "aiflow-terminal",
} as const;

export const PLACEHOLDERS = [NONCE, ...Object.keys(METAS)];

/** The text of a meta's `content` attribute, still HTML-encoded: it goes into the same place of our page. */
const metaContent = (html: string, name: string): string | null =>
  html.match(new RegExp(`<meta\\s+name="${name}"\\s+content="([^"]*)"`))?.[1] ?? null;

/** The backend's values by placeholder, or null when the answer is not the panel (a sign-in page, an error). */
export function pageValues(html: string, csp: string): Map<string, string> | null {
  if (metaContent(html, "aiflow-token") === null) return null;
  const values = new Map<string, string>();
  for (const [placeholder, name] of Object.entries(METAS)) values.set(placeholder, metaContent(html, name) ?? "");
  // A nonce is base64: none of its characters needs encoding in an attribute.
  values.set(NONCE, csp.match(/'nonce-([^']+)'/)?.[1] ?? "");
  return values;
}

export function fillPage(html: string, values: Map<string, string>): string {
  let page = html;
  for (const [placeholder, value] of values) page = page.replaceAll(placeholder, () => value);
  return page;
}
