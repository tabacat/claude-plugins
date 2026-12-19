// Centered pages: node center-shots.js <mockupBase> <panelBase> <outDir>
// Shoots the Usage and Settings pages of the mockup and of the demo panel at 1920x1080.
const { chromium } = require('playwright');
(async () => {
  const [mock, panel, out] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'msedge' });
  const shots = [
    { name: 'usage', file: 'BoardSplitUsage.dc.html', tab: 2 },
    { name: 'settings', file: 'BoardSplitSettings.dc.html', tab: -1 },
  ];
  for (const s of shots) {
    const m = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
    await m.goto(`${mock}/${s.file}`);
    await m.waitForTimeout(3000);
    await m.screenshot({ path: `${out}/${s.name}-centered-design-1920.png` });
    await m.close();
    const p = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
    await p.goto(`${panel}/?demo=board`);
    await p.waitForTimeout(3000);
    const btn = s.tab > 0 ? p.locator(`.tabs button:nth-child(${s.tab})`) : p.locator('.tabs button').last();
    await btn.click();
    await p.waitForTimeout(1500);
    await p.screenshot({ path: `${out}/${s.name}-centered-panel-1920.png` });
    await p.close();
  }
  await browser.close();
})();
