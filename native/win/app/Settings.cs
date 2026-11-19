// Kalıcı ayarlar ve güvenilen cihaz deposu (%LOCALAPPDATA%\Gecit).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Gecit
{
    internal sealed class Settings
    {
        public bool BridgeEnabled = true;
        public bool SwapCtrlCmd = true;
        public bool ClipboardSync = true;
        public bool LaunchAtLogin = true;
        public bool CornerGuard = true;     // ekran köşelerinde geçişi kapat (Başlat, pencere kapatma düğmesi vb.)
        public bool SkipFullscreen = true;  // tam ekran uygulama öndeyken geçme
        public bool ImageClipboard = true;  // panodaki görselleri de eşitle
        public bool InstallPrompted;        // "kurulsun mu?" sorusu bir kez sorulur
        public double MouseSensitivity = 1.0;
        public int EdgeDelayMs = 0;
        // Uzak ekranın konumu: hangi kenarda ve o kenar boyunca ne kadar kaydırılmış
        // (Offset, bu ekranın kenar uzunluğu cinsinden; 0 = üst/sol hizalı)
        public string Edge = "right";
        public double Offset = 0.0;
        public int RemoteW = 1440;
        public int RemoteH = 900;

        public static readonly string[] Edges = { "right", "left", "top", "bottom" };

        public static string Folder
        {
            get
            {
                // GECIT_DATA_DIR: yalnızca geliştirme/sınama için ayrı veri klasörü
                string dir = Environment.GetEnvironmentVariable("GECIT_DATA_DIR");
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gecit");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                var obj = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                if (obj == null) return s;
                object v;
                if (obj.TryGetValue("bridgeEnabled", out v) && v is bool) s.BridgeEnabled = (bool)v;
                if (obj.TryGetValue("swapCtrlCmd", out v) && v is bool) s.SwapCtrlCmd = (bool)v;
                if (obj.TryGetValue("clipboardSync", out v) && v is bool) s.ClipboardSync = (bool)v;
                if (obj.TryGetValue("launchAtLogin", out v) && v is bool) s.LaunchAtLogin = (bool)v;
                if (obj.TryGetValue("cornerGuard", out v) && v is bool) s.CornerGuard = (bool)v;
                if (obj.TryGetValue("skipFullscreen", out v) && v is bool) s.SkipFullscreen = (bool)v;
                if (obj.TryGetValue("imageClipboard", out v) && v is bool) s.ImageClipboard = (bool)v;
                if (obj.TryGetValue("installPrompted", out v) && v is bool) s.InstallPrompted = (bool)v;
                double d;
                if (Json.TryGetNumber(obj, "mouseSensitivity", out d)) s.MouseSensitivity = Math.Max(0.4, Math.Min(2.5, d));
                if (Json.TryGetNumber(obj, "edgeDelayMs", out d)) s.EdgeDelayMs = (int)Math.Max(0, Math.Min(400, d));
                string edge = Json.GetString(obj, "edge");
                if (Array.IndexOf(Edges, edge) >= 0) s.Edge = edge;
                if (Json.TryGetNumber(obj, "offset", out d)) s.Offset = Math.Max(-10, Math.Min(10, d));
                if (Json.TryGetNumber(obj, "remoteW", out d) && d >= 200 && d <= 20000) s.RemoteW = (int)d;
                if (Json.TryGetNumber(obj, "remoteH", out d) && d >= 200 && d <= 20000) s.RemoteH = (int)d;
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(FilePath, Json.Obj(
                    "bridgeEnabled", BridgeEnabled, "swapCtrlCmd", SwapCtrlCmd, "clipboardSync", ClipboardSync,
                    "launchAtLogin", LaunchAtLogin, "cornerGuard", CornerGuard, "skipFullscreen", SkipFullscreen,
                    "imageClipboard", ImageClipboard, "installPrompted", InstallPrompted,
                    "mouseSensitivity", MouseSensitivity, "edgeDelayMs", EdgeDelayMs,
                    "edge", Edge, "offset", Offset, "remoteW", RemoteW, "remoteH", RemoteH), new UTF8Encoding(false));
            }
            catch { }
        }

        // ------------------------------------------------------------------ Açılışta başlat
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "Gecit";

        public static void ApplyLaunchAtLogin(bool enabled, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    if (enabled) key.SetValue(RunName, "\"" + exePath + "\" --hidden");
                    else key.DeleteValue(RunName, false);
                }
            }
            catch { }
        }
    }

    /// <summary>Cihaz kimliği ve hatırlama anahtarları Windows DPAPI ile (yalnızca bu kullanıcı açabilir) şifrelenir.</summary>
    internal sealed class DpapiTrustStore : ITrustStore
    {
        private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("gecit-trust-v1");
        private static string FilePath => Path.Combine(Settings.Folder, "trust.bin");

        public void Load(out string deviceId, Dictionary<string, TrustRecord> trusted)
        {
            deviceId = null;
            if (!File.Exists(FilePath)) return;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            var obj = Json.Parse(Encoding.UTF8.GetString(plain));
            if (obj == null) return;
            deviceId = Json.GetString(obj, "deviceId");
            var list = Json.GetObject(obj, "trusted");
            if (list == null) return;
            foreach (var pair in list)
            {
                var rec = pair.Value as Dictionary<string, object>;
                string key = Json.GetString(rec, "key");
                if (rec == null || string.IsNullOrEmpty(key) || pair.Key.Length > 64) continue;
                double addedAt;
                Json.TryGetNumber(rec, "addedAt", out addedAt);
                trusted[pair.Key] = new TrustRecord
                {
                    Name = Json.Clean(Json.GetString(rec, "name")),
                    Platform = Json.GetString(rec, "platform") ?? "darwin",
                    Key = key,
                    AddedAt = (long)addedAt,
                    LastIp = Json.GetString(rec, "lastIp") ?? "",
                };
            }
        }

        public void Save(string deviceId, Dictionary<string, TrustRecord> trusted)
        {
            var sb = new StringBuilder("{");
            bool first = true;
            foreach (var pair in trusted)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Json.Str(pair.Key)).Append(':').Append(Json.Obj(
                    "name", pair.Value.Name ?? "", "platform", pair.Value.Platform ?? "", "key", pair.Value.Key,
                    "addedAt", pair.Value.AddedAt, "lastIp", pair.Value.LastIp ?? ""));
            }
            sb.Append('}');
            string json = Json.Obj("deviceId", deviceId, "trusted", new Json.Raw(sb.ToString()));
            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(FilePath, cipher);
        }
    }
}
