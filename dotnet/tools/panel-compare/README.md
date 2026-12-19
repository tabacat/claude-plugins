# panel-compare

Developer tool: measures the panel shell (header, projects column, steps column, rail, narrow screen) and the
board centre (project header, task rows, bricks, goals, states, the add-project dialog) against the design
mockup, element by element. Nothing here is built or run by `dotnet build`, `dotnet test` or CI.

## Setup

```
npm install            # playwright only; uses the installed Microsoft Edge (channel 'msedge')
```

1. Put the mockup files (`project/*.dc.html`, and the runtime renamed to `project/support.js`) in a folder
   and serve it: `python -I -m http.server 8741 --bind 127.0.0.1 --directory <folder>`.
2. Start the demo panel: `dotnet run --project dotnet/src/Aiflow -- ui --demo --port 8742`.

## Run

```
node compare.js http://127.0.0.1:8741/project http://127.0.0.1:8742 [board narrow rail usage-console project goal goalhuman loading offline empty noprojects addproject]
```

For each screen it opens both sides at the same viewport, probes the element pairs listed in `screens.js`
(mockup selector <-> panel selector) and prints only the differences: box x/y/width/height above 2 px, and any
difference in font size/weight, colour, background, padding, border or radius. It also writes the screenshots to
`shots/<screen>-mockup.png` and `shots/<screen>-panel.png`.

Selector forms: a CSS selector; `text=...` (the smallest element with that own text); `box=...` (the same, then
climbed to the nearest button/link/chip box); a trailing `@n` picks the n-th match (0-based). An item may carry
`rel` (a selector of the same kind): x/y are then measured from that element, so rows that the demo data orders
differently from the mockup are compared by inner offsets.

Expect a few false positives: the root `font-size` (16 px in the mockup, 14 px in the panel) shows up on container
elements, and selectors that match different elements. `dump.js` prints every visible element in a region
(`node dump.js <url> <w> <h> x0,y0,x1,y1`) to look closer; `shot.js` takes one screenshot.
