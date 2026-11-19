// Pano eşitleme: metin (clip) ve görsel (blob_* — bkz. docs/PROTOKOL.md §3.1).
// Değişiklik, Windows'un pano sıra numarasıyla algılanır; pano içeriği boşuna okunmaz.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Gecit
{
    internal sealed class ClipboardSync : IDisposable
    {
        public const int MaxTextChars = 200000;
        public const int MaxBlobBytes = 16 * 1024 * 1024;
        public const int ChunkBytes = 256 * 1024;
        private const int MaxImageSide = 16384;
        private const long MaxImagePixels = 64L * 1000 * 1000;
        private const int TransferTimeoutMs = 30000;
        private const int MaxFrameBytes = 1024 * 1024 - 64; // şifreli çerçeve sınırı − etiket payı

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        private sealed class Incoming
        {
            public string Kind;
            public string Name;
            public double Id;
            public byte[] Data;
            public int Chunks, Next, Offset;
            public long StartedAt;
        }

        private readonly Network _net;
        private readonly Settings _settings;
        private readonly Action<string> _log;
        private readonly SynchronizationContext _ui;
        private readonly System.Windows.Forms.Timer _timer;
        private uint _sequence;
        private string _lastText = "";
        private Incoming _incoming;
        private int _sendId;

        /// <summary>Karşı taraf görsel aktarımını (blob) destekliyor mu (info.caps).</summary>
        public bool PeerSupportsBlob;
        /// <summary>Karşı taraf dosya panosunu (file) destekliyor mu (info.caps).</summary>
        public bool PeerSupportsFile;

        private static string IncomingFolder => Path.Combine(Settings.Folder, "Gelen");

        public ClipboardSync(Network net, Settings settings, Action<string> log)
        {
            _net = net;
            _settings = settings;
            _log = log;
            _ui = SynchronizationContext.Current;
            _sequence = GetClipboardSequenceNumber();
            _timer = new System.Windows.Forms.Timer { Interval = 500 };
            _timer.Tick += (s, e) => Poll();
            _timer.Start();
            ThreadPool.QueueUserWorkItem(_ => CleanIncoming());
        }

        // Karşıdan gelen dosyalar geçici olarak "Gelen" klasöründe tutulur; bir günden eskiler silinir
        private static void CleanIncoming()
        {
            try
            {
                if (!Directory.Exists(IncomingFolder)) return;
                foreach (string dir in Directory.GetDirectories(IncomingFolder))
                {
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) > TimeSpan.FromDays(1))
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }
            }
            catch { }
        }

        public void Dispose()
        {
            try { _timer.Stop(); _timer.Dispose(); } catch { }
        }

        public void OnDisconnected()
        {
            PeerSupportsBlob = false;
            PeerSupportsFile = false;
            _incoming = null;
        }

        private static long NowMs => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;

        // ------------------------------------------------------------------ Yerel pano -> karşı taraf
        private void Poll()
        {
            // Yarım kalan gelen aktarım belleği süresiz tutmasın
            Incoming stale = _incoming;
            if (stale != null && NowMs - stale.StartedAt > TransferTimeoutMs) _incoming = null;

            uint sequence = GetClipboardSequenceNumber();
            if (sequence == _sequence) return;
            _sequence = sequence;
            if (!_settings.ClipboardSync || !_net.IsConnected) return;

            try
            {
                // Metin varsa metin gider (Excel/Word hem metin hem görsel koyar: metin tercih edilir)
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (string.IsNullOrEmpty(text) || text == _lastText || text.Length > MaxTextChars) return;
                    _lastText = text;
                    string json = Json.Obj("t", "clip", "text", text);
                    // Kodlanmış hali tek çerçeveye (1 MiB) sığmalı; aksi halde karşı taraf bağlantıyı keser
                    if (Encoding.UTF8.GetByteCount(json) > MaxFrameBytes)
                    {
                        _log("Panodaki metin çok büyük, gönderilmedi.");
                        return;
                    }
                    if (_net.SendRaw(json))
                        _log("Pano metni karşıya gönderildi (" + text.Length + " karakter).");
                    return;
                }

                if (!_settings.ImageClipboard) return;

                // Dosya: Gezgin'de kopyalanan tek dosya (klasör ve çoklu seçim desteklenmez)
                if (Clipboard.ContainsFileDropList())
                {
                    if (!PeerSupportsFile) return;
                    System.Collections.Specialized.StringCollection files = Clipboard.GetFileDropList();
                    if (files.Count != 1 || Directory.Exists(files[0]))
                    {
                        _log("Dosya panosu: yalnızca tek dosya gönderilebilir (klasör ya da çoklu seçim desteklenmiyor).");
                        return;
                    }
                    string path = files[0];
                    ThreadPool.QueueUserWorkItem(_ => ReadAndSendFile(path));
                    return;
                }

                if (!PeerSupportsBlob || !Clipboard.ContainsImage()) return;
                Image image = Clipboard.GetImage();
                if (image == null) return;
                // PNG'ye çevirme ve gönderme arayüzü dondurmasın diye arka planda yapılır
                ThreadPool.QueueUserWorkItem(_ => EncodeAndSend(image));
            }
            catch { }
        }

        private void EncodeAndSend(Image image)
        {
            byte[] png;
            try
            {
                using (image)
                using (var ms = new MemoryStream())
                {
                    image.Save(ms, ImageFormat.Png);
                    png = ms.ToArray();
                }
            }
            catch { return; }

            if (png.Length > MaxBlobBytes)
            {
                Post("Panodaki görsel çok büyük (" + (png.Length / (1024 * 1024)) + " MB), gönderilmedi.");
                return;
            }
            if (SendBlob("clip-image", "image/png", png, null))
                Post("Panodaki görsel karşıya gönderildi (" + Math.Max(1, png.Length / 1024) + " KB).");
        }

        private void ReadAndSendFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) return;
                if (info.Length > MaxBlobBytes)
                {
                    Post("Dosya çok büyük (" + (info.Length / (1024 * 1024)) + " MB); en çok 16 MB gönderilebilir.");
                    return;
                }
                byte[] data = File.ReadAllBytes(path);
                if (SendBlob("clip-file", "application/octet-stream", data, info.Name))
                    Post("Dosya karşıya gönderildi: " + info.Name + " (" + Math.Max(1, data.Length / 1024) + " KB).");
            }
            catch (Exception ex)
            {
                Post("Dosya okunamadı: " + ex.Message);
            }
        }

        /// <summary>Veriyi parçalara bölerek gönderir. Yeni bir aktarım başlarsa eskisi yarıda bırakılır.</summary>
        private bool SendBlob(string kind, string mime, byte[] data, string name)
        {
            int id = Interlocked.Increment(ref _sendId);
            int chunks = (data.Length + ChunkBytes - 1) / ChunkBytes;
            string hash;
            using (var sha = SHA256.Create()) hash = ToHex(sha.ComputeHash(data));

            string begin = name == null
                ? Json.Obj("t", "blob_begin", "id", id, "kind", kind, "mime", mime, "size", data.Length, "chunks", chunks)
                : Json.Obj("t", "blob_begin", "id", id, "kind", kind, "mime", mime, "size", data.Length, "chunks", chunks, "name", name);
            if (!_net.SendRaw(begin))
                return false;
            for (int i = 0; i < chunks; i++)
            {
                // Fare/klavye olayları sıkışmasın: kuyruk boşalmadan yeni parça eklenmez
                while (_net.PendingSends > 4 && _net.IsConnected) Thread.Sleep(4);
                if (!_net.IsConnected || Volatile.Read(ref _sendId) != id) return false;
                int offset = i * ChunkBytes;
                int count = Math.Min(ChunkBytes, data.Length - offset);
                _net.SendRaw(Json.Obj("t", "blob_chunk", "id", id, "i", i, "data", Convert.ToBase64String(data, offset, count)));
            }
            return _net.SendRaw(Json.Obj("t", "blob_end", "id", id, "sha256", hash));
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private void Post(string message)
        {
            _ui.Post(_ => _log(message), null);
        }

        // ------------------------------------------------------------------ Karşı taraf -> yerel pano (arayüz iş parçacığı)
        /// <summary>Pano ile ilgili mesajı işler; mesaj buraya aitse true döner.</summary>
        public bool HandleMessage(Dictionary<string, object> msg)
        {
            switch (Json.GetString(msg, "t"))
            {
                case "clip":
                {
                    string text = Json.GetString(msg, "text");
                    if (_settings.ClipboardSync && !string.IsNullOrEmpty(text) && text.Length <= MaxTextChars)
                    {
                        _lastText = text;
                        try
                        {
                            // Pano başka bir uygulamada kilitliyse birkaç kez yeniden denenir
                            Clipboard.SetDataObject(text, true, 8, 60);
                            _sequence = GetClipboardSequenceNumber(); // kendi yazdığımızı geri gönderme
                            _log("Karşıdan gelen metin panoya alındı (" + text.Length + " karakter).");
                        }
                        catch (Exception ex)
                        {
                            _log("Gelen metin panoya yazılamadı: " + ex.Message);
                        }
                    }
                    return true;
                }
                case "blob_begin":
                {
                    _incoming = null;
                    if (!_settings.ClipboardSync || !_settings.ImageClipboard) return true;
                    double id, size, chunks;
                    string kind = Json.GetString(msg, "kind");
                    if (kind == "clip-image") { if (Json.GetString(msg, "mime") != "image/png") return true; }
                    else if (kind != "clip-file") return true; // bilinmeyen tür yok sayılır
                    if (!Json.TryGetNumber(msg, "id", out id) || !Json.TryGetNumber(msg, "size", out size) || !Json.TryGetNumber(msg, "chunks", out chunks)) return true;
                    if (size < 8 || size > MaxBlobBytes || size != Math.Floor(size)) return true;
                    int expected = ((int)size + ChunkBytes - 1) / ChunkBytes;
                    if ((int)chunks != expected) return true;
                    _incoming = new Incoming
                    {
                        Kind = kind, Name = Json.GetString(msg, "name"), Id = id,
                        Data = new byte[(int)size], Chunks = expected, StartedAt = NowMs,
                    };
                    return true;
                }
                case "blob_chunk":
                {
                    Incoming incoming = _incoming;
                    double id, index;
                    if (incoming == null || !Json.TryGetNumber(msg, "id", out id) || id != incoming.Id) return true;
                    if (!Json.TryGetNumber(msg, "i", out index) || (int)index != incoming.Next || NowMs - incoming.StartedAt > TransferTimeoutMs)
                    {
                        _incoming = null; // sıra bozuk ya da zaman aşımı: aktarım iptal
                        return true;
                    }
                    byte[] part;
                    try { part = Convert.FromBase64String(Json.GetString(msg, "data") ?? ""); }
                    catch { _incoming = null; return true; }
                    if (part.Length == 0 || part.Length > ChunkBytes || incoming.Offset + part.Length > incoming.Data.Length)
                    {
                        _incoming = null;
                        return true;
                    }
                    Buffer.BlockCopy(part, 0, incoming.Data, incoming.Offset, part.Length);
                    incoming.Offset += part.Length;
                    incoming.Next++;
                    return true;
                }
                case "blob_end":
                {
                    Incoming incoming = _incoming;
                    _incoming = null;
                    double id;
                    if (incoming == null || !Json.TryGetNumber(msg, "id", out id) || id != incoming.Id) return true;
                    if (incoming.Next != incoming.Chunks || incoming.Offset != incoming.Data.Length) return true;
                    if (NowMs - incoming.StartedAt > TransferTimeoutMs) return true;
                    string hash;
                    using (var sha = SHA256.Create()) hash = ToHex(sha.ComputeHash(incoming.Data));
                    if (!string.Equals(hash, Json.GetString(msg, "sha256"), StringComparison.OrdinalIgnoreCase))
                    {
                        _log("Gelen veri doğrulanamadı, panoya yazılmadı.");
                        return true;
                    }
                    if (incoming.Kind == "clip-file") PutFile(incoming.Name, incoming.Data);
                    else PutImage(incoming.Data);
                    return true;
                }
            }
            return false;
        }

        // Ağdan gelen dosya adı güvenli hale getirilir: klasör bileşeni, geçersiz karakter ve
        // Windows'un ayrılmış aygıt adları (CON, NUL ...) temizlenir.
        internal static string SafeFileName(string name)
        {
            name = (name ?? "").Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            var sb = new StringBuilder();
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char c in name)
            {
                if (c < 0x20 || Array.IndexOf(invalid, c) >= 0) continue;
                sb.Append(c);
            }
            name = sb.ToString().Trim(' ', '.');
            if (name.Length > 120)
            {
                string ext = Path.GetExtension(name);
                if (ext.Length > 16) ext = "";
                name = name.Substring(0, 120 - ext.Length) + ext;
            }
            if (name.Length == 0) name = "dosya";
            // Windows, adın İLK noktadan önceki kısmını aygıt adı sayar ("NUL.tar.gz" de aygıttır);
            // üst simge rakamlı biçimler (COM¹ ...) de ayrılmıştır
            int dot = name.IndexOf('.');
            string stem = (dot >= 0 ? name.Substring(0, dot) : name).Trim().ToUpperInvariant()
                .Replace('¹', '1').Replace('²', '2').Replace('³', '3');
            string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$" };
            if (Array.IndexOf(reserved, stem) >= 0) name = "_" + name;
            return name;
        }

        // Gelen dosya "Gelen" klasörüne yazılır ve panoya dosya olarak konur: Gezgin'de Ctrl+V ile yapıştırılır.
        // Dosya hiçbir zaman çalıştırılmaz ya da açılmaz.
        private void PutFile(string name, byte[] data)
        {
            if (!_settings.ImageClipboard) return;
            try
            {
                string safe = SafeFileName(name);
                string dir = Path.Combine(IncomingFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, safe);
                File.WriteAllBytes(path, data);

                var files = new System.Collections.Specialized.StringCollection { path };
                var obj = new DataObject();
                obj.SetFileDropList(files);
                Clipboard.SetDataObject(obj, true, 8, 60);
                _sequence = GetClipboardSequenceNumber(); // kendi yazdığımızı geri gönderme
                _lastText = "";
                _log("Karşıdan gelen dosya panoya alındı: " + safe + " (" + Math.Max(1, data.Length / 1024) + " KB) — Ctrl+V ile yapıştırılabilir.");
            }
            catch (Exception ex)
            {
                _log("Gelen dosya kaydedilemedi: " + ex.Message);
            }
        }

        private void PutImage(byte[] png)
        {
            // Yalnızca gerçek ve makul boyutlu PNG kabul edilir (bellek şişirme saldırılarına karşı)
            byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            if (png.Length < 33) return;
            for (int i = 0; i < magic.Length; i++) if (png[i] != magic[i]) return;
            long width = ((long)png[16] << 24) | ((long)png[17] << 16) | ((long)png[18] << 8) | png[19];
            long height = ((long)png[20] << 24) | ((long)png[21] << 16) | ((long)png[22] << 8) | png[23];
            if (width < 1 || height < 1 || width > MaxImageSide || height > MaxImageSide || width * height > MaxImagePixels)
            {
                _log("Gelen görsel çok büyük, panoya yazılmadı.");
                return;
            }

            // Büyük bir görseli çözmek zaman alır: arayüz donmasın diye arka planda çözülür,
            // panoya yazma ise (zorunlu olarak) arayüz iş parçacığında yapılır
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Bitmap bitmap = null;
                try
                {
                    using (var source = new MemoryStream(png))
                    using (Image decoded = Image.FromStream(source))
                        bitmap = new Bitmap(decoded);
                }
                catch
                {
                    Post("Gelen görsel açılamadı, panoya yazılmadı.");
                    return;
                }

                _ui.Post(__ =>
                {
                    try
                    {
                        using (bitmap)
                        using (var pngStream = new MemoryStream(png))
                        {
                            var data = new DataObject();
                            data.SetData(DataFormats.Bitmap, true, bitmap);
                            data.SetData("PNG", false, pngStream); // saydamlığı koruyan uygulamalar için
                            Clipboard.SetDataObject(data, true, 8, 60);
                        }
                        _sequence = GetClipboardSequenceNumber(); // kendi yazdığımızı geri gönderme
                        _lastText = "";
                        _log("Karşıdan gelen görsel panoya alındı (" + width + "×" + height + ") — Ctrl+V ile yapıştırılabilir.");
                    }
                    catch (Exception ex)
                    {
                        _log("Gelen görsel panoya yazılamadı: " + ex.Message);
                    }
                }, null);
            });
        }
    }
}
