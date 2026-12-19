// Statistics tab: node stats-shots.js <mockupBase> <panelBase> <outDir>
// Shoots the mockup screen StatsScreen and the «Статистика» tab of the demo panel at 1920 wide.
// The board column scrolls inside the page, so the viewport is tall enough to show the whole tab.
const { chromium } = require('playwright');
(async () => {
  const [mock, panel, out] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'msedge' });
  const viewport = { width: 1920, height: 1900 };

  const m = await browser.newPage({ viewport });
  await m.goto(`${mock}/StatsScreen.dc.html`);
  await m.waitForTimeout(3000);
  await m.screenshot({ path: `${out}/stats-design-1920.png` });
  await m.close();

  const p = await browser.newPage({ viewport });
  await p.goto(`${panel}/?demo=board`);
  await p.waitForTimeout(3000);
  await p.locator('.tabs button:nth-child(3)').click();
  await p.waitForTimeout(2000);
  await p.screenshot({ path: `${out}/stats-panel-1920.png` });
  await p.close();

  await browser.close();
})();
