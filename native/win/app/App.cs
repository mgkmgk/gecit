// Uygulama denetçisi: ağ, kancalar, ayarlar, pano ve tepsi simgesini birbirine bağlar
// (Electron sürümündeki src/main.js'in karşılığı). Yalnızca SUNUCU rolünde çalışır.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Gecit
{
    internal sealed class App : IDisposable
    {
        public readonly ApplicationContext Context = new ApplicationContext();
        public readonly Settings S;
        public readonly Network Net;
        public bool IsDisposed { get; private set; }

        public int LocalW = 1920, LocalH = 1080;
        public bool RemoteIsIso;
        public string LastLog = "Geçit başlatıldı — aynı ağdaki cihazlar bekleniyor...";
        public string HookError;
        public bool RemoteActive => _remoteActive;

        private readonly SynchronizationContext _ui;
        private readonly InputHook _hook;
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _launchItem;
        private readonly ToolStripMenuItem _bridgeItem;
        // Karşıya "basılı" olarak gönderilmiş macOS tuş kodları: kontrol geri alınırken bırakılır
        private readonly HashSet<int> _heldKeys = new HashSet<int>();
        private readonly HashSet<string> _heldButtons = new HashSet<string>(); // aynı kilit: _heldKeys
        private readonly ClipboardSync _clip;
        private readonly Icon _icon;
        private MainForm _form;
        private volatile bool _remoteActive;
        private bool _quitting;
        private readonly bool _testMode;
        // GECIT_DEBUG=1: gelen mesaj türleri günlük dosyasına yazılır (içerik yazılmaz)
        private readonly bool _debug = Environment.GetEnvironmentVariable("GECIT_DEBUG") == "1";

        public App(bool startHidden)
        {
            if (SynchronizationContext.Current == null)
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            _ui = SynchronizationContext.Current;

            S = Settings.Load();
            RefreshLocalScreen();
            // Her açılışta kaydı tazele (sınama ortamında açılış kaydına dokunulmaz)
            _testMode = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GECIT_DATA_DIR"));
            if (!_testMode) Settings.ApplyLaunchAtLogin(S.LaunchAtLogin, Application.ExecutablePath);

            try { _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { _icon = SystemIcons.Application; }

            // --- Ağ
            // GECIT_PORT: yalnızca geliştirme/sınama için farklı port (keşif portu = port − 1)
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("GECIT_PORT"), out port) || port < 1024 || port > 65535)
                port = Network.DefaultDataPort;
            Net = new Network(_ui, new DpapiTrustStore(), port, port - 1);
            Net.Log += Log;
            Net.StateChanged += Refresh;
            Net.Connected += OnConnected;
            Net.Disconnected += OnDisconnected;
            Net.Message += OnMessage;

            // --- Kancalar (olaylar kanca iş parçacığında gelir)
            _hook = new InputHook();
            _hook.EdgeHit += OnEdgeHit;
            _hook.MouseMoved += OnMouseMoved;
            _hook.MouseButton += OnMouseButton;
            _hook.Wheel += OnWheel;
            _hook.Key += OnKey;
            _hook.Escape += OnEscape;
            _hook.ReturnHotkey += OnReturnHotkey;

            // --- Tepsi simgesi
            var menu = new ContextMenuStrip();
            menu.Items.Add("Geçit Penceresini Aç", null, (s, e) => ShowWindow());
            menu.Items.Add("Kontrolü Bu Ekrana Geri Al", null, (s, e) => ForceLocal());
            menu.Items.Add(new ToolStripSeparator());
            _bridgeItem = new ToolStripMenuItem("Geçit Açık") { Checked = S.BridgeEnabled };
            _bridgeItem.Click += (s, e) => SetBridgeEnabled(!S.BridgeEnabled);
            menu.Items.Add(_bridgeItem);
            _launchItem = new ToolStripMenuItem("Bilgisayar Açılınca Başlat") { Checked = S.LaunchAtLogin };
            _launchItem.Click += (s, e) => SetLaunchAtLogin(!S.LaunchAtLogin);
            menu.Items.Add(_launchItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (s, e) => Quit());

            _tray = new NotifyIcon { Icon = _icon, ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            UpdateTray();

            // --- Pano (metin + görsel)
            _clip = new ClipboardSync(Net, S, Log);

            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            // --- Başlat
            if (!_hook.Start())
            {
                HookError = _hook.LastError ?? "Fare/klavye kancası kurulamadı.";
                Log(HookError);
            }
            try
            {
                Net.Start();
            }
            catch (Exception ex)
            {
                Log("Sunucu başlatılamadı (port " + Net.DataPort + " kullanımda olabilir — Geçit'in başka bir sürümü açık mı?): " + ex.Message);
            }
            SyncHook();
            Refresh();

            if (!startHidden) ShowWindow();
        }

        // ------------------------------------------------------------------ Pencere / tepsi
        public Icon AppIcon => _icon;

        public void ShowWindow()
        {
            if (IsDisposed) return;
            if (_form == null || _form.IsDisposed)
            {
                _form = new MainForm(this);
                _form.FormClosing += (s, e) =>
                {
                    // Kapatınca çıkmaz: tepsi simgesi olarak çalışmaya devam eder
                    if (_quitting || e.CloseReason != CloseReason.UserClosing) return;
                    e.Cancel = true;
                    _form.Hide();
                };
            }
            _form.Show();
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Activate();
        }

        public void Quit()
        {
            _quitting = true;
            _tray.Visible = false;
            Context.ExitThread();
        }

        private void UpdateTray()
        {
            PeerInfo peer = Net?.Peer;
            string text = peer != null
                ? "Geçit — Bağlı: " + peer.Name + (_remoteActive ? " (Uzak Ekran)" : " (Bu Ekran)")
                : "Geçit — Bağlantı bekleniyor";
            _tray.Text = text.Length > 63 ? text.Substring(0, 63) : text; // Windows sınırı
        }

        public void Refresh()
        {
            UpdateTray();
            if (_testMode)
            {
                // Yalnızca sınama ortamı (GECIT_DATA_DIR): otomatik sınamalar PIN'i buradan okur
                try { System.IO.File.WriteAllText(System.IO.Path.Combine(Settings.Folder, "pin.txt"), Net.Pin ?? ""); } catch { }
            }
            if (_form != null && !_form.IsDisposed && _form.Visible) _form.Invalidate();
        }

        private void PostRefresh()
        {
            _ui.Post(_ => Refresh(), null);
        }

        public void Log(string message)
        {
            LastLog = "[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + message;
            WriteLogFile(message);
            Refresh();
        }

        // Günlük dosyası: sorun giderme için son olaylar (%LOCALAPPDATA%\Gecit\gecit.log).
        // Pano içeriği ya da tuşlar asla yazılmaz; yalnızca olay açıklamaları.
        private void WriteLogFile(string message)
        {
            try
            {
                string path = System.IO.Path.Combine(Settings.Folder, "gecit.log");
                var info = new System.IO.FileInfo(path);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    string old = path + ".1";
                    if (System.IO.File.Exists(old)) System.IO.File.Delete(old);
                    System.IO.File.Move(path, old);
                }
                System.IO.File.AppendAllText(path,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        // ------------------------------------------------------------------ Ekran yerleşimi
        private void RefreshLocalScreen()
        {
            try
            {
                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                LocalW = bounds.Width;
                LocalH = bounds.Height;
            }
            catch { }
        }

        private void OnDisplayChanged(object sender, EventArgs e)
        {
            _ui.Post(_ =>
            {
                RefreshLocalScreen();
                S.Offset = ClampOffset(S.Edge, S.Offset);
                SendScreenInfo();
                SyncHook();
                Refresh();
            }, null);
        }

        // Ekran kilitlenince ya da bilgisayar uykuya geçerken kontrol karşıda kalmasın
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect)
                _ui.Post(_ => { if (_remoteActive) ForceLocal(); }, null);
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
                _ui.Post(_ => { if (_remoteActive) ForceLocal(); }, null);
        }

        public static bool IsVertical(string edge) => edge == "left" || edge == "right";

        private static string Opposite(string edge)
        {
            switch (edge)
            {
                case "right": return "left";
                case "left": return "right";
                case "top": return "bottom";
                default: return "top";
            }
        }

        private void EdgeLengths(string edge, out double local, out double remote)
        {
            bool vertical = IsVertical(edge);
            local = Math.Max(1, vertical ? LocalH : LocalW);
            remote = Math.Max(1, vertical ? S.RemoteH : S.RemoteW);
        }

        /// <summary>İki ekranın en az bir miktar üst üste gelmesini sağlar (aksi halde geçiş yapılamaz).</summary>
        public double ClampOffset(string edge, double offset)
        {
            double L, R;
            EdgeLengths(edge, out L, out R);
            double minOverlap = 0.15 * Math.Min(L, R);
            return Math.Max(-(R - minOverlap) / L, Math.Min((L - minOverlap) / L, offset));
        }

        private double LocalToRemote(double ratio)
        {
            double L, R;
            EdgeLengths(S.Edge, out L, out R);
            return Math.Max(0, Math.Min(1, (ratio * L - S.Offset * L) / R));
        }

        private double RemoteToLocal(double ratio)
        {
            double L, R;
            EdgeLengths(S.Edge, out L, out R);
            return Math.Max(0.02, Math.Min(0.98, (S.Offset * L + ratio * R) / L));
        }

        /// <summary>Kanca ayarı: geçiş, iki ekranın üst üste geldiği aralıkta ve bağlıyken açıktır.</summary>
        private void SyncHook()
        {
            double L, R;
            EdgeLengths(S.Edge, out L, out R);
            double start = S.Offset * L;
            double a = Math.Max(0, start), b = Math.Min(L, start + R);
            double min = 0, max = 1;
            if (b > a) { min = a / L; max = b / L; }
            if (S.CornerGuard)
            {
                // Köşe koruması: ekranın köşelerine yakın kısımda geçiş yapılmaz
                const double corner = 0.03;
                min = Math.Max(min, corner);
                max = Math.Min(max, 1 - corner);
            }
            _hook.SkipFullscreen = S.SkipFullscreen;
            _hook.HotkeysEnabled = S.Hotkeys;
            _hook.Configure(S.Edge, Net.IsConnected && S.BridgeEnabled, S.EdgeDelayMs, min, max);
        }

        private void SendScreenInfo()
        {
            if (!Net.IsConnected) return;
            // caps: desteklenen protokol ekleri ("blob" = görsel pano, "file" = dosya panosu)
            Net.SendRaw(Json.Obj("t", "info", "screen", new Json.Raw(Json.Obj("w", LocalW, "h", LocalH)),
                "kb", "ansi", "caps", new Json.Raw("[\"blob\",\"file\"]")));
            SendLayout();
        }

        private void SendLayout()
        {
            Net.SendRaw(Json.Obj("t", "layout", "edge", S.Edge, "offset", S.Offset));
        }

        // ------------------------------------------------------------------ Arayüz eylemleri
        public void SetLayout(string edge, double offset)
        {
            if (Array.IndexOf(Settings.Edges, edge) < 0) return;
            S.Edge = edge;
            S.Offset = ClampOffset(edge, offset);
            S.Save();
            SyncHook();
            if (Net.IsConnected) SendLayout();
            Refresh();
        }

        public void SetBridgeEnabled(bool value) { S.BridgeEnabled = value; _bridgeItem.Checked = value; AfterSettingChange(); }
        public void SetHotkeys(bool value) { S.Hotkeys = value; AfterSettingChange(); }
        public void SetSwapCtrlCmd(bool value) { S.SwapCtrlCmd = value; AfterSettingChange(); }
        public void SetClipboardSync(bool value) { S.ClipboardSync = value; AfterSettingChange(); }
        public void SetCornerGuard(bool value) { S.CornerGuard = value; AfterSettingChange(); }
        public void SetSkipFullscreen(bool value) { S.SkipFullscreen = value; AfterSettingChange(); }
        public void SetImageClipboard(bool value) { S.ImageClipboard = value; AfterSettingChange(); }
        public void SetMouseSensitivity(double value) { S.MouseSensitivity = Math.Max(0.4, Math.Min(2.5, value)); AfterSettingChange(); }
        public void SetEdgeDelay(int value) { S.EdgeDelayMs = Math.Max(0, Math.Min(400, value)); AfterSettingChange(); }

        public void SetLaunchAtLogin(bool value)
        {
            S.LaunchAtLogin = value;
            if (!_testMode) Settings.ApplyLaunchAtLogin(value, Application.ExecutablePath);
            _launchItem.Checked = value;
            Log(value ? "Geçit bilgisayar açılınca otomatik başlayacak." : "Açılışta otomatik başlatma kapatıldı.");
            AfterSettingChange();
        }

        private void AfterSettingChange()
        {
            S.Save();
            SyncHook();
            Refresh();
        }

        public void RegeneratePin()
        {
            Net.RegeneratePin();
            Log("Yeni eşleştirme PIN kodu oluşturuldu.");
        }

        public void Disconnect()
        {
            _hook.SetCapture(false);
            _remoteActive = false;
            Net.Disconnect();
        }

        public void ForgetDevice(string id) => Net.ForgetDevice(id);

        /// <summary>Karşıda basılı kalan tuşları bırakır (Cmd/Shift vb. takılı kalmasın).</summary>
        private void ReleaseHeldKeys()
        {
            int[] held;
            string[] buttons;
            lock (_heldKeys)
            {
                held = new int[_heldKeys.Count];
                _heldKeys.CopyTo(held);
                _heldKeys.Clear();
                buttons = new string[_heldButtons.Count];
                _heldButtons.CopyTo(buttons);
                _heldButtons.Clear();
            }
            // Fare düğmeleri de bırakılır: aksi halde karşıda sürükleme takılı kalır
            foreach (string button in buttons) Net.SendRaw("{\"t\":\"mb\",\"b\":\"" + button + "\",\"d\":0}");
            foreach (int key in held) Net.SendRaw(Json.Obj("t", "kb", "k", key, "d", 0));
        }

        private void ClearHeld()
        {
            lock (_heldKeys)
            {
                _heldKeys.Clear();
                _heldButtons.Clear();
            }
        }

        public void ForceLocal()
        {
            _remoteActive = false;
            _hook.SetCapture(false);
            ReleaseHeldKeys();
            Net.SendRaw("{\"t\":\"leave\"}");
            Log("Kontrol bu bilgisayara geri alındı.");
        }

        // ------------------------------------------------------------------ Ağ olayları (arayüz iş parçacığı)
        private void OnConnected(PeerInfo peer)
        {
            // Yeni oturum her zaman temiz başlar. Eski oturum yarı açıkken istemci yeniden bağlanırsa
            // (ör. uyku sonrası) yakalama açık kalıp fare ve klavyeyi kilitlememeli.
            _hook.SetCapture(false);
            _remoteActive = false;
            ClearHeld();
            _clip.OnDisconnected();
            Log(peer.Name + " (" + (peer.Platform == "darwin" ? "macOS" : "Windows") + ") ile şifreli geçit açıldı!");
            SendScreenInfo();
            SyncHook();
            Refresh();
        }

        private void OnDisconnected(string reason)
        {
            _hook.SetCapture(false);
            _remoteActive = false;
            ClearHeld();
            _clip.OnDisconnected();
            Log("Bağlantı kesildi" + (string.IsNullOrEmpty(reason) ? "" : ": " + reason) + ".");
            SyncHook();
            Refresh();
        }

        // Ağdan gelen her alan doğrulanır
        private void OnMessage(Dictionary<string, object> msg)
        {
            if (_debug)
            {
                string type = Json.GetString(msg, "t");
                if (type != "blob_chunk") WriteLogFile("[hata ayıklama] gelen mesaj: " + type);
            }
            if (_clip.HandleMessage(msg)) return; // clip, blob_*

            switch (Json.GetString(msg, "t"))
            {
                case "info":
                {
                    RemoteIsIso = Json.GetString(msg, "kb") == "iso";
                    object caps;
                    msg.TryGetValue("caps", out caps);
                    var list = caps as object[];
                    _clip.PeerSupportsBlob = list != null && Array.IndexOf(list, "blob") >= 0;
                    _clip.PeerSupportsFile = list != null && Array.IndexOf(list, "file") >= 0;
                    var screen = Json.GetObject(msg, "screen");
                    double w, h;
                    if (Json.TryGetNumber(screen, "w", out w) && Json.TryGetNumber(screen, "h", out h)
                        && w >= 200 && h >= 200 && w <= 20000 && h <= 20000)
                    {
                        S.RemoteW = (int)Math.Round(w);
                        S.RemoteH = (int)Math.Round(h);
                        S.Offset = ClampOffset(S.Edge, S.Offset);
                        S.Save();
                        SyncHook();
                        SendLayout();
                    }
                    Refresh();
                    break;
                }
                case "return":
                {
                    double ratio;
                    if (!Json.TryGetNumber(msg, "ratio", out ratio)) ratio = 0.5;
                    _remoteActive = false;
                    ReleaseHeldKeys();
                    _hook.Warp(S.Edge, RemoteToLocal(Math.Max(0, Math.Min(1, ratio))));
                    Refresh();
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ Kanca olayları (kanca iş parçacığı — hızlı dönmeli)
        private static string I(int value) => value.ToString(CultureInfo.InvariantCulture);

        private void OnEdgeHit(string edge, double ratio)
        {
            if (!Net.IsConnected)
            {
                _hook.SetCapture(false);
                return;
            }
            _remoteActive = true;
            Net.SendRaw(Json.Obj("t", "enter", "edge", Opposite(edge), "ratio", LocalToRemote(ratio)));
            PostRefresh();
        }

        private void OnMouseMoved(int dx, int dy)
        {
            if (!_remoteActive) return;
            int sdx = (int)Math.Round(dx * S.MouseSensitivity), sdy = (int)Math.Round(dy * S.MouseSensitivity);
            if (sdx == 0 && sdy == 0) return;
            Net.SendRaw("{\"t\":\"mm\",\"dx\":" + I(sdx) + ",\"dy\":" + I(sdy) + "}");
        }

        private void OnMouseButton(string button, bool down)
        {
            if (!_remoteActive || (button != "left" && button != "right" && button != "middle")) return;
            lock (_heldKeys)
            {
                if (down) _heldButtons.Add(button);
                else _heldButtons.Remove(button);
            }
            Net.SendRaw("{\"t\":\"mb\",\"b\":\"" + button + "\",\"d\":" + (down ? "1" : "0") + "}");
        }

        private void OnWheel(int dx, int dy)
        {
            if (!_remoteActive) return;
            Net.SendRaw("{\"t\":\"mw\",\"dx\":" + I(dx) + ",\"dy\":" + I(dy) + "}");
        }

        private void OnKey(int vk, uint scan, bool down, bool extended, string text)
        {
            if (!_remoteActive) return;
            int mac = KeyMap.ToMac(vk, scan, extended, S.SwapCtrlCmd, RemoteIsIso);
            if (mac < 0) return;
            lock (_heldKeys)
            {
                if (down) _heldKeys.Add(mac);
                else _heldKeys.Remove(mac);
            }
            // c: Windows klavye düzeninin bu tuş için ürettiği karakter — Mac'te aynen yazılır
            Net.SendRaw(down && text.Length > 0
                ? Json.Obj("t", "kb", "k", mac, "d", 1, "c", text)
                : Json.Obj("t", "kb", "k", mac, "d", down ? 1 : 0));
        }

        private void OnReturnHotkey()
        {
            _remoteActive = false;
            ReleaseHeldKeys();
            Net.SendRaw("{\"t\":\"leave\"}");
            _hook.Warp(S.Edge, 0.5);
            PostRefresh();
        }

        private void OnEscape()
        {
            _remoteActive = false;
            ReleaseHeldKeys();
            Net.SendRaw("{\"t\":\"leave\"}");
            _ui.Post(_ => Log("Acil kurtarma (Ctrl+Alt+Esc) kullanıldı — kontrol geri alındı."), null);
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            // Çıkarken kontrol karşıdaysa: basılı tuş/düğmeleri bırak ve "leave" gönder,
            // sonra gönderim kuyruğunun boşalması için kısa süre bekle
            try
            {
                if (_remoteActive && Net.IsConnected)
                {
                    _remoteActive = false;
                    _hook.SetCapture(false);
                    ReleaseHeldKeys();
                    Net.SendRaw("{\"t\":\"leave\"}");
                    for (int i = 0; i < 30 && Net.PendingSends > 0; i++) Thread.Sleep(10);
                    Thread.Sleep(30);
                }
            }
            catch { }
            try { _clip.Dispose(); } catch { }
            try { _hook.Dispose(); } catch { }
            try { Net.Dispose(); } catch { }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            try { _form?.Dispose(); } catch { }
        }
    }
}
