# panel-compare

Developer tool: measures the panel shell (header, projects column, steps column, rail, narrow screen) and the
board centre (project header, task rows, bricks, goals, states, the add-project dialog) against the design
mockup, element by element. Nothing here is built or run by `dotnet build`, `dotnet test` or CI.

## Setup

```
npm install            # playwright, pngjs, pixelmatch; uses the installed Microsoft Edge (channel 'msedge')
```

1. Put the mockup files (`project/*.dc.html`, and the runtime renamed to `project/support.js`) in a folder
   and serve it: `python -I -m http.server 8741 --bind 127.0.0.1 --directory <folder>`.
2. Start the demo panel: `dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8742`.

## Run

```
node compare.js http://127.0.0.1:8741/project http://127.0.0.1:8742 [board narrow rail usage-console project goal goalhuman loading offline empty noprojects addproject remove dialog addproject-bad overlays menu legend toast controls controls-pressed chips button chip controls-menu]
```

The overlay screens open a window on the panel side before probing: `remove` and `dialog` (the remove-project
dialog), `addproject-bad` (add project with the demo folder `C:\Users\me\Downloads\notes`, which the demo answers
as "not a git repository"), `overlays` (the StatesOverlays board, one entry per window: remove, after, amend,
paths), `menu` (the «⋯» menu of a task), `legend` (the «?» window) and `toast`. The `board` screen also pairs the
red-base alert and the review-hold chip.

The control screens (`controls`, `controls-pressed`, `chips`, `button`, `chip`, `controls-menu`) compare the
StatesControls board, Button and Chip. The panel side first builds a fixture with the panel's own classes (one element
per variant and state) and an item calls its state with `pre: { p: async (page) => ... }` (hover, keyboard focus,
mouse down); `disabled` is the attribute. A shot may carry `pre` too. The mockup has no pressed or loading state: the
pressed panel button is compared with the drawn hover one. Computed `boxShadow`, `opacity`, `cursor` and the outline
are compared as well.

For each screen it opens both sides at the same viewport, probes the element pairs listed in `screens.js`
(mockup selector <-> panel selector) and prints only the differences: box x/y/width/height above 2 px, and any
difference in font size/weight, colour, background, padding, border, radius or text decoration. It also writes the
screenshots to `shots/<shot>-mockup.png` and `shots/<shot>-panel.png`; a shot may give one clip per side
(`clip: { m: {...}, p: {...} }`) when the window stands at another place in the mockup board. Several entries of
one screen name are told apart by `part` (printed as `== overlays / after`).

Selector forms: a CSS selector; `text=...` (the smallest element with that own text); `box=...` (the same, then
climbed to the nearest button/link/chip box); a trailing `@n` picks the n-th match (0-based). An item may carry
`rel` (a selector of the same kind): x/y are then measured from that element, so rows that the demo data orders
differently from the mockup are compared by inner offsets.

Expect a few false positives: the root `font-size` (16 px in the mockup, 14 px in the panel) shows up on container
elements, and selectors that match different elements. `dump.js` prints every visible element in a region
(`node dump.js <url> <w> <h> x0,y0,x1,y1`) to look closer; `shot.js` takes one screenshot.

## Before and after a change of the panel

No mockup is needed: the panel is compared with itself.

```
node panel-shots.js http://127.0.0.1:8742 before [screen ...]   # the panel side of every shot of screens.js
# rebuild and restart the demo with the change
node panel-shots.js http://127.0.0.1:8742 after [screen ...]
node pixel-diff.js before after diff                              # a Markdown table; exit code 1 on any difference
```

`panel-shots.js` turns every digit of the page text into 0 and stops the animations before each shot (the demo
times follow the clock) and prints the console and page errors of each screen (CSP violations included).
`pixel-diff.js` writes a diff picture of each differing shot to `diff/`. Two runs of the unchanged panel still
differ by a few anti-aliased pixels on some screens (and `controls-menu` by the focus of the first menu item): take
the `before` shots twice and compare those runs too, to see the noise.
