using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace GecitWinAgent
{
    public class Program
    {
        // Hook constants
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;

        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int WM_MOUSEHWHEEL = 0x020E;

        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int VK_ESCAPE = 0x1B;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x01000;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

        private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static LowLevelHookProc _mouseProc = MouseHookCallback;
        private static LowLevelHookProc _kbProc = KeyboardHookCallback;
        private static IntPtr _mouseHookID = IntPtr.Zero;
        private static IntPtr _kbHookID = IntPtr.Zero;

        private static volatile bool _running = true;
        private static volatile bool _edgeEnabled = false;
        private static volatile string _triggerEdge = "right"; // right, left, top, bottom
        private static volatile int _edgeDelayMs = 0;
        // Kenar boyunca geçişin açık olduğu aralık (0..1): uzak ekranla üst üste gelen kısım
        private static double _edgeMin = 0.0;
        private static double _edgeMax = 1.0;
        private static volatile bool _capturing = false;

        private static int _vLeft, _vTop, _vWidth, _vHeight;
        private static int _anchorX, _anchorY;
        private static long _edgeEnterTick = 0;
        private static long _cooldownUntilTick = 0;

        private static bool _ctrlDown = false;
        private static bool _altDown = false;

        // Klavye düzeni çevirisi için tuş durumu (yakalama sırasında tuşlar sisteme
        // ulaşmadığından durum burada izlenir)
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_CAPITAL = 0x14;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const uint ALTGR_FAKE_CTRL_SCAN = 0x21D; // AltGr'nin ürettiği sahte Sol Ctrl

        private static bool _lShift, _rShift, _lCtrl, _rCtrl, _lAlt, _rAlt, _lWin, _rWin;
        private static bool _fakeCtrl = false;
        private static bool _altGr = false;
        private static bool _capsOn = false;
        private static bool _capsHeld = false;
        private static readonly bool[] _suppressUp = new bool[256];
        private static readonly byte[] _keyState = new byte[256];
        private static readonly char[] _charBuf = new char[16];

        private static readonly object _writeLock = new object();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out] char[] pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        // Basılan tuşun, Windows'un etkin klavye düzeninde ürettiği karakter(ler)i bulur.
        // Dönüş: >0 karakter var (hex'te), 0 karakter yok, <0 ölü tuş (sonraki tuşla birleşecek).
        // Olaylar hiçbir uygulamaya ulaşmadığı için ölü tuş durumu yalnızca bu iş parçacığında tutulur.
        private static int TranslateKey(int vk, uint scan, out string hex)
        {
            hex = "";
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
            System.Text.StringBuilder sb = new System.Text.StringBuilder(n * 5);
            for (int i = 0; i < n; i++)
            {
                char c = _charBuf[i];
                // Denetim karakterleri (Enter, Tab, Backspace...) metin olarak gönderilmez
                if (c < 0x20 || c == 0x7F) { hex = ""; return 1; }
                if (i > 0) sb.Append('.');
                sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
            hex = sb.ToString();
            return n;
        }

        private static bool IsModifierKey(int vk)
        {
            return vk == VK_SHIFT || vk == VK_CONTROL || vk == VK_MENU
                || vk == VK_LSHIFT || vk == VK_RSHIFT
                || vk == VK_LCONTROL || vk == VK_RCONTROL
                || vk == VK_LMENU || vk == VK_RMENU
                || vk == VK_LWIN || vk == VK_RWIN;
        }

        private static uint _mainThreadId;

        private static void Emit(string line)
        {
            lock (_writeLock)
            {
                Console.WriteLine(line);
                Console.Out.Flush();
            }
        }

        private static void RefreshScreenMetrics()
        {
            _vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            _vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            _vWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            _vHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            int primaryW = GetSystemMetrics(SM_CXSCREEN);
            int primaryH = GetSystemMetrics(SM_CYSCREEN);
            _anchorX = primaryW / 2;
            _anchorY = primaryH / 2;
        }

        public static void Run()
        {
            Main(new string[0]);
        }

        static void Main(string[] args)
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                    SetProcessDPIAware();
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
            _mainThreadId = GetCurrentThreadId();
            RefreshScreenMetrics();

            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = GetModuleHandle(curModule.ModuleName);
                _mouseHookID = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
                _kbHookID = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, hMod, 0);
            }

            if (_mouseHookID == IntPtr.Zero || _kbHookID == IntPtr.Zero)
            {
                Emit("ERROR|Hook kurulamadi: " + Marshal.GetLastWin32Error());
                return;
            }

            // Ensure Win32 message queue exists before background thread can PostThreadMessage
            MSG initMsg;
            PeekMessage(out initMsg, IntPtr.Zero, 0, 0, 0);

            Thread stdinThread = new Thread(ReadStdinLoop);
            stdinThread.IsBackground = true;
            stdinThread.Start();

            Emit(string.Format(CultureInfo.InvariantCulture,
                "READY|{0}|{1}|{2}|{3}",
                _vWidth, _vHeight, _vLeft, _vTop));

            MSG msg;
            while (_running && GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            if (_mouseHookID != IntPtr.Zero) UnhookWindowsHookEx(_mouseHookID);
            if (_kbHookID != IntPtr.Zero) UnhookWindowsHookEx(_kbHookID);
        }

        private static void ReadStdinLoop()
        {
            try
            {
                string line;
                while ((line = Console.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = line.Trim().Split('|');
                    string cmd = parts[0];

                    if (cmd == "CONFIG" && parts.Length >= 4)
                    {
                        _triggerEdge = parts[1];
                        _edgeEnabled = parts[2] == "1";
                        int delay;
                        if (int.TryParse(parts[3], out delay)) _edgeDelayMs = Math.Max(0, delay);
                        double eMin = 0.0, eMax = 1.0;
                        if (parts.Length >= 6
                            && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out eMin)
                            && double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out eMax)
                            && eMax > eMin)
                        {
                            _edgeMin = Math.Max(0.0, eMin);
                            _edgeMax = Math.Min(1.0, eMax);
                        }
                        else
                        {
                            _edgeMin = 0.0;
                            _edgeMax = 1.0;
                        }
                        RefreshScreenMetrics();
                    }
                    else if (cmd == "CAPTURE" && parts.Length >= 2)
                    {
                        bool enable = parts[1] == "1";
                        SetCapture(enable);
                    }
                    else if (cmd == "WARP" && parts.Length >= 3)
                    {
                        string edge = parts[1];
                        double ratio;
                        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ratio))
                            ratio = 0.5;
                        ratio = Math.Max(0.02, Math.Min(0.98, ratio));

                        _capturing = false;
                        _cooldownUntilTick = Environment.TickCount + 250;
                        RefreshScreenMetrics();

                        int x = _anchorX;
                        int y = _anchorY;
                        if (edge == "right")
                        {
                            x = _vLeft + _vWidth - 10;
                            y = _vTop + (int)(_vHeight * ratio);
                        }
                        else if (edge == "left")
                        {
                            x = _vLeft + 10;
                            y = _vTop + (int)(_vHeight * ratio);
                        }
                        else if (edge == "top")
                        {
                            x = _vLeft + (int)(_vWidth * ratio);
                            y = _vTop + 10;
                        }
                        else if (edge == "bottom")
                        {
                            x = _vLeft + (int)(_vWidth * ratio);
                            y = _vTop + _vHeight - 10;
                        }
                        SetCursorPos(x, y);
                    }
                    else if (cmd == "INJECT_MM" && parts.Length >= 3)
                    {
                        int dx = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        int dy = int.Parse(parts[2], CultureInfo.InvariantCulture);
                        InjectMouseMove(dx, dy);
                    }
                    else if (cmd == "INJECT_MB" && parts.Length >= 3)
                    {
                        InjectMouseButton(parts[1], parts[2] == "1");
                    }
                    else if (cmd == "INJECT_MW" && parts.Length >= 3)
                    {
                        int dx = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        int dy = int.Parse(parts[2], CultureInfo.InvariantCulture);
                        InjectMouseWheel(dx, dy);
                    }
                    else if (cmd == "INJECT_KB" && parts.Length >= 3)
                    {
                        ushort vk = ushort.Parse(parts[1], CultureInfo.InvariantCulture);
                        InjectKey(vk, parts[2] == "1");
                    }
                    else if (cmd == "QUIT")
                    {
                        _running = false;
                        PostThreadMessage(_mainThreadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
                        break;
                    }
                }
            }
            catch { }
            finally
            {
                _running = false;
                PostThreadMessage(_mainThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private static void SetCapture(bool enable)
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

        private static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                // Ignore injected events (LLMHF_INJECTED = 0x01)
                if ((info.flags & 0x01) != 0)
                    return CallNextHookEx(_mouseHookID, nCode, wParam, lParam);

                int msg = wParam.ToInt32();

                if (_capturing)
                {
                    if (msg == WM_MOUSEMOVE)
                    {
                        int dx = info.pt.x - _anchorX;
                        int dy = info.pt.y - _anchorY;
                        if (dx != 0 || dy != 0)
                        {
                            Emit("MM|" + dx + "|" + dy);
                        }
                        return (IntPtr)1;
                    }
                    else if (msg == WM_LBUTTONDOWN) { Emit("MB|left|1"); return (IntPtr)1; }
                    else if (msg == WM_LBUTTONUP) { Emit("MB|left|0"); return (IntPtr)1; }
                    else if (msg == WM_RBUTTONDOWN) { Emit("MB|right|1"); return (IntPtr)1; }
                    else if (msg == WM_RBUTTONUP) { Emit("MB|right|0"); return (IntPtr)1; }
                    else if (msg == WM_MBUTTONDOWN) { Emit("MB|middle|1"); return (IntPtr)1; }
                    else if (msg == WM_MBUTTONUP) { Emit("MB|middle|0"); return (IntPtr)1; }
                    else if (msg == WM_MOUSEWHEEL)
                    {
                        short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        Emit("MW|0|" + delta);
                        return (IntPtr)1;
                    }
                    else if (msg == WM_MOUSEHWHEEL)
                    {
                        short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        Emit("MW|" + delta + "|0");
                        return (IntPtr)1;
                    }
                    else if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
                    {
                        int xbtn = (int)((info.mouseData >> 16) & 0xFFFF);
                        string name = xbtn == 1 ? "x1" : "x2";
                        Emit("MB|" + name + "|" + (msg == WM_XBUTTONDOWN ? "1" : "0"));
                        return (IntPtr)1;
                    }
                }
                else if (_edgeEnabled && msg == WM_MOUSEMOVE)
                {
                    long now = Environment.TickCount;
                    if (now < _cooldownUntilTick)
                    {
                        return CallNextHookEx(_mouseHookID, nCode, wParam, lParam);
                    }

                    bool hit = false;
                    double ratio = 0.5;

                    IntPtr hMon = MonitorFromPoint(info.pt, MONITOR_DEFAULTTONEAREST);
                    MONITORINFO mi = new MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(hMon, ref mi))
                    {
                        RECT r = mi.rcMonitor;
                        int monW = Math.Max(1, r.Right - r.Left);
                        int monH = Math.Max(1, r.Bottom - r.Top);

                        if (_triggerEdge == "right" && info.pt.x >= r.Right - 2)
                        {
                            POINT probe = new POINT { x = r.Right + 5, y = info.pt.y };
                            if (MonitorFromPoint(probe, 0) == IntPtr.Zero)
                            {
                                hit = true;
                                ratio = (double)(info.pt.y - r.Top) / monH;
                            }
                        }
                        else if (_triggerEdge == "left" && info.pt.x <= r.Left + 1)
                        {
                            POINT probe = new POINT { x = r.Left - 5, y = info.pt.y };
                            if (MonitorFromPoint(probe, 0) == IntPtr.Zero)
                            {
                                hit = true;
                                ratio = (double)(info.pt.y - r.Top) / monH;
                            }
                        }
                        else if (_triggerEdge == "top" && info.pt.y <= r.Top + 1)
                        {
                            POINT probe = new POINT { x = info.pt.x, y = r.Top - 5 };
                            if (MonitorFromPoint(probe, 0) == IntPtr.Zero)
                            {
                                hit = true;
                                ratio = (double)(info.pt.x - r.Left) / monW;
                            }
                        }
                        else if (_triggerEdge == "bottom" && info.pt.y >= r.Bottom - 2)
                        {
                            POINT probe = new POINT { x = info.pt.x, y = r.Bottom + 5 };
                            if (MonitorFromPoint(probe, 0) == IntPtr.Zero)
                            {
                                hit = true;
                                ratio = (double)(info.pt.x - r.Left) / monW;
                            }
                        }
                    }

                    // Uzak ekranın hizalanmadığı kısımda kenar normal ekran kenarı gibi davranır
                    if (hit && (ratio < _edgeMin || ratio > _edgeMax)) hit = false;

                    if (hit)
                    {
                        if (_edgeDelayMs <= 0)
                        {
                            SetCapture(true);
                            Emit(string.Format(CultureInfo.InvariantCulture, "EDGE|{0}|{1:F4}", _triggerEdge, ratio));
                            return (IntPtr)1;
                        }
                        else
                        {
                            if (_edgeEnterTick == 0) _edgeEnterTick = now;
                            if (now - _edgeEnterTick >= _edgeDelayMs)
                            {
                                _edgeEnterTick = 0;
                                SetCapture(true);
                                Emit(string.Format(CultureInfo.InvariantCulture, "EDGE|{0}|{1:F4}", _triggerEdge, ratio));
                                return (IntPtr)1;
                            }
                        }
                    }
                    else
                    {
                        _edgeEnterTick = 0;
                    }
                }
            }
            return CallNextHookEx(_mouseHookID, nCode, wParam, lParam);
        }

        private static IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                KBDLLHOOKSTRUCT info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if ((info.flags & 0x10) != 0) // LLKHF_INJECTED
                    return CallNextHookEx(_kbHookID, nCode, wParam, lParam);

                int msg = wParam.ToInt32();
                bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool isUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
                int vk = (int)info.vkCode;

                if (vk == VK_LCONTROL || vk == VK_RCONTROL) _ctrlDown = isDown;
                if (vk == VK_LMENU || vk == VK_RMENU) _altDown = isDown;

                // Değiştirici tuş durumunu her zaman izle (yakalama başladığında doğru olsun).
                // AltGr, Windows'ta "sahte Sol Ctrl + Sağ Alt" olarak gelir; gerçek Ctrl'den ayırt edilir.
                bool isExtended = (info.flags & 0x01) != 0;
                bool fakeCtrl = (vk == VK_LCONTROL && info.scanCode == ALTGR_FAKE_CTRL_SCAN);
                bool wasAltGr = _altGr;
                if (isDown || isUp)
                {
                    if (fakeCtrl) _fakeCtrl = isDown;
                    else if (vk == VK_LCONTROL) _lCtrl = isDown;
                    else if (vk == VK_RCONTROL) _rCtrl = isDown;
                    else if (vk == VK_LSHIFT) _lShift = isDown;
                    else if (vk == VK_RSHIFT) _rShift = isDown;
                    else if (vk == VK_LMENU) _lAlt = isDown;
                    else if (vk == VK_RMENU)
                    {
                        _altGr = isDown && _fakeCtrl;
                        _rAlt = isDown && !_fakeCtrl;
                    }
                    else if (vk == VK_LWIN) _lWin = isDown;
                    else if (vk == VK_RWIN) _rWin = isDown;
                }

                // Emergency Escape: Ctrl + Alt + Esc
                if (_capturing && isDown && vk == VK_ESCAPE && _ctrlDown && _altDown)
                {
                    _capturing = false;
                    _cooldownUntilTick = Environment.TickCount + 500;
                    Emit("ESCAPE");
                    return (IntPtr)1;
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

                    Emit("KB|" + vk + "|" + info.scanCode + "|" + (isDown ? "1" : "0")
                        + "|" + (isExtended ? "1" : "0") + "|" + text);
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_kbHookID, nCode, wParam, lParam);
        }

        private static void InjectMouseMove(int dx, int dy)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dx = dx;
            inputs[0].U.mi.dy = dy;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_MOVE;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void InjectMouseButton(string btn, bool down)
        {
            uint flag = 0;
            if (btn == "left") flag = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
            else if (btn == "right") flag = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
            else if (btn == "middle") flag = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
            if (flag == 0) return;

            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = flag;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void InjectMouseWheel(int dx, int dy)
        {
            if (dy != 0)
            {
                INPUT[] inputs = new INPUT[1];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].U.mi.mouseData = (uint)dy;
                inputs[0].U.mi.dwFlags = MOUSEEVENTF_WHEEL;
                SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            }
            if (dx != 0)
            {
                INPUT[] inputs = new INPUT[1];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].U.mi.mouseData = (uint)dx;
                inputs[0].U.mi.dwFlags = MOUSEEVENTF_HWHEEL;
                SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            }
        }

        private static void InjectKey(ushort vk, bool down)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = vk;
            inputs[0].U.ki.dwFlags = down ? 0 : KEYEVENTF_KEYUP;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }
}
