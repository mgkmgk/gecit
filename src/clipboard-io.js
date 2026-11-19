// Pano okuma/yazma — Electron 45'in eşzamansız pano arayüzü üzerinden.
// (Electron 45'te clipboard.readText/readImage/availableFormats eşzamanlı sürümleri kaldırıldı;
// readText() artık Promise döndürür, görsel için read()/write() + ClipboardItem kullanılır.)
const { clipboard, ClipboardItem } = require('electron');

const PNG = 'image/png';

/** Panodaki düz metin; yoksa ya da okunamazsa '' */
async function readText() {
  try {
    const text = await clipboard.readText();
    return typeof text === 'string' ? text : '';
  } catch {
    return '';
  }
}

async function writeText(text) {
  await clipboard.writeText(String(text));
}

/** Panodaki görsel PNG olarak (Buffer); görsel yoksa null */
async function readPng() {
  try {
    if (!(await clipboard.has(PNG))) return null;
    const items = await clipboard.read();
    for (const item of items) {
      if (item.types.includes(PNG)) {
        const blob = await item.getType(PNG);
        const data = Buffer.from(await blob.arrayBuffer());
        return data.length > 0 ? data : null;
      }
    }
  } catch {}
  return null;
}

async function writePng(png) {
  await clipboard.write([new ClipboardItem({ [PNG]: new Blob([png], { type: PNG }) })]);
}

module.exports = { readText, writeText, readPng, writePng };
