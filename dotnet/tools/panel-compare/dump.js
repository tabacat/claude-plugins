// Dump the boxes and key styles of visible elements inside a region.
// node dump.js <url> <width> <height> <x0,y0,x1,y1> [waitMs]   (JSON lines to stdout)
const { chromium } = require('playwright');
(async () => {
  const [url, w, h, region, wait] = process.argv.slice(2);
  const [x0, y0, x1, y1] = region.split(',').map(Number);
  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage({ viewport: { width: +w, height: +h } });
  await page.goto(url);
  await page.waitForTimeout(+(wait || 6000));
  const rows = await page.evaluate(([x0, y0, x1, y1]) => {
    const out = [];
    const walk = (root, depth) => {
      for (const el of root.children) {
        const r = el.getBoundingClientRect();
        const cs = getComputedStyle(el);
        if (r.width > 0 && r.height > 0 && r.x >= x0 - 1 && r.y >= y0 - 1 && r.right <= x1 + 1 && r.bottom <= y1 + 1 && cs.visibility !== 'hidden') {
          const own = [...el.childNodes].filter(n => n.nodeType === 3).map(n => n.textContent.trim()).join(' ').slice(0, 40);
          out.push({
            d: depth, t: el.tagName.toLowerCase() + (el.className && typeof el.className === 'string' ? '.' + el.className.trim().split(/\s+/).slice(0, 2).join('.') : ''),
            x: +r.x.toFixed(1), y: +r.y.toFixed(1), w: +r.width.toFixed(1), h: +r.height.toFixed(1), txt: own,
            f: cs.fontSize + '/' + cs.fontWeight + '/' + cs.lineHeight, c: cs.color, bg: cs.backgroundColor,
            p: cs.padding, g: cs.gap, b: cs.border.startsWith('0px') ? '' : cs.border, r: cs.borderRadius === '0px' ? '' : cs.borderRadius, ff: cs.fontFamily.split(',')[0],
          });
        }
        if (el.shadowRoot) walk(el.shadowRoot, depth + 1);
        walk(el, depth + 1);
      }
    };
    walk(document.body, 0);
    return out;
  }, [x0, y0, x1, y1]);
  for (const r of rows) console.log(JSON.stringify(r));
  await browser.close();
})();
