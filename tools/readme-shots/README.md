# README screenshots

`readme-shots.mjs` retakes `panel.png`, `stats.png`, `console.png`, `chat.png`, `chat-model.png` and `settings.png` in
`docs/img/` (light theme, English interface): 1920×1080, stats 1800×1308; `chat` and `chat-model` are only the chat
column of a 1920×800 window. Take them again after a change of how the panel looks.

For the two chat shots the script patches the history of the demo chat (`/api/session/<sid>/history`): no question, the
session idle, and a second turn that the user has stopped, so that its message has the “Edit” button.

1. Install Playwright (pinned in `package.json`): `npm ci --prefix tools/readme-shots`. It uses the installed Edge, no
   browser download is needed.
2. Start the demo with the English interface: `AIFLOW_LANG=en dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8766`.
3. Run:

```
node tools/readme-shots/readme-shots.mjs [--panel http://127.0.0.1:8766] [--only panel,chat] [--out <dir>]
```

The demo has Russian task titles and questions, so every JSON answer and the terminal stream pass through a
Russian → English map in the script (`page.route`, `routeWebSocket`). The event stream of a chat
(`/api/session/<sid>/events`) does not pass through it: its text is English only because the demo runs with
`AIFLOW_LANG=en`. The run fails when Cyrillic text is left in the page or in the terminal, so a new demo string that
comes in a JSON answer or in the terminal needs a map entry.
