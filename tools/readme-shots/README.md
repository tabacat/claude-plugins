# README screenshots

`readme-shots.mjs` retakes `panel.png`, `stats.png`, `console.png` and `settings.png` in `docs/img/` (1920×1080,
stats 1800×1308, light theme, English interface). Take them again after a change of how the panel looks.

1. Install Playwright (pinned in `package.json`): `npm ci --prefix tools/readme-shots`. It uses the installed Edge, no
   browser download is needed.
2. Start the demo with the English interface: `AIFLOW_LANG=en dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8766`.
3. Run:

```
node tools/readme-shots/readme-shots.mjs [--panel http://127.0.0.1:8766] [--only panel,console] [--out <dir>]
```

The demo has Russian task titles and questions, so every JSON answer and the terminal stream pass through a
Russian → English map in the script (`page.route`, `routeWebSocket`). The run fails when Cyrillic text is left in the
page or in the terminal, so a new demo string needs a map entry.
