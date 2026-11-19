// Kendi kurulum / kaldırma programımız. Harici kurulum aracı kullanılmaz: uygulama kendini kurar.
//  - GecitKurulum.exe (adı "Kurulum" içeren kopya) çalıştırılınca kurulum başlar.
//  - Kurulum kullanıcıya özeldir (%LOCALAPPDATA%\Programs\Gecit): yönetici yetkisi gerekmez.
//  - Başlat menüsüne kısayol ve "Uygulamalar" listesine kaldırma kaydı eklenir.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Gecit
{
    internal static class Installer
    {
        public const string QuitEventName = "Local\\Gecit.Native.Quit";
        private const string MutexName = "Local\\Gecit.Native.SingleInstance";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Gecit";
        private const string Title = "Geçit Kurulumu";

        public static string InstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Gecit");

        public static string InstalledExe => Path.Combine(InstallDir, "Gecit.exe");

        private static string ShortcutPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Geçit.lnk");

        /// <summary>Bu dosya bir kurulum paketi olarak mı çalıştırıldı (adı "Kurulum" içeriyor)?</summary>
        public static bool IsSetupFile =>
            Path.GetFileNameWithoutExtension(Application.ExecutablePath).IndexOf("Kurulum", StringComparison.OrdinalIgnoreCase) >= 0;

        // ------------------------------------------------------------------ Kurulum
        public static int RunInstall(bool silent, bool launch = true)
        {
            if (!silent)
            {
                DialogResult answer = MessageBox.Show(
                    "Geçit bu bilgisayara kurulacak.\n\n" +
                    "• Konum: " + InstallDir + "\n" +
                    "• Yönetici yetkisi gerekmez; yalnızca bu kullanıcı için kurulur.\n" +
                    "• Başlat menüsüne kısayol eklenir ve bilgisayar açılınca arka planda başlar.\n\n" +
                    "Kurulsun mu?",
                    Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer != DialogResult.OK) return 1;
            }

            try
            {
                Install();
            }
            catch (Exception ex)
            {
                if (!silent) MessageBox.Show("Kurulum tamamlanamadı:\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }

            if (!silent)
            {
                MessageBox.Show(
                    "Geçit kuruldu ve şimdi başlatılacak.\n\n" +
                    "Windows Güvenlik Duvarı izin sorarsa yalnızca \"Özel ağlar\"ı işaretleyin.\n" +
                    "Kaldırmak için: Ayarlar → Uygulamalar → Geçit.",
                    Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            if (launch)
            {
                try { Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true }); } catch { }
            }
            return 0;
        }

        private static void Install()
        {
            QuitRunningInstance();
            Directory.CreateDirectory(InstallDir);

            string source = Application.ExecutablePath;
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase))
                CopyWithRetry(source, InstalledExe);

            CreateShortcut(ShortcutPath, InstalledExe);

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "Geçit");
                key.SetValue("DisplayVersion", Application.ProductVersion);
                key.SetValue("Publisher", "Geçit");
                key.SetValue("InstallLocation", InstallDir);
                key.SetValue("DisplayIcon", InstalledExe);
                key.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + InstalledExe + "\" --uninstall --silent");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }

            // Açılışta başlatma kaydı kurulu kopyayı göstersin (kullanıcı kapatmışsa dokunma)
            Settings settings = Settings.Load();
            Settings.ApplyLaunchAtLogin(settings.LaunchAtLogin, InstalledExe);
        }

        // ------------------------------------------------------------------ Kaldırma
        public static int RunUninstall(bool silent)
        {
            bool removeData = false;
            if (!silent)
            {
                if (MessageBox.Show("Geçit bu bilgisayardan kaldırılsın mı?", "Geçit'i Kaldır",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                removeData = MessageBox.Show(
                    "Ayarlar ve hatırlanan cihazlar da silinsin mi?\n\n\"Hayır\" derseniz yeniden kurduğunuzda eşleşmeler korunur.",
                    "Geçit'i Kaldır", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }

            QuitRunningInstance();
            Settings.ApplyLaunchAtLogin(false, InstalledExe);
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); } catch { }
            if (removeData)
            {
                try { Directory.Delete(Settings.Folder, true); } catch { }
            }

            // Çalışan dosya kendini silemez: kısa bir beklemeden sonra klasörü silen gizli bir komut bırakılır
            try
            {
                if (Directory.Exists(InstallDir))
                {
                    // Klasör yolu komut satırına gömülmez, ortam değişkeniyle verilir: yoldaki özel
                    // karakterler (%, & ...) komutu değiştiremez. Dosya kilidi kalkana kadar birkaç kez denenir.
                    var info = new ProcessStartInfo("cmd.exe",
                        "/c for /l %i in (1,1,6) do (ping 127.0.0.1 -n 2 >nul & rmdir /s /q \"%GECIT_RM_DIR%\" 2>nul & if not exist \"%GECIT_RM_DIR%\" exit)")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = Path.GetTempPath(),
                    };
                    info.EnvironmentVariables["GECIT_RM_DIR"] = InstallDir;
                    Process.Start(info);
                }
            }
            catch { }

            if (!silent) MessageBox.Show("Geçit kaldırıldı.", "Geçit'i Kaldır", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        // ------------------------------------------------------------------ Yardımcılar
        /// <summary>Çalışan Geçit'e kapanmasını söyler ve kapanmasını bekler (en çok ~6 sn).</summary>
        private static void QuitRunningInstance()
        {
            try
            {
                using (var quit = EventWaitHandle.OpenExisting(QuitEventName)) quit.Set();
            }
            catch { return; } // çalışan kopya yok

            for (int i = 0; i < 60; i++)
            {
                Mutex existing;
                if (!Mutex.TryOpenExisting(MutexName, out existing)) return;
                existing.Dispose();
                Thread.Sleep(100);
            }
        }

        private static void CopyWithRetry(string source, string target)
        {
            Exception last = null;
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    File.Copy(source, target, true);
                    return;
                }
                catch (IOException ex) { last = ex; Thread.Sleep(150); }
                catch (UnauthorizedAccessException ex) { last = ex; Thread.Sleep(150); }
            }
            throw new IOException("Dosya kopyalanamadı (Geçit hâlâ çalışıyor olabilir): " + (last != null ? last.Message : ""));
        }

        // Kısayol, Windows'un kendi WScript.Shell bileşeniyle oluşturulur (harici kütüphane yok)
        private static void CreateShortcut(string shortcutPath, string target)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type type = shortcut.GetType();
                type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
                type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(target) });
                type.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "Geçit — tek fare, tek klavye, ortak pano" });
                type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { target + ",0" });
                type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch { }
        }
    }
}
