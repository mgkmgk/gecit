// Geçit ağ katmanı — sunucu tarafı (protokol v2). Başvuru: src/network.js, tanım: docs/PROTOKOL.md
//
// İş parçacıkları:
//  - Dinleme ve her bağlantının okuma döngüsü kendi arka plan iş parçacığında çalışır.
//  - Tüm gönderimler tek bir gönderici iş parçacığından geçer (sıra ve sayaç korunur; fare/klavye
//    kancası hiçbir zaman soket yazımında beklemez).
//  - Olaylar (Connected, Message, ...) arayüz iş parçacığında tetiklenir.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Gecit
{
    internal sealed class PeerInfo
    {
        public string Id;
        public string Name;
        public string Platform;
        public string Ip;
    }

    internal sealed class TrustRecord
    {
        public string Name;
        public string Platform;
        public string Key; // base64, 32 bayt
        public long AddedAt;
        public string LastIp;
    }

    internal interface ITrustStore
    {
        void Load(out string deviceId, Dictionary<string, TrustRecord> trusted);
        void Save(string deviceId, Dictionary<string, TrustRecord> trusted);
    }

    internal sealed class Network : IDisposable
    {
        public const int ProtocolVersion = 2;
        public const int DefaultDiscoveryPort = 45889;
        public const int DefaultDataPort = 45890;
        private const int HandshakeTimeoutMs = 10000;
        private const int MaxHandshakeLine = 8192;
        private const int MaxFrame = 1024 * 1024;
        private const int MaxPending = 4;
        private const int MaxPendingPerIp = 2;
        private const int MaxFailedPins = 5;
        private const int LockoutMs = 60000;
        private const int PeerTimeoutMs = 8000;

        private enum HsState { AwaitHello, AwaitConfirm, Rejected, Done }

        private sealed class Conn
        {
            public Socket Socket;
            public string RemoteIp = "";
            public byte[] Buffer = new byte[4096];
            public int Length;
            public bool Secure;
            public bool Closed;
            public HsState State = HsState.AwaitHello;
            public string Mode;
            public PeerInfo Peer;
            public byte[] Transcript;
            public Crypto.SessionKeys Keys;
            public ulong SendCounter;
            public ulong RecvCounter;
            public long LastRx;
            public long StartedAt;
        }

        public event Action<string> Log;
        public event Action StateChanged;
        public event Action<PeerInfo> Connected;
        public event Action<string> Disconnected;
        public event Action<Dictionary<string, object>> Message;

        public string DeviceId { get; private set; }
        public string DeviceName { get; private set; }
        public string Pin { get; private set; }
        public int DataPort { get; private set; }
        public int DiscoveryPort { get; private set; }
        public int LatencyMs { get; private set; } = -1;

        private readonly SynchronizationContext _ui;
        private readonly ITrustStore _store;
        private readonly object _sync = new object();
        private readonly Dictionary<string, TrustRecord> _trusted = new Dictionary<string, TrustRecord>();
        private readonly HashSet<Conn> _pending = new HashSet<Conn>();
        // Her mesaj, kuyruğa eklendiği andaki oturumla birlikte tutulur: oturum değişirse eski
        // oturuma ait mesajlar (ör. yarım kalmış bir tuş basımı) yeni oturuma gönderilmez.
        private readonly BlockingCollection<KeyValuePair<Conn, string>> _outbox =
            new BlockingCollection<KeyValuePair<Conn, string>>(new ConcurrentQueue<KeyValuePair<Conn, string>>());
        private Conn _active;
        private PeerInfo _peer;
        private int _failedPins;
        private long _lockUntil;
        private TcpListener _listener;
        private UdpClient _udp;
        private Timer _beaconTimer;
        private Timer _pingTimer;
        private volatile bool _running;

        public Network(SynchronizationContext ui, ITrustStore store, int dataPort = DefaultDataPort, int discoveryPort = DefaultDiscoveryPort)
        {
            _ui = ui ?? new SynchronizationContext();
            _store = store;
            DataPort = dataPort;
            DiscoveryPort = discoveryPort;
            DeviceName = Json.Clean(Environment.MachineName);
            DeviceId = Guid.NewGuid().ToString();
            if (_store != null)
            {
                bool loaded = false;
                try
                {
                    string savedId;
                    _store.Load(out savedId, _trusted);
                    if (!string.IsNullOrEmpty(savedId) && savedId.Length <= 64) DeviceId = savedId;
                    loaded = true;
                }
                catch { }
                // Depo okunamadıysa (geçici bir hata olabilir) üzerine boş kayıt YAZILMAZ:
                // aksi halde tüm eşleşmeler silinirdi
                if (loaded) Persist();
            }
            Pin = Crypto.GeneratePin();
        }

        private static long Now => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        private static long UnixMs => (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

        public bool IsConnected { get { lock (_sync) return _active != null; } }
        /// <summary>Gönderilmeyi bekleyen mesaj sayısı (büyük aktarımlar girdiyi geciktirmesin diye izlenir).</summary>
        public int PendingSends => _outbox.Count;
        public PeerInfo Peer { get { lock (_sync) return _peer; } }
        public bool PinLocked => Now < Interlocked.Read(ref _lockUntil);

        // ------------------------------------------------------------------ Yaşam döngüsü
        public void Start()
        {
            if (_running) return;
            _running = true;

            _listener = new TcpListener(IPAddress.Any, DataPort);
            _listener.Start();
            StartThread("Gecit.Accept", AcceptLoop);
            StartThread("Gecit.Send", SendLoop);

            try
            {
                _udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            }
            catch (Exception ex) { Post(() => Log?.Invoke("Keşif yayını başlatılamadı: " + ex.Message)); }

            _beaconTimer = new Timer(_ => SendBeacon(), null, 200, 2000);
            _pingTimer = new Timer(_ => PingTick(), null, 2000, 2000);

            string ips = string.Join(", ", GetLocalIPs());
            Post(() => Log?.Invoke("Sunucu hazır (Port " + DataPort + ") — IP: " + (ips.Length > 0 ? ips : "yerel")));
        }

        public void Dispose()
        {
            _running = false;
            try { _beaconTimer?.Dispose(); } catch { }
            try { _pingTimer?.Dispose(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _udp?.Close(); } catch { }
            Conn active;
            Conn[] pending;
            lock (_sync)
            {
                active = _active;
                pending = new Conn[_pending.Count];
                _pending.CopyTo(pending);
            }
            if (active != null) Close(active, null);
            foreach (var conn in pending) Close(conn, null);
            _outbox.CompleteAdding();
        }

        private static void StartThread(string name, ThreadStart body)
        {
            new Thread(body) { IsBackground = true, Name = name }.Start();
        }

        private void Post(Action action)
        {
            _ui.Post(_ => { try { action(); } catch { } }, null);
        }

        // ------------------------------------------------------------------ Hatırlanan cihazlar
        private void Persist()
        {
            if (_store == null) return;
            try { lock (_sync) _store.Save(DeviceId, _trusted); } catch { }
        }

        public List<KeyValuePair<string, TrustRecord>> GetTrusted()
        {
            lock (_sync) return new List<KeyValuePair<string, TrustRecord>>(_trusted);
        }

        public void ForgetDevice(string id)
        {
            string name;
            Conn toClose = null;
            lock (_sync)
            {
                TrustRecord rec;
                if (!_trusted.TryGetValue(id, out rec)) return;
                name = rec.Name;
                _trusted.Remove(id);
                if (_peer != null && _peer.Id == id) toClose = _active;
            }
            Persist();
            if (toClose != null) Close(toClose, "Cihaz unutuldu");
            Post(() =>
            {
                Log?.Invoke((string.IsNullOrEmpty(name) ? "Cihaz" : name) + " hatırlanan cihazlardan silindi.");
                StateChanged?.Invoke();
            });
        }

        public string RegeneratePin()
        {
            lock (_sync)
            {
                Pin = Crypto.GeneratePin();
                _failedPins = 0;
            }
            Interlocked.Exchange(ref _lockUntil, 0);
            return Pin;
        }

        public void Disconnect()
        {
            Conn active;
            lock (_sync) active = _active;
            if (active != null) Close(active, "Bağlantı kesildi");
        }

        // ------------------------------------------------------------------ Keşif
        private void SendBeacon()
        {
            if (!_running || _udp == null) return;
            byte[] payload = Encoding.UTF8.GetBytes(Json.Obj(
                "app", "gecit", "v", ProtocolVersion, "id", DeviceId, "name", DeviceName,
                "platform", "win32", "role", "host", "port", DataPort));
            try
            {
                _udp.Send(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            }
            catch { }

            // Birden çok ağ arayüzü olan bilgisayarlarda (sanal anahtarlar, VPN, Wi-Fi + kablo) genel
            // yayın yalnızca tek arayüzden çıkar. Her yerel ağ arayüzünden o ağın yayın adresine de gönderilir.
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork || !IsLanAddress(addr.Address) || addr.IPv4Mask == null) continue;
                        byte[] ip = addr.Address.GetAddressBytes(), mask = addr.IPv4Mask.GetAddressBytes();
                        if (ip[0] == 127) continue;
                        var broadcast = new byte[4];
                        for (int i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | ~mask[i]);
                        try
                        {
                            using (var udp = new UdpClient(new IPEndPoint(addr.Address, 0)) { EnableBroadcast = true })
                                udp.Send(payload, payload.Length, new IPEndPoint(new IPAddress(broadcast), DiscoveryPort));
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static List<string> GetLocalIPs()
        {
            var result = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork && IsLanAddress(addr.Address))
                            result.Add(addr.Address.ToString());
                    }
                }
            }
            catch { }
            // Varsayılan ağ geçidi olan arayüz öne gelsin diye 192.168 / 10 adresleri başa alınır
            result.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
            return result;
        }

        private static int Rank(string ip)
        {
            if (ip.StartsWith("192.168.", StringComparison.Ordinal)) return 0;
            if (ip.StartsWith("10.", StringComparison.Ordinal)) return 1;
            if (ip.StartsWith("169.254.", StringComparison.Ordinal)) return 3;
            return 2;
        }

        /// <summary>Yalnızca yerel ağ (özel) IPv4 adresleri kabul edilir.</summary>
        public static bool IsLanAddress(IPAddress address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = address.GetAddressBytes();
            return b[0] == 10 || b[0] == 127
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        // ------------------------------------------------------------------ Bağlantı kabul
        private void AcceptLoop()
        {
            while (_running)
            {
                Socket socket;
                try { socket = _listener.AcceptSocket(); }
                catch { if (!_running) return; continue; }

                // Bağlantı kurulumundaki herhangi bir hata dinleme iş parçacığını (ve uygulamayı) düşürmemeli
                try
                {
                    var remote = socket.RemoteEndPoint as IPEndPoint;
                    string remoteIp = remote != null ? remote.Address.ToString() : "";
                    bool accept = remote != null && IsLanAddress(remote.Address);
                    if (accept)
                    {
                        lock (_sync)
                        {
                            // Tek bir adres bekleyen bağlantı yuvalarının hepsini dolduramasın
                            int sameIp = 0;
                            foreach (Conn pending in _pending) if (pending.RemoteIp == remoteIp) sameIp++;
                            accept = _pending.Count < MaxPending && sameIp < MaxPendingPerIp;
                        }
                    }
                    if (!accept)
                    {
                        socket.Close();
                        continue;
                    }

                    socket.NoDelay = true;
                    socket.ReceiveTimeout = HandshakeTimeoutMs;
                    socket.SendTimeout = 5000;
                    try { socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }

                    var conn = new Conn { Socket = socket, RemoteIp = remoteIp, LastRx = Now, StartedAt = Now };
                    lock (_sync) _pending.Add(conn);
                    StartThread("Gecit.Conn", () => ReadLoop(conn));
                }
                catch
                {
                    try { socket.Close(); } catch { }
                }
            }
        }

        private void ReadLoop(Conn conn)
        {
            var chunk = new byte[65536];
            try
            {
                while (!conn.Closed)
                {
                    int n = conn.Socket.Receive(chunk);
                    if (n <= 0) break;
                    if (conn.Length + n > conn.Buffer.Length)
                    {
                        // Sınır: bir çerçeve + başlık; daha fazlası birikemez
                        if (conn.Length + n > MaxFrame + 4 + 65536) break;
                        Array.Resize(ref conn.Buffer, Math.Max(conn.Buffer.Length * 2, conn.Length + n));
                    }
                    Buffer.BlockCopy(chunk, 0, conn.Buffer, conn.Length, n);
                    conn.Length += n;
                    Drain(conn);
                }
            }
            catch
            {
                // Bozuk/sahte veri, zaman aşımı ya da kopma: bağlantı kapatılır
            }
            Close(conn, "Bağlantı kapandı");
        }

        private static void Consume(Conn conn, int count)
        {
            conn.Length -= count;
            if (conn.Length > 0) Buffer.BlockCopy(conn.Buffer, count, conn.Buffer, 0, conn.Length);
        }

        private void Drain(Conn conn)
        {
            while (!conn.Closed)
            {
                if (!conn.Secure)
                {
                    int idx = Array.IndexOf(conn.Buffer, (byte)'\n', 0, conn.Length);
                    if (idx < 0)
                    {
                        if (conn.Length > MaxHandshakeLine) throw new InvalidOperationException("El sıkışması çok uzun");
                        return;
                    }
                    if (idx > MaxHandshakeLine) throw new InvalidOperationException("El sıkışması çok uzun");
                    string line = Encoding.UTF8.GetString(conn.Buffer, 0, idx).Trim();
                    Consume(conn, idx + 1);
                    if (line.Length == 0) continue;
                    var msg = Json.Parse(line);
                    if (msg == null) throw new InvalidOperationException("Geçersiz mesaj");
                    HandleHandshake(conn, msg);
                }
                else
                {
                    if (conn.Length < 4) return;
                    int len = (conn.Buffer[0] << 24) | (conn.Buffer[1] << 16) | (conn.Buffer[2] << 8) | conn.Buffer[3];
                    if (len < 16 || len > MaxFrame) throw new InvalidOperationException("Geçersiz çerçeve");
                    if (conn.Length < 4 + len) return;
                    byte[] plain = conn.Keys.ClientToHost.Open(Crypto.Nonce(conn.RecvCounter++), conn.Buffer, 4, len);
                    Consume(conn, 4 + len);
                    Interlocked.Exchange(ref conn.LastRx, Now);
                    var msg = Json.Parse(Encoding.UTF8.GetString(plain));
                    if (msg != null) HandleMessage(conn, msg);
                }
            }
        }

        private static void SendLine(Conn conn, string json)
        {
            byte[] data = Encoding.UTF8.GetBytes(json + "\n");
            conn.Socket.Send(data);
        }

        private void Reject(Conn conn, string reason, string code = null)
        {
            conn.State = HsState.Rejected;
            try
            {
                SendLine(conn, code == null
                    ? Json.Obj("t", "auth_err", "reason", reason)
                    : Json.Obj("t", "auth_err", "reason", reason, "code", code));
                Thread.Sleep(100);
            }
            catch { }
            Close(conn, null);
        }

        // ------------------------------------------------------------------ El sıkışması (sunucu)
        private void HandleHandshake(Conn conn, Dictionary<string, object> msg)
        {
            string type = Json.GetString(msg, "t");

            if (conn.State == HsState.AwaitHello && type == "hello")
            {
                double version;
                if (!Json.TryGetNumber(msg, "v", out version) || (int)version != ProtocolVersion)
                {
                    Reject(conn, "Sürüm uyumsuz — iki bilgisayarda da Geçit güncel olmalı.");
                    return;
                }
                string id = Json.GetString(msg, "id");
                if (string.IsNullOrEmpty(id) || id.Length > 64 || id == DeviceId)
                {
                    Reject(conn, "Geçersiz cihaz kimliği");
                    return;
                }
                string nc = Json.GetString(msg, "nc");
                string ephClient = Json.GetString(msg, "eph");
                if (string.IsNullOrEmpty(nc) || nc.Length > 64 || string.IsNullOrEmpty(ephClient))
                {
                    Reject(conn, "Geçersiz istek");
                    return;
                }

                conn.Mode = Json.GetString(msg, "mode") == "pair" ? "pair" : "trusted";
                string platform = Json.GetString(msg, "platform");
                string name = Json.Clean(Json.GetString(msg, "name"));
                conn.Peer = new PeerInfo
                {
                    Id = id,
                    Name = name.Length > 0 ? name : "Uzak Bilgisayar",
                    Platform = platform == "win32" || platform == "darwin" || platform == "linux" ? platform : "darwin",
                    Ip = ((IPEndPoint)conn.Socket.RemoteEndPoint).Address.ToString(),
                };

                byte[] auth;
                string spkClient = "";
                string spkHost = "";
                if (conn.Mode == "pair")
                {
                    long wait = Interlocked.Read(ref _lockUntil) - Now;
                    if (wait > 0)
                    {
                        Reject(conn, "Çok fazla hatalı deneme. " + ((wait + 999) / 1000) + " sn sonra yeni PIN ile tekrar deneyin.");
                        return;
                    }
                    string pin;
                    lock (_sync) pin = Pin;
                    Crypto.SpekeKeyPair speke = Crypto.SpekeGenerate(pin);
                    spkClient = Json.GetString(msg, "spk") ?? "";
                    auth = Crypto.SpekeSecret(speke.Private, spkClient);
                    spkHost = speke.PublicB64;
                }
                else
                {
                    TrustRecord rec;
                    lock (_sync) _trusted.TryGetValue(id, out rec);
                    if (rec == null)
                    {
                        Reject(conn, "Bu cihaz hatırlanmıyor — PIN ile yeniden eşleştirin.", "untrusted");
                        return;
                    }
                    auth = Convert.FromBase64String(rec.Key);
                }

                Crypto.EphemeralKey eph = Crypto.NewEphemeral();
                string nh = Convert.ToBase64String(Crypto.RandomBytes(16));
                conn.Transcript = Crypto.Sha256(Encoding.UTF8.GetBytes(
                    Json.Array("gecit-v2", conn.Mode, id, DeviceId, nc, nh, ephClient, eph.PublicB64, spkClient, spkHost)));
                conn.Keys = Crypto.DeriveKeys(Crypto.Ecdh(eph.Private, ephClient), auth, conn.Transcript);
                conn.State = HsState.AwaitConfirm;

                SendLine(conn, conn.Mode == "pair"
                    ? Json.Obj("t", "hello_ack", "v", ProtocolVersion, "id", DeviceId, "name", DeviceName,
                        "platform", "win32", "nh", nh, "eph", eph.PublicB64, "spk", spkHost)
                    : Json.Obj("t", "hello_ack", "v", ProtocolVersion, "id", DeviceId, "name", DeviceName,
                        "platform", "win32", "nh", nh, "eph", eph.PublicB64));
                return;
            }

            if (conn.State == HsState.AwaitConfirm && type == "confirm")
            {
                byte[] given;
                try { given = Convert.FromBase64String(Json.GetString(msg, "mac") ?? ""); }
                catch { given = null; }
                byte[] expected = Convert.FromBase64String(Crypto.ConfirmMac(conn.Keys, "client", conn.Transcript));

                if (!Crypto.FixedEquals(given, expected))
                {
                    if (conn.Mode == "pair")
                    {
                        RegisterFailedPin(conn.Peer.Name);
                        Reject(conn, "PIN kodu hatalı");
                    }
                    else
                    {
                        Reject(conn, "Kayıtlı anahtar eşleşmiyor — PIN ile yeniden eşleştirin.", "untrusted");
                    }
                    return;
                }

                SendLine(conn, Json.Obj("t", "confirm_ok", "mac", Crypto.ConfirmMac(conn.Keys, "host", conn.Transcript)));
                Promote(conn);

                PeerInfo peer = conn.Peer;
                if (conn.Mode == "pair")
                {
                    // Eşleşme başarılı: cihazı hatırla, PIN'i yenile (tek kullanımlık)
                    string key = Convert.ToBase64String(Crypto.RandomBytes(32));
                    lock (_sync)
                    {
                        _trusted[peer.Id] = new TrustRecord
                        {
                            Name = peer.Name, Platform = peer.Platform, Key = key, AddedAt = UnixMs, LastIp = peer.Ip,
                        };
                    }
                    Persist();
                    SendRaw(Json.Obj("t", "trust", "key", key));
                    RegeneratePin();
                    Post(() => Log?.Invoke(peer.Name + " hatırlanan cihazlara eklendi — bir daha PIN sorulmayacak."));
                }
                else
                {
                    lock (_sync)
                    {
                        TrustRecord rec;
                        if (_trusted.TryGetValue(peer.Id, out rec))
                        {
                            rec.Name = peer.Name;
                            rec.LastIp = peer.Ip;
                        }
                    }
                    Persist();
                }
                Post(() => Connected?.Invoke(peer));
                return;
            }

            throw new InvalidOperationException("Beklenmeyen el sıkışma mesajı");
        }

        private void RegisterFailedPin(string name)
        {
            int count;
            bool locked = false;
            lock (_sync)
            {
                count = ++_failedPins;
                if (_failedPins >= MaxFailedPins)
                {
                    Pin = Crypto.GeneratePin();
                    _failedPins = 0;
                    locked = true;
                }
            }
            if (locked) Interlocked.Exchange(ref _lockUntil, Now + LockoutMs);
            Post(() =>
            {
                Log?.Invoke((string.IsNullOrEmpty(name) ? "Bilinmeyen cihaz" : name) + " hatalı PIN ile bağlanmayı denedi (" + count + "/" + MaxFailedPins + ").");
                if (locked) Log?.Invoke("Çok fazla hatalı deneme: PIN yenilendi, eşleşme 60 sn kilitlendi.");
                StateChanged?.Invoke();
            });
        }

        /// <summary>El sıkışması tamamlanan bağlantıyı etkin bağlantı yapar.</summary>
        private void Promote(Conn conn)
        {
            Conn old;
            lock (_sync)
            {
                _pending.Remove(conn);
                old = _active;
                conn.Secure = true;
                conn.State = HsState.Done;
                conn.LastRx = Now;
                _active = conn;
                _peer = conn.Peer;
                LatencyMs = -1;
            }
            conn.Socket.ReceiveTimeout = 0;
            if (old != null && old != conn)
            {
                Close(old, null);
                // Eski oturum için de "koptu" bildirilir (çağıran ardından Connected gönderir):
                // dinleyiciler yakalamayı bırakıp durumu temizler
                Post(() => Disconnected?.Invoke("Yeni bağlantı eskisinin yerini aldı"));
            }
        }

        // ------------------------------------------------------------------ Şifreli mesajlar
        private void HandleMessage(Conn conn, Dictionary<string, object> msg)
        {
            lock (_sync) if (conn != _active) return;

            string type = Json.GetString(msg, "t");
            double ts;
            if (type == "ping")
            {
                if (Json.TryGetNumber(msg, "ts", out ts)) SendRaw("{\"t\":\"pong\",\"ts\":" + Json.Num(ts) + "}");
                return;
            }
            if (type == "pong")
            {
                if (Json.TryGetNumber(msg, "ts", out ts))
                {
                    LatencyMs = (int)Math.Max(1, Math.Round((UnixMs - ts) / 2));
                    Post(() => StateChanged?.Invoke());
                }
                return;
            }
            Post(() => Message?.Invoke(msg));
        }

        private void PingTick()
        {
            if (!_running) return;
            Conn active;
            Conn[] stale = null;
            lock (_sync)
            {
                active = _active;
                // El sıkışmasını 10 sn içinde bitirmeyen bağlantıları düşür
                foreach (var pending in _pending)
                {
                    if (Now - pending.StartedAt > HandshakeTimeoutMs)
                    {
                        stale = new Conn[_pending.Count];
                        _pending.CopyTo(stale);
                        break;
                    }
                }
            }
            if (stale != null)
                foreach (var pending in stale)
                    if (Now - pending.StartedAt > HandshakeTimeoutMs) Close(pending, null);

            if (active == null) return;
            // Karşı taraf yanıt vermiyorsa (uyku, ağ kopması) bağlantıyı bırak ki klavye/fare takılı kalmasın
            if (Now - Interlocked.Read(ref active.LastRx) > PeerTimeoutMs)
            {
                Close(active, "Karşı taraf yanıt vermiyor");
                return;
            }
            SendRaw("{\"t\":\"ping\",\"ts\":" + UnixMs.ToString(CultureInfo.InvariantCulture) + "}");
        }

        /// <summary>Hazır JSON metnini şifreli kanaldan gönderir. Her iş parçacığından çağrılabilir, beklemez.</summary>
        public bool SendRaw(string json)
        {
            Conn target;
            lock (_sync) target = _active;
            if (target == null) return false;
            try { _outbox.Add(new KeyValuePair<Conn, string>(target, json)); return true; }
            catch { return false; }
        }

        private void SendLoop()
        {
            try
            {
                foreach (KeyValuePair<Conn, string> item in _outbox.GetConsumingEnumerable())
                {
                    Conn conn = item.Key;
                    string json = item.Value;
                    bool current;
                    lock (_sync) current = conn == _active;
                    if (!current || conn.Closed) continue;
                    try
                    {
                        byte[] body = conn.Keys.HostToClient.Seal(Crypto.Nonce(conn.SendCounter++), Encoding.UTF8.GetBytes(json));
                        var frame = new byte[4 + body.Length];
                        frame[0] = (byte)(body.Length >> 24);
                        frame[1] = (byte)(body.Length >> 16);
                        frame[2] = (byte)(body.Length >> 8);
                        frame[3] = (byte)body.Length;
                        Buffer.BlockCopy(body, 0, frame, 4, body.Length);
                        conn.Socket.Send(frame);
                    }
                    catch
                    {
                        Close(conn, "Gönderim hatası");
                    }
                }
            }
            catch { }
        }

        private void Close(Conn conn, string reason)
        {
            bool wasActive = false;
            lock (_sync)
            {
                if (conn.Closed) return;
                conn.Closed = true;
                _pending.Remove(conn);
                if (_active == conn)
                {
                    _active = null;
                    _peer = null;
                    LatencyMs = -1;
                    wasActive = true;
                }
            }
            try { conn.Socket.Close(); } catch { }
            if (wasActive) Post(() => Disconnected?.Invoke(reason ?? "Bağlantı kapandı"));
        }
    }
}
