// Screenshot helper: node shot.js <url> <width> <height> <out.png> [waitMs]
const { chromium } = require('playwright');
(async () => {
  const [url, w, h, out, wait] = process.argv.slice(2);
  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage({ viewport: { width: +w, height: +h } });
  await page.goto(url);
  await page.waitForTimeout(+(wait || 6000));
  await page.screenshot({ path: out });
  await browser.close();
})();
