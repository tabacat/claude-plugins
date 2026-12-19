// Pixel diff of two folders of panel shots (panel-shots.js): one Markdown table row per shot.
// node pixel-diff.js <beforeDir> <afterDir> [diffDir]
// A shot is "identical" when no pixel differs; otherwise the count of differing pixels is printed and, with diffDir,
// a picture of the differences is written there. Exit code 1 when any shot differs or is missing.
const fs = require('fs');
const path = require('path');
const { PNG } = require('pngjs');
const pixelmatch = require('pixelmatch');

const [aDir, bDir, diffDir] = process.argv.slice(2);
const names = [...new Set([...fs.readdirSync(aDir), ...fs.readdirSync(bDir)])].filter(n => n.endsWith('.png')).sort();
if (diffDir) fs.mkdirSync(diffDir, { recursive: true });
let bad = 0;
console.log('| Screen | Result |\n| --- | --- |');
for (const n of names) {
  const shot = n.replace(/\.png$/, '');
  const pa = path.join(aDir, n), pb = path.join(bDir, n);
  if (!fs.existsSync(pa) || !fs.existsSync(pb)) { bad++; console.log(`| ${shot} | missing in ${fs.existsSync(pa) ? 'after' : 'before'} |`); continue; }
  const a = PNG.sync.read(fs.readFileSync(pa)), b = PNG.sync.read(fs.readFileSync(pb));
  if (a.width !== b.width || a.height !== b.height) { bad++; console.log(`| ${shot} | size ${a.width}x${a.height} -> ${b.width}x${b.height} |`); continue; }
  const diff = new PNG({ width: a.width, height: a.height });
  const n0 = pixelmatch(a.data, b.data, diff.data, a.width, a.height, { threshold: 0 });
  if (n0) { bad++; if (diffDir) fs.writeFileSync(path.join(diffDir, n), PNG.sync.write(diff)); }
  console.log(`| ${shot} | ${n0 ? `${n0} px differ` : 'identical'} |`);
}
process.exitCode = bad ? 1 : 0;
