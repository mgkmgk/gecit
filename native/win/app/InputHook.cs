// Fare ve klavye kancaları (eski GecitWinAgent.cs'in uygulama içi sürümü).
// Kancalar kendi iş parçacığında, kendi mesaj döngüsüyle çalışır; böylece pencere çizimi
// fareyi geciktiremez. Olaylar kanca iş parçacığında tetiklenir: dinleyiciler hızlı dönmelidir.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Gecit
{
    internal sealed class InputHook : IDisposable
    {
        public event Action<string, double> EdgeHit;          // (kenar, oran) — yakalama başladı
        public event Action<int, int> MouseMoved;             // (dx, dy)
        public event Action<string, bool> MouseButton;        // ("left"|"right"|"middle"|"x1"|"x2", basılı)
        public event Action<int, int> Wheel;                  // (dx, dy)
        public event Action<int, uint, bool, bool, string> Key; // (vk, tarama, basılı, genişletilmiş, metin)
        public event Action Escape;                           // Ctrl+Alt+Esc
        public event Action ReturnHotkey;                     // Ctrl+Alt+(uzak ekranın tersi yönündeki ok)

        /// <summary>Ctrl+Alt+ok tuşuyla ekran değiştirme açık mı.</summary>
        public volatile bool HotkeysEnabled = true;

        private static int ArrowFor(string edge)
        {
            switch (edge)
            {
                case "left": return 0x25;
                case "top": return 0x26;
                case "right": return 0x27;
                default: return 0x28;
            }
        }

        private static int OppositeArrow(int arrow)
        {
            return arrow == 0x25 ? 0x27 : arrow == 0x27 ? 0x25 : arrow == 0x26 ? 0x28 : 0x26;
        }

        private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_MOUSEHWHEEL = 0x020E;
        private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        private const uint WM_QUIT = 0x0012;

        private const int VK_ESCAPE = 0x1B, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
        private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4, VK_RMENU = 0xA5, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        private const uint AltGrFakeCtrlScan = 0x21D; // AltGr'nin ürettiği sahte Sol Ctrl

        private const int SM_CXSCREEN = 0, SM_CYSCREEN = 1;
        private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, [Out] char[] buffer, int size, uint flags, IntPtr layout);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint idThread);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
        [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

        public bool SkipFullscreen { get { return _skipFullscreen; } set { _skipFullscreen = value; } }

        // Öndeki pencere bulunduğu monitörü tamamen kaplıyor mu (oyun, tam ekran video, sunum)?
        private static bool IsForegroundFullscreen(RECT monitor)
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero || window == GetShellWindow() || window == GetDesktopWindow()) return false;
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            string cls = name.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false; // masaüstü / görev çubuğu
            RECT r;
            if (!GetWindowRect(window, out r)) return false;
            return r.Left <= monitor.Left && r.Top <= monitor.Top && r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
        }

        private readonly HookProc _mouseProc;
        private readonly HookProc _keyboardProc;
        private IntPtr _mouseHook = IntPtr.Zero, _keyboardHook = IntPtr.Zero;
        private Thread _thread;
        private uint _threadId;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);

        private volatile bool _edgeEnabled;
        private volatile string _triggerEdge = "right";
        private volatile int _edgeDelayMs;
        private double _edgeMin = 0.0, _edgeMax = 1.0; // kenar boyunca geçişin açık olduğu aralık
        private volatile bool _capturing;
        private volatile bool _skipFullscreen = true; // tam ekran uygulama (oyun, video) öndeyken geçme
        private bool _leftDown, _rightDown, _middleDown; // sürükleme sırasında geçme

        private int _vLeft, _vTop, _vWidth, _vHeight, _anchorX, _anchorY;
        private long _edgeEnterTick, _cooldownUntilTick;

        private bool _ctrlDown, _altDown;
        private bool _lShift, _rShift, _lCtrl, _rCtrl, _lAlt, _rAlt, _lWin, _rWin;
        private bool _fakeCtrl, _altGr, _capsOn, _capsHeld;
        private readonly bool[] _suppressUp = new bool[256];
        private readonly byte[] _keyState = new byte[256];
        private readonly char[] _charBuf = new char[16];

        public bool IsCapturing => _capturing;
        public string LastError { get; private set; }

        public InputHook()
        {
            // Temsilciler alan olarak tutulur: çöp toplayıcı kancayı düşürmesin
            _mouseProc = MouseCallback;
            _keyboardProc = KeyboardCallback;
        }

        public bool Start()
        {
            _thread = new Thread(ThreadMain) { IsBackground = true, Name = "Gecit.InputHook" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ready.Wait(5000);
            return _mouseHook != IntPtr.Zero && _keyboardHook != IntPtr.Zero;
        }

        private void ThreadMain()
        {
            _threadId = GetCurrentThreadId();
            RefreshScreenMetrics();

            using (Process process = Process.GetCurrentProcess())
            using (ProcessModule module = process.MainModule)
            {
                IntPtr hMod = GetModuleHandle(module.ModuleName);
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
                _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
            }
            if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
                LastError = "Kanca kurulamadı: " + Marshal.GetLastWin32Error();

            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, 0); // mesaj kuyruğunu oluştur
            _ready.Set();

            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
            _mouseHook = _keyboardHook = IntPtr.Zero;
        }

        public void Dispose()
        {
            _capturing = false;
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            try { _thread?.Join(1000); } catch { }
        }

        private void RefreshScreenMetrics()
        {
            _vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            _vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            _vWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            _vHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            _anchorX = GetSystemMetrics(SM_CXSCREEN) / 2;
            _anchorY = GetSystemMetrics(SM_CYSCREEN) / 2;
        }

        // ------------------------------------------------------------------ Denetim (her iş parçacığından)
        public void Configure(string edge, bool enabled, int delayMs, double min, double max)
        {
            _triggerEdge = edge;
            _edgeDelayMs = Math.Max(0, delayMs);
            if (max > min)
            {
                _edgeMin = Math.Max(0.0, min);
                _edgeMax = Math.Min(1.0, max);
            }
            else
            {
                _edgeMin = 0.0;
                _edgeMax = 1.0;
            }
            _edgeEnabled = enabled;
            RefreshScreenMetrics();
        }

        public void SetCapture(bool enable)
        {
            if (enable)
            {
                RefreshScreenMetrics();
                SetCursorPos(_anchorX, _anchorY);
                // Caps Lock'un o anki durumunu al; yakalama boyunca burada izlenecek
                _capsOn = (GetKeyState(VK_CAPITAL) & 1) != 0;
                _capsHeld = false;
                Array.Clear(_suppressUp, 0, _suppressUp.Length);
                _capturing = true;
            }
            else
            {
                _capturing = false;
                _cooldownUntilTick = Environment.TickCount + 250;
            }
        }

        /// <summary>Kontrol geri gelirken imleci ilgili kenarın yanına taşır.</summary>
        public void Warp(string edge, double ratio)
        {
            ratio = Math.Max(0.02, Math.Min(0.98, ratio));
            _capturing = false;
            _cooldownUntilTick = Environment.TickCount + 250;
            RefreshScreenMetrics();

            int x = _anchorX, y = _anchorY;
            if (edge == "right") { x = _vLeft + _vWidth - 10; y = _vTop + (int)(_vHeight * ratio); }
            else if (edge == "left") { x = _vLeft + 10; y = _vTop + (int)(_vHeight * ratio); }
            else if (edge == "top") { x = _vLeft + (int)(_vWidth * ratio); y = _vTop + 10; }
            else if (edge == "bottom") { x = _vLeft + (int)(_vWidth * ratio); y = _vTop + _vHeight - 10; }
            SetCursorPos(x, y);
        }

        // ------------------------------------------------------------------ Fare
        private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                if ((info.flags & 0x01) != 0) // yapay (enjekte) olaylar yok sayılır
                    return CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                int msg = wParam.ToInt32();
                // Düğme durumu her zaman izlenir (yakalama sırasında da): pencere/dosya sürüklenirken
                // kenara gelmek geçiş sayılmaz. Yakalama sırasında bırakılan düğme "basılı" kalmamalı.
                if (msg == WM_LBUTTONDOWN) _leftDown = true;
                else if (msg == WM_LBUTTONUP) _leftDown = false;
                else if (msg == WM_RBUTTONDOWN) _rightDown = true;
                else if (msg == WM_RBUTTONUP) _rightDown = false;
                else if (msg == WM_MBUTTONDOWN) _middleDown = true;
                else if (msg == WM_MBUTTONUP) _middleDown = false;
                if (_capturing)
                {
                    switch (msg)
                    {
                        case WM_MOUSEMOVE:
                            int dx = info.pt.x - _anchorX, dy = info.pt.y - _anchorY;
                            if (dx != 0 || dy != 0) MouseMoved?.Invoke(dx, dy);
                            return (IntPtr)1;
                        case WM_LBUTTONDOWN: MouseButton?.Invoke("left", true); return (IntPtr)1;
                        case WM_LBUTTONUP: MouseButton?.Invoke("left", false); return (IntPtr)1;
                        case WM_RBUTTONDOWN: MouseButton?.Invoke("right", true); return (IntPtr)1;
                        case WM_RBUTTONUP: MouseButton?.Invoke("right", false); return (IntPtr)1;
                        case WM_MBUTTONDOWN: MouseButton?.Invoke("middle", true); return (IntPtr)1;
                        case WM_MBUTTONUP: MouseButton?.Invoke("middle", false); return (IntPtr)1;
                        case WM_MOUSEWHEEL: Wheel?.Invoke(0, (short)((info.mouseData >> 16) & 0xFFFF)); return (IntPtr)1;
                        case WM_MOUSEHWHEEL: Wheel?.Invoke((short)((info.mouseData >> 16) & 0xFFFF), 0); return (IntPtr)1;
                        case WM_XBUTTONDOWN:
                        case WM_XBUTTONUP:
                            MouseButton?.Invoke(((info.mouseData >> 16) & 0xFFFF) == 1 ? "x1" : "x2", msg == WM_XBUTTONDOWN);
                            return (IntPtr)1;
                    }
                }
                else if (_edgeEnabled && msg == WM_MOUSEMOVE)
                {
                    long now = Environment.TickCount;
                    if (now < _cooldownUntilTick) return CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                    bool hit = false;
                    double ratio = 0.5;
                    string edge = _triggerEdge;

                    IntPtr monitor = MonitorFromPoint(info.pt, 2 /* MONITOR_DEFAULTTONEAREST */);
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (_leftDown || _rightDown || _middleDown)
                    {
                        // Sürükleme sürüyor: geçiş yok
                    }
                    else if (GetMonitorInfo(monitor, ref mi))
                    {
                        RECT r = mi.rcMonitor;
                        int monW = Math.Max(1, r.Right - r.Left), monH = Math.Max(1, r.Bottom - r.Top);
                        // Kenarın ötesinde başka monitör yoksa (probe) bu, masaüstünün dış kenarıdır
                        if (edge == "right" && info.pt.x >= r.Right - 2)
                        {
                            if (MonitorFromPoint(new POINT { x = r.Right + 5, y = info.pt.y }, 0) == IntPtr.Zero)
                            { hit = true; ratio = (double)(info.pt.y - r.Top) / monH; }
                        }
                        else if (edge == "left" && info.pt.x <= r.Left + 1)
                        {
                            if (MonitorFromPoint(new POINT { x = r.Left - 5, y = info.pt.y }, 0) == IntPtr.Zero)
                            { hit = true; ratio = (double)(info.pt.y - r.Top) / monH; }
                        }
                        else if (edge == "top" && info.pt.y <= r.Top + 1)
                        {
                            if (MonitorFromPoint(new POINT { x = info.pt.x, y = r.Top - 5 }, 0) == IntPtr.Zero)
                            { hit = true; ratio = (double)(info.pt.x - r.Left) / monW; }
                        }
                        else if (edge == "bottom" && info.pt.y >= r.Bottom - 2)
                        {
                            if (MonitorFromPoint(new POINT { x = info.pt.x, y = r.Bottom + 5 }, 0) == IntPtr.Zero)
                            { hit = true; ratio = (double)(info.pt.x - r.Left) / monW; }
                        }
                    }

                    // Uzak ekranın hizalanmadığı kısımda kenar normal ekran kenarı gibi davranır
                    if (hit && (ratio < _edgeMin || ratio > _edgeMax)) hit = false;
                    if (hit && _skipFullscreen && IsForegroundFullscreen(mi.rcMonitor)) hit = false;

                    if (hit)
                    {
                        if (_edgeDelayMs > 0)
                        {
                            if (_edgeEnterTick == 0) _edgeEnterTick = now;
                            if (now - _edgeEnterTick < _edgeDelayMs) return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                        }
                        _edgeEnterTick = 0;
                        SetCapture(true);
                        EdgeHit?.Invoke(edge, ratio);
                        return (IntPtr)1;
                    }
                    _edgeEnterTick = 0;
                }
            }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // ------------------------------------------------------------------ Klavye
        private static bool IsModifierKey(int vk)
        {
            return vk == VK_SHIFT || vk == VK_CONTROL || vk == VK_MENU
                || vk == VK_LSHIFT || vk == VK_RSHIFT || vk == VK_LCONTROL || vk == VK_RCONTROL
                || vk == VK_LMENU || vk == VK_RMENU || vk == VK_LWIN || vk == VK_RWIN;
        }

        // Basılan tuşun, Windows'un etkin klavye düzeninde ürettiği karakter(ler).
        // Dönüş: >0 karakter var, 0 yok, <0 ölü tuş (sonraki tuşla birleşecek).
        private int TranslateKey(int vk, uint scan, out string text)
        {
            text = "";
            Array.Clear(_keyState, 0, _keyState.Length);
            if (_lShift || _rShift)
            {
                _keyState[VK_SHIFT] = 0x80;
                if (_lShift) _keyState[VK_LSHIFT] = 0x80;
                if (_rShift) _keyState[VK_RSHIFT] = 0x80;
            }
            if (_capsOn) _keyState[VK_CAPITAL] = 0x01;
            if (_altGr)
            {
                _keyState[VK_CONTROL] = 0x80;
                _keyState[VK_MENU] = 0x80;
                _keyState[VK_LCONTROL] = 0x80;
                _keyState[VK_RMENU] = 0x80;
            }

            IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero));
            int n = ToUnicodeEx((uint)vk, scan, _keyState, _charBuf, _charBuf.Length, 0, layout);
            if (n <= 0) return n;

            n = Math.Min(n, _charBuf.Length);
            for (int i = 0; i < n; i++)
            {
                // Denetim karakterleri (Enter, Tab, Backspace...) metin olarak gönderilmez
                if (_charBuf[i] < 0x20 || _charBuf[i] == 0x7F) return 1;
            }
            text = new string(_charBuf, 0, n);
            return n;
        }

        private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if ((info.flags & 0x10) != 0) // yapay (enjekte) olaylar yok sayılır
                    return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                int vk = (int)info.vkCode;

                if (vk == VK_LCONTROL || vk == VK_RCONTROL) _ctrlDown = isDown;
                if (vk == VK_LMENU || vk == VK_RMENU) _altDown = isDown;

                // Değiştirici tuş durumu her zaman izlenir (yakalama başladığında doğru olsun).
                // AltGr, Windows'ta "sahte Sol Ctrl + Sağ Alt" olarak gelir; gerçek Ctrl'den ayırt edilir.
                bool extended = (info.flags & 0x01) != 0;
                bool fakeCtrl = vk == VK_LCONTROL && info.scanCode == AltGrFakeCtrlScan;
                bool wasAltGr = _altGr;
                if (isDown || isUp)
                {
                    if (fakeCtrl) _fakeCtrl = isDown;
                    else if (vk == VK_LCONTROL) _lCtrl = isDown;
                    else if (vk == VK_RCONTROL) _rCtrl = isDown;
                    else if (vk == VK_LSHIFT) _lShift = isDown;
                    else if (vk == VK_RSHIFT) _rShift = isDown;
                    else if (vk == VK_LMENU) _lAlt = isDown;
                    else if (vk == VK_RMENU) { _altGr = isDown && _fakeCtrl; _rAlt = isDown && !_fakeCtrl; }
                    else if (vk == VK_LWIN) _lWin = isDown;
                    else if (vk == VK_RWIN) _rWin = isDown;
                }

                // Acil kurtarma: Ctrl + Alt + Esc
                if (_capturing && isDown && vk == VK_ESCAPE && _ctrlDown && _altDown)
                {
                    _capturing = false;
                    _cooldownUntilTick = Environment.TickCount + 500;
                    Escape?.Invoke();
                    return (IntPtr)1;
                }

                // Kısayolla geçiş: Ctrl+Alt+(uzak ekran yönündeki ok) geçer, ters ok geri döner.
                // AltGr (sahte Ctrl) sayılmaz; gerçek Ctrl ve Alt birlikte basılı olmalı.
                if (HotkeysEnabled && isDown && (_lCtrl || _rCtrl) && (_lAlt || _rAlt))
                {
                    int toward = ArrowFor(_triggerEdge);
                    if (!_capturing && _edgeEnabled && vk == toward)
                    {
                        SetCapture(true);
                        _suppressUp[vk & 0xFF] = true; // ok tuşunun bırakılması karşıya gitmesin
                        EdgeHit?.Invoke(_triggerEdge, 0.5);
                        return (IntPtr)1;
                    }
                    if (_capturing && vk == OppositeArrow(toward))
                    {
                        _capturing = false;
                        _cooldownUntilTick = Environment.TickCount + 500;
                        ReturnHotkey?.Invoke();
                        return (IntPtr)1;
                    }
                }

                if (_capturing && (isDown || isUp))
                {
                    int slot = vk & 0xFF;

                    // AltGr karşıya Cmd+Option olarak gitmemeli: iki bileşeni de iletilmez,
                    // AltGr ile yazılan karakter (@, €, # ...) doğrudan metin olarak gönderilir.
                    if (fakeCtrl) return (IntPtr)1;
                    if (vk == VK_RMENU && (isDown ? _altGr : wasAltGr)) return (IntPtr)1;

                    if (isUp && _suppressUp[slot])
                    {
                        _suppressUp[slot] = false;
                        return (IntPtr)1;
                    }

                    string text = "";
                    if (vk == VK_CAPITAL)
                    {
                        if (isDown && !_capsHeld) _capsOn = !_capsOn;
                        _capsHeld = isDown;
                    }
                    else if (isDown && !IsModifierKey(vk))
                    {
                        // Ctrl / Win / Alt basılıyken tuş bir kısayoldur: karakter gönderilmez
                        bool shortcut = _lCtrl || _rCtrl || _lWin || _rWin || _lAlt || _rAlt;
                        if (!shortcut)
                        {
                            int n = TranslateKey(vk, info.scanCode, out text);
                            // Ölü tuş (^ ~ ´ ...) ya da AltGr ile karşılığı olmayan tuş: karşıya iletilmez
                            if (n < 0 || (_altGr && n == 0))
                            {
                                _suppressUp[slot] = true;
                                return (IntPtr)1;
                            }
                        }
                    }

                    Key?.Invoke(vk, info.scanCode, isDown, extended, text);
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
    }
}
