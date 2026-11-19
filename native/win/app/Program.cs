using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Gecit
{
    internal static class Program
    {
        private const string MutexName = "Local\\Gecit.Native.SingleInstance";
        private const string ShowEventName = "Local\\Gecit.Native.Show";

        [STAThread]
        private static int Main(string[] args)
        {
            // Geliştirici sınaması: arayüzsüz çekirdek sunucusu (bkz. docs/PROTOKOL.md §6)
            if (args.Length >= 3 && args[0] == "--core-test")
                return CoreTest(int.Parse(args[1]), args[2]);

            bool startHidden = Array.IndexOf(args, "--hidden") >= 0;
            bool silent = Array.IndexOf(args, "--silent") >= 0;

            // Kurulum / kaldırma (bkz. Installer.cs)
            if (Array.IndexOf(args, "--uninstall") >= 0)
            {
                Application.EnableVisualStyles();
                return Installer.RunUninstall(silent);
            }
            if (Array.IndexOf(args, "--install") >= 0 || Installer.IsSetupFile)
            {
                Application.EnableVisualStyles();
                return Installer.RunInstall(silent, Array.IndexOf(args, "--no-launch") < 0);
            }

            // Sınama ortamı (GECIT_DATA_DIR) asıl uygulamayla aynı anda çalışabilsin diye ayrı kilit kullanır
            string suffix = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GECIT_DATA_DIR"))
                ? "" : ".Test" + Environment.GetEnvironmentVariable("GECIT_PORT");
            string showEventName = ShowEventName + suffix;

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName + suffix, out createdNew))
            {
                if (!createdNew)
                {
                    // Zaten çalışıyor: var olan pencereyi öne getir
                    try
                    {
                        using (var show = EventWaitHandle.OpenExisting(showEventName)) show.Set();
                    }
                    catch { }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName))
                using (var app = new App(startHidden))
                {
                    var ui = SynchronizationContext.Current;
                    var watcher = new Thread(() =>
                    {
                        while (showEvent.WaitOne())
                        {
                            if (app.IsDisposed) return;
                            ui.Post(_ => app.ShowWindow(), null);
                        }
                    }) { IsBackground = true, Name = "Gecit.ShowWatcher" };
                    watcher.Start();

                    // Kurulum/kaldırma programı çalışan kopyaya bu olayla "kapan" der
                    using (var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.QuitEventName + suffix))
                    {
                        var quitWatcher = new Thread(() =>
                        {
                            quitEvent.WaitOne();
                            if (!app.IsDisposed) ui.Post(_ => app.Quit(), null);
                        }) { IsBackground = true, Name = "Gecit.QuitWatcher" };
                        quitWatcher.Start();

                        Application.Run(app.Context);
                    }
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        // Bellek içi depo ile yalnızca ağ çekirdeğini çalıştırır; durum satırlarını dosyaya yazar.
        private sealed class MemoryStore : ITrustStore
        {
            public void Load(out string deviceId, Dictionary<string, TrustRecord> trusted) { deviceId = null; }
            public void Save(string deviceId, Dictionary<string, TrustRecord> trusted) { }
        }

        private static int CoreTest(int port, string outFile)
        {
            var gate = new object();
            Action<string> write = line => { lock (gate) File.AppendAllText(outFile, line + "\n"); };
            File.WriteAllText(outFile, "");

            using (var net = new Network(null, new MemoryStore(), port, port + 1))
            {
                net.Log += m => write("LOG " + m);
                net.StateChanged += () => write("PIN " + net.Pin);
                net.Connected += peer =>
                {
                    write("CONNECTED " + peer.Name + " " + peer.Platform);
                    write("PIN " + net.Pin);
                    net.SendRaw(Json.Obj("t", "info", "screen", new Json.Raw("{\"w\":1920,\"h\":1080}")));
                    net.SendRaw(Json.Obj("t", "layout", "edge", "right", "offset", 0));
                    net.SendRaw(Json.Obj("t", "clip", "text", "merhaba-istemci-ığüşöç"));
                };
                net.Disconnected += reason => write("DISCONNECTED " + reason);
                net.Message += msg =>
                {
                    string text = Json.GetString(msg, "text");
                    write("MESSAGE " + Json.GetString(msg, "t") + (text != null ? " " + text : ""));
                };
                net.Start();
                write("PIN " + net.Pin);
                Thread.Sleep(Timeout.Infinite);
            }
            return 0;
        }
    }
}
