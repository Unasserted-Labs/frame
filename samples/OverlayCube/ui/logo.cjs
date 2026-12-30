// Preserve the official white logo at 1/8 scale. Encode rows in runs for vkCmdClearAttachments.
const fs = require('node:fs');
const { PNG } = require('pngjs');
const { data, width, height } = PNG.sync.read(fs.readFileSync(process.argv[2]));
const runs = [];
for (let y = 0; y < height; y += 8) {
  let start = 0, last = 0;
  for (let x = 0; x <= width; x += 8) {
    let sum = 0;
    if (x < width) {
      for (let j = 0; j < 8; j++)
        for (let i = 0; i < 8; i++) sum += data[((y + j) * width + x + i) * 4 + 3];
    }
    const alpha = Math.round(sum / 64);
    if (alpha !== last) {
      if (last) runs.push([start, y / 8, x / 8 - start, last]);
      start = x / 8;
      last = alpha;
    }
  }
}
fs.writeFileSync('dist/logo.json', JSON.stringify(runs));
