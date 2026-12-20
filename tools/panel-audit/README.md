# Panel audit

Measures the panel (`dotnet/src/Aiflow.Web/Panel/ui.html`) against the frozen design files and lists every
difference above 2 px in geometry and every difference in font, fill and colour. Both sides open in Edge
(Playwright, channel `msedge`); each element pair is measured with `getBoundingClientRect` and computed styles,
relative to the screen's anchor element.

## Setup

1. Fetch the design project (the `*.dc.html` files and `support.js`) into a folder outside the repository, or
   into a folder that git ignores. The design is not committed. With the claude-artifacts connector: read every
   file that `list_files` names for the v2.2.0 design artifact (slug `28e80b3c-5adf-44da-98ac-f0c3b0770477`) with
   `read_file` and write it under `<design>/project/`.
2. Install Playwright (pinned in `package.json`): `npm install --prefix tools/panel-audit`.
   Edge must be installed; no browser download is needed.
3. Start the demo panel: `dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8766`.

## Run

From the repository root:

```
node tools/panel-audit/audit.mjs --design <design> --panel http://127.0.0.1:8766/ [--screens usage,settings] [--out tools/panel-audit/out]
```

`<design>` is the folder that holds `project/`. The script serves it itself. Output goes to `--out`
(default `tools/panel-audit/out`, ignored by git):

- `diff.md`: one table per screen, only the differences;
- `diff.json`: the full measurements of every pair;
- `<screen>-design.png`, `<screen>-panel.png`: screenshots of both sides.

## README screenshots

`readme-shots.mjs` retakes `panel.png`, `stats.png`, `console.png` and `settings.png` in `docs/img/` (1920×1080,
stats 1800×1308, light theme, English interface). Start the demo with `AIFLOW_LANG=en`, then:

```
node tools/panel-audit/readme-shots.mjs [--panel http://127.0.0.1:8766] [--only panel,console] [--out <dir>]
```

The demo fixture has Russian task titles and questions, so every JSON answer and the terminal stream pass through a
Russian → English map in the script (`page.route`, `routeWebSocket`). The run fails when Cyrillic text is left, in the
page text or in the translated terminal frames (the terminal is a canvas, so its frames are checked), so a new demo
string needs a map entry.

## Screens

`screens.mjs` holds the screen map. Each screen has a `design` side, a `panel` side and `pairs`. A side has:

- `file` (design, relative to `<design>`) or `path` (panel, for example `/?demo=board#usage`);
- `viewport`: optional, default 1920×1080;
- `routes(page)`: Playwright `page.route` overrides installed before the page loads. They give the panel the
  data that the design shows (limit windows, usage rows, a missing opencode key) without changes to the demo
  server. `data.mjs` holds that data;
- `ready`: an expression that must become true before measuring; `setup`: an async expression run after it
  (open a dialog, click a button);
- `prelude`: code that defines variables for the expressions of that side;
- `anchor`: the element that geometry is relative to; `shot`: the element to screenshot (default the viewport).

`pairs` are `{ name, d, p, g, s }`, where `d` and `p` are expressions that find the element on each side, `g` the
geometry keys to compare (`xywh`) and `s` the style groups (`type`, `fill`, `color`).

A screen with no `design` side is screenshotted only (a state the design does not draw, such as loading).
To add a screen, add an entry to `SCREENS`; `--screens` selects entries by name.
