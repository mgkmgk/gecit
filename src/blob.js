// Büyük veri aktarımı (görsel pano) — docs/PROTOKOL.md §3.1
// Veri 256 KiB'lik parçalara bölünür; her parça ayrı bir şifreli çerçevede gider.
const crypto = require('crypto');

const CHUNK_BYTES = 256 * 1024;
const MAX_BLOB_BYTES = 16 * 1024 * 1024;
const TRANSFER_TIMEOUT_MS = 30000;

let nextId = 1;

/**
 * @param {(msg: object) => boolean} send Şifreli kanala mesaj gönderen fonksiyon
 * @returns {boolean} Gönderildiyse true
 */
function sendBlob(send, kind, mime, data, name) {
  if (!Buffer.isBuffer(data) || data.length === 0 || data.length > MAX_BLOB_BYTES) return false;
  const id = nextId++;
  const chunks = Math.ceil(data.length / CHUNK_BYTES);
  const begin = { t: 'blob_begin', id, kind, mime, size: data.length, chunks };
  if (typeof name === 'string' && name) begin.name = name; // dosya panosu (kind: "clip-file")
  if (!send(begin)) return false;
  for (let i = 0; i < chunks; i++) {
    send({ t: 'blob_chunk', id, i, data: data.subarray(i * CHUNK_BYTES, (i + 1) * CHUNK_BYTES).toString('base64') });
  }
  return send({ t: 'blob_end', id, sha256: crypto.createHash('sha256').update(data).digest('hex') });
}

/** Gelen blob_* mesajlarını birleştirir. Her alan doğrulanır; hatalı aktarım sessizce atılır. */
class BlobReceiver {
  constructor() {
    this.current = null;
  }

  reset() {
    this.current = null;
  }

  /** @returns {null | {kind: string, mime: string, data: Buffer}} Aktarım tamamlandıysa veri */
  handle(msg) {
    if (msg.t === 'blob_begin') {
      this.current = null;
      const { id, size, chunks } = msg;
      if (typeof msg.kind !== 'string' || typeof msg.mime !== 'string') return null;
      if (!Number.isInteger(id) || !Number.isInteger(size) || size < 1 || size > MAX_BLOB_BYTES) return null;
      if (chunks !== Math.ceil(size / CHUNK_BYTES)) return null;
      this.current = {
        id, kind: msg.kind.slice(0, 32), mime: msg.mime.slice(0, 64),
        // Ad yalnızca bilgi amaçlıdır; dosyaya yazan taraf ayrıca güvenli hale getirmelidir
        name: typeof msg.name === 'string' ? msg.name.slice(0, 255) : '',
        data: Buffer.alloc(size), chunks, next: 0, offset: 0, startedAt: Date.now(),
      };
      return null;
    }

    const cur = this.current;
    if (!cur || msg.id !== cur.id) return null;

    if (msg.t === 'blob_chunk') {
      if (msg.i !== cur.next || typeof msg.data !== 'string' || Date.now() - cur.startedAt > TRANSFER_TIMEOUT_MS) {
        this.current = null; // sıra bozuk ya da zaman aşımı: aktarım iptal
        return null;
      }
      const part = Buffer.from(msg.data, 'base64');
      if (part.length === 0 || part.length > CHUNK_BYTES || cur.offset + part.length > cur.data.length) {
        this.current = null;
        return null;
      }
      part.copy(cur.data, cur.offset);
      cur.offset += part.length;
      cur.next += 1;
      return null;
    }

    if (msg.t === 'blob_end') {
      this.current = null;
      if (cur.next !== cur.chunks || cur.offset !== cur.data.length) return null;
      const hash = crypto.createHash('sha256').update(cur.data).digest('hex');
      if (typeof msg.sha256 !== 'string' || msg.sha256.toLowerCase() !== hash) return null;
      return { kind: cur.kind, mime: cur.mime, name: cur.name, data: cur.data };
    }
    return null;
  }
}

function isBlobMessage(msg) {
  return msg.t === 'blob_begin' || msg.t === 'blob_chunk' || msg.t === 'blob_end';
}

module.exports = { sendBlob, BlobReceiver, isBlobMessage, CHUNK_BYTES, MAX_BLOB_BYTES };
