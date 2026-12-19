// Panel-only screenshots of every screen in screens.js (no mockup needed): the panel side of each shot.
// node panel-shots.js <panelBase> <outDir> [screen ...]
//   panelBase: http://127.0.0.1:8742   outDir: a folder for <shot>.png
// Also prints the console errors of each page (CSP violations included), so a broken page shows up here too.
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');
const { screens } = require('./screens');

(async () => {
  const [pBase, outDir, ...only] = process.argv.slice(2);
  fs.mkdirSync(outDir, { recursive: true });
  const browser = await chromium.launch({ channel: 'msedge' });
  let errors = 0;
  for (const s of screens) {
    if (only.length && !only.includes(s.name)) continue;
    const page = await browser.newPage({ viewport: { width: s.w, height: s.h || 1080 } });
    const label = `${s.name}${s.part ? ' / ' + s.part : ''}`;
    page.on('console', (m) => { if (m.type() === 'error') { errors++; console.log(`${label}: console error: ${m.text()}`); } });
    page.on('pageerror', (e) => { errors++; console.log(`${label}: page error: ${e.message}`); });
    await page.goto(`${pBase}/${s.panel}`);
    await page.waitForTimeout(3000);
    if (s.act && s.act.p) { await s.act.p(page); await page.waitForTimeout(800); }
    for (const sh of s.shots || []) {
      if (sh.pre && sh.pre.p) { await sh.pre.p(page); await page.waitForTimeout(300); }
      // The demo data is relative to the clock of the service: times and minutes («создана 08:21», «18 мин», «через 4 с»)
      // change between two runs. Every digit of the page text becomes 0 just before the shot, and animations stop
      // (shimmer of the skeleton, pulses, fades): two runs of the same page then give the same pixels.
      await page.evaluate(() => {
        const walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
        for (let n = walk.nextNode(); n; n = walk.nextNode()) if (/\d/.test(n.nodeValue)) n.nodeValue = n.nodeValue.replace(/\d/g, '0');
      });
      await page.screenshot({ path: path.join(outDir, `${sh.name}.png`), clip: sh.clip.p || sh.clip, animations: 'disabled' });
    }
    await page.close();
  }
  console.log(`${errors} console error(s)`);
  await browser.close();
})();
