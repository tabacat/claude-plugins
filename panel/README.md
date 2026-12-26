# The aiflow panel

The page of the aiflow panel: Svelte 5, TypeScript, Vite, Storybook. The local service, the server, the installed app and the window of
the desktop app all show it.

The app contains the build of this folder. `dotnet build` and `dotnet run` make it themselves
(`dotnet/src/Aiflow.Web/Panel.targets`) when something here has changed: `npm ci` after a change of the lock file, then `npm run build`. The
backend serves `dist/index.html` with its values in place of `__AIFLOW_*__`, `dist/assets` and `dist/licenses`.

## Commands

Node 24.2 or newer. All commands run in `panel/`, after `npm ci`.

| Command | What it does |
| --- | --- |
| `npm run dev` | dev server on http://127.0.0.1:5173 with the demo panel on port 8766 behind it |
| `npm run dev:service` | the same with the running aiflow service on port 8765: real projects, real actions |
| `npm run storybook` | Storybook on http://127.0.0.1:6006 |
| `npm run check` | types of `.ts` and `.svelte` files; a warning is a failure |
| `npm test` | Vitest |
| `npm run build` | the page in `dist/`, then its check: placeholders, nonces, no inline script, no `eval` |
| `npm run build-storybook` | Storybook in `storybook-static/` |
| `npm run fixtures` | captures `src/fixtures/*.ts` from the demo panel again: the states, the history of a chat and the answers of the other pages (`answers.ts`) |

Start the demo panel first, from the root of the repository:

```
dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8766
```

`AIFLOW_PANEL_URL` names another panel. `/?demo=<scenario>` chooses the data of the demo: `board`, `goal`, `console`, `noprojects`,
`loading`, `offline`, `offlinestale` and others.

The dev server asks the backend for the page on each load and puts its token, mode, language, nonce, CSP and cookies into
`index.html`. So the page in development lives under the same CSP as in the app: no inline script, no `eval`, no other hosts
except the avatars of GitHub (images only).

## Folders

| Folder | What is in it |
| --- | --- |
| `src/styles`, `src/fonts` | colour, shadow and font tokens, reset, fonts. The only global styles |
| `src/kit` | components without any knowledge of aiflow |
| `src/lib` | language, API client, the socket to the local service, store, actions, notification links, UI state, formats, the bridge of the desktop app |
| `src/frame` | the page: header, the dock with the panels around the page of the tab, drawer, banner, first load, no projects |
| `src/sections/<name>` | the content; one entry point `index.ts` for each section |
| `src/fixtures` | captured states and answers, and a panel without a backend, for stories and tests |
| `dev`, `scripts`, `.storybook` | dev server; build for the app, build check, licences and capture; Storybook |

## Rules for a section

1. A section lives in `src/sections/<name>/` and is used only through its `index.ts`. The names that are there now are the contract with
   the frame and the other sections: put the real content behind them. A section does not edit `src/frame`.
2. A section takes everything from the `Panel` object: `const { store, actions, ui, api } = getPanel()` in a component, the first
   argument in an entry function (`openSession(panel, project, task)`). No other singletons: only the language (`T`) and the toast are
   page-wide.
3. State that outlives a component or that an entry function changes: `const legend = perPanel(() => new Legend())`, then `legend(panel)`.
4. A section changes the frame only through `panel.ui`: the tab, the selected project, `showPanel`, `consoles`, `coordinator`, `expanded`,
   `drawer`, `previewShown` and `leavePreview` (only the preview section sets these two).
5. `store.state` is replaced as a whole. Give every `{#each}` a key: then an update leaves the DOM of unchanged rows, with their
   focus, selection and scroll.
6. Types of `/api/state`, the actions of the queue and commands are in `src/lib/types.ts`. The request and the answer of a route or an action
   that only one section uses have their types in that section: `api.action` takes any request with an `action`.
7. The names and formats of the `localStorage` keys must not change: browsers of the users have them. Read and write them with `src/lib/storage.ts`.
8. Windows of a section go into its `…Windows` component: the frame keeps it mounted over every tab. A component inside a tab or a
   panel of the dock can be hidden together with its place.

| Section | Entry point |
| --- | --- |
| `board` | `ProjectList`, `Board`, `CurrentSteps`, `BoardWindows`, `stepCounts`, `openLegend`, `openAddProject`, `goToTask` |
| `usage`, `stats`, `events`, `nodes`, `audit` | the page of the tab |
| `settings` | `SettingsPage`; `SettingsWindows` for the wizard of the first run |
| `limits` | `LimitsCard`, at the bottom of the projects panel; `ProviderCards`, the same limits in detail on the usage page |
| `project-settings` | `ProjectSettingsWindow`; `openProjectSettings(panel, project)`, where `null` is the defaults for all projects |
| `console` | `ConsoleTabs`, `ConsoleEmpty`, `ConsoleRail` for the panel "Tabs"; `ConsolePanel` with `sessionPanel`, `placeName`, `Dot` for one session in the dock; `ConsoleWindows`, `ConsoleWindow` for `/terminal/<id>`, `openSession`, `openProjectChat`, `openCoordinator`, `openedSession`, `getConsoles` |
| `preview` | `Preview`, in the place of the board; `PreviewWindow` for `/preview?…`; `getPreviews`: the button of a tab, a link in a chat. Only without `panel.server` |

Good to know:

- A page is mounted when its tab opens for the first time and then stays, hidden. To load something only while the page is visible, look at
  `ui.tab`.
- `Polled` (`src/lib/polled.svelte.ts`) is the data of a page that loads when its tab opens and then once a minute while the user can see it.
- The user docks the three panels, `projects`, `steps` and `tabs`, around the centre: the page of the tab or the preview of a task. `src/kit/dock.ts` has
  the tree of rows, columns and stacks, `src/kit/Dock.svelte` draws it. The body of a panel never moves in the document, only its coordinates change:
  a terminal keeps its picture and a frame does not load again. Do not put a body into an `{#if}` or under another parent.
- Every session is a panel of the dock too, with the id `console:<key of its tab>`. Without that id in the layout it lies inside `tabs`, under the strip with
  the tabs; with it, it has a place of its own. Its body is a child of the dock in both cases. `consoles.inside` are the sessions of `tabs`, `consoles.isShown(tab)`
  is true for every one on screen, and `consoles.active` is the one that the preview follows: the last one that the user opened or whose title they pressed.
- A panel can have any width and stand on any side: use `@container dock` (the projects and the steps have it) and `auto-fit`, not the width of
  the window. The body with the tabs is no container: in some browsers a fixed menu inside of one stands in the wrong place. The centre scrolls by itself, the
  window does not, so `--head-h` is 0 in it.
- `ui.layout` is the layout of a window from 1440 px (`ui.docked`). A change is saved in `aiflow.dock` as `{ "v": 1, "layout": <tree> }`. The ids of the
  sessions with places of their own stand in it too: after a load they wait for the tabs, then the ones without a tab go. In a narrower window the frame
  computes a layout that is not saved: steps and tabs are `ui.column`, in the drawer or beside the preview, with the widths of `aiflow.sideW`, and all sessions are in tabs.
- `stepCounts` gives the numbers in the header and on the title of the steps. It must count what `CurrentSteps` shows.
- `openSession`, `openProjectChat` and `openCoordinator` make the console visible from everywhere with `ui.showPanel`, for `tabs` or for the panel of the session: its stack
  expands with it on top, and in a narrow window the drawer opens. A tab that opens by itself (after a reload, after a restart of the service) changes none of these.
- With the setting `console_close_finished` a tab closes when its task becomes `merged`, `done` or `cancelled`. A tab opened after that, a pinned
  one and one with an unsent message stay.
- `openedSession(panel, project, task)` is reactive: the `key` of the session that the tab of the task shows, or "".
- `ui.console` is read-only: the tabs are on top of their stack, also while this is collapsed or the drawer is closed. `ui.expanded` is the panel, `tabs`
  or a session with a place of its own, that stands in the centre in place of the board; it is not a part of the layout.
- Local mode: the page has one WebSocket to the service, `panel.live` (`src/lib/live.ts`). It brings the state, first whole and then as patches, and the
  new events of every open chat, on screen or not. Do not add a request that stays open: a browser has six connections for one address, and the
  chats and the actions need them. On the server `panel.live` is null, and the store polls `/api/state`.
- `ui.preview` is true while the preview of a task stands in the place of the board. `ui.beside` says whether steps and tabs stand on the page and not in the
  drawer: from 1440 px, and next to the preview from 861 px. Use it, not a media query. The list of projects goes below 1200 px while the preview is open.
- The preview never opens without the user: a press on the button, the chat of the designer, a link in the chat. Its frames stay loaded while the
  tab of their task is open. It asks `serve_ready` only while it is on screen and the process has not answered yet.
- `actions.act({ action: "open_session", … })` opens the external terminal, not the console of the panel.
- A list, a menu or a window that opens at a button takes its place from `beside` (`src/kit/beside.ts`): it stays whole inside the browser window and no
  scrolling parent cuts it. Do not place one with `position: absolute`.
- `Escape` closes the drawer, but not inside `data-console`: there it is a key of the session. Menus and windows of the kit keep their
  own `Escape`.
- Sockets and the channel between windows go through `panel.connections`, not through `WebSocket` directly. In a test or a story `FakeConnections` from
  `src/fixtures/connections.ts` takes their place. `fakePanel` always answers the socket of the page itself (`FakeLive`), from the `GET /api/state` of the
  story or the test; `connections.live.openChats` sends events to a chat.
- xterm.js is a chunk of its own and loads with the first terminal. A page that stays open over an update of the app does not find that
  chunk any more: the console then says so and offers to reload the page.
- The build puts the licences of the fonts, xterm.js and Svelte into `dist/licenses` (`scripts/licenses.ts`). A new package or font in the
  page needs its licence there.
- The server refuses the settings actions of a computer (`get_tools`, `get_machine_settings`, `check_update` and others). A section asks for them only
  when `panel.server` is false.
- The project settings have no list of options in the panel: the service sends the sections, the texts and the defaults.

## Stories

`npm run storybook` shows every section and every part of the kit without a backend. In an aiflow task start it only to show the
user a look or to check a change of the look, with
`aiflow serve <task id> --name storybook --dir panel -- npm run storybook -- --port {port} --exact-port`: a direct link to a story is
`<address>/?path=/story/<story id>`.

`*.stories.svelte` with `defineMeta` from `@storybook/svelte-vite`. The toolbar has the theme, the language and the mode. A story of a section makes its
panel with `fakePanel` and `fixture` from `src/fixtures`: see `src/frame/FrameStage.svelte`,
and `src/sections/console/stories` for terminals and chats with ready output. The name of a story is plain text in the
file: Storybook does not find stories made in an `{#each}`.

`fixture` has `board`, `console`, `noprojects`, `rows` (every kind of row) and `goal`, `goalhuman`, `goalout`, `goaldeciding`, `goalreached` (a goal in
each state). For the server it leaves out the local parts and gives the projects to two nodes. When one task or project is enough, make it
with `src/sections/board/testing.ts`.

`src/sections/board/stories/BoardStage.svelte` is the stage of the board: the whole page, or only the part that the story gives as `children`.

A story of the whole page takes its backend from `StoryService` (`src/fixtures/service.ts`): every tab of the page has data, and the consoles open. When a
page asks for a new route or action, add it there too: without it the page shows `no route …` in the story.

One section without the frame: `src/fixtures/SectionStory.svelte` in a story, `openSection` from `src/fixtures/testing.ts` in a test.
`answer("usage")` gives a captured answer with its dates moved to now, `settingsRoutes` the actions of the settings, and `src/fixtures/server.ts` has
the nodes and the audit log, which the demo does not have.
