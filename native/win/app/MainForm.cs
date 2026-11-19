// Ana pencere. Tüm arayüz tek yüzeye elle çizilir (GDI+): koyu tema, sabit boyut,
// sürüklenebilir ekran yerleşimi. Çizim 96 DPI "mantıksal" birimlerle yapılır ve ölçeklenir.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Gecit
{
    internal sealed class MainForm : Form
    {
        private const float LogicalW = 1040f, LogicalH = 640f;
        private const float Gap = 8f;        // iki ekran arasındaki boşluk
        private const double Snap = 0.04;    // hizalama mıknatısı (kenar uzunluğunun oranı)

        // Renkler (Electron sürümündeki tema)
        private static readonly Color Bg = Color.FromArgb(9, 13, 20);
        private static readonly Color Surface = Color.FromArgb(17, 24, 39);
        private static readonly Color Surface2 = Color.FromArgb(22, 31, 48);
        private static readonly Color CanvasBg = Color.FromArgb(11, 16, 27);
        private static readonly Color Border = Color.FromArgb(36, 148, 163, 184);
        private static readonly Color BorderStrong = Color.FromArgb(64, 148, 163, 184);
        private static readonly Color TextColor = Color.FromArgb(241, 245, 249);
        private static readonly Color Muted = Color.FromArgb(148, 163, 184);
        private static readonly Color Accent = Color.FromArgb(16, 185, 129);
        private static readonly Color Accent2 = Color.FromArgb(6, 182, 212);
        private static readonly Color Warn = Color.FromArgb(245, 158, 11);
        private static readonly Color Danger = Color.FromArgb(239, 68, 68);

        private sealed class Hit
        {
            public RectangleF Rect;
            public Action Click;
            public Action<float> Drag; // kaydırıcı: 0..1
        }

        private readonly App _app;
        private readonly List<Hit> _hits = new List<Hit>();
        private float _scale = 1f;
        private int _tab; // 0 = Bağlantı, 1 = Ayarlar
        private Hit _pressed;
        private Hit _slider;

        // Yerleşim sürükleme durumu
        private RectangleF _canvas, _localRect, _remoteRect;
        private bool _dragging;
        private PointF _grab;
        private string _dragEdge;
        private double _dragOffset;

        private Font _fBrand, _fTitle, _fBody, _fBold, _fSmall, _fTiny, _fBadge, _fMono, _fPin, _fCard;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public MainForm(App app)
        {
            _app = app;
            Text = "Geçit";
            Icon = app.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedSingle; // sabit boyut
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Bg;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            _scale = DeviceDpi / 96f;
            ClientSize = new Size((int)Math.Round(LogicalW * _scale), (int)Math.Round(LogicalH * _scale));
            CreateFonts();
        }

        private void CreateFonts()
        {
            _fBrand = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fTitle = new Font("Segoe UI Semibold", 14f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fBody = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fBold = new Font("Segoe UI Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fSmall = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fTiny = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fBadge = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fMono = new Font("Consolas", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fPin = new Font("Consolas", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fCard = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows'un kendi başlık çubuğu koyu temada gösterilsin
            try
            {
                int enabled = 1;
                DwmSetWindowAttribute(Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref enabled, sizeof(int));
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (m.Msg == WM_DPICHANGED)
            {
                // Farklı ölçekli bir monitöre taşındı: aynı mantıksal boyutu koru
                _scale = (m.WParam.ToInt32() & 0xFFFF) / 96f;
                ClientSize = new Size((int)Math.Round(LogicalW * _scale), (int)Math.Round(LogicalH * _scale));
                Invalidate();
                return;
            }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ Çizim yardımcıları
        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color? border = null, float borderWidth = 1f)
        {
            using (GraphicsPath path = Rounded(r, radius))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (border.HasValue) using (var pen = new Pen(border.Value, borderWidth)) g.DrawPath(pen, path);
            }
        }

        private static void Label(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, x, y, StringFormat.GenericTypographic);
        }

        private static void TextIn(Graphics g, string text, Font font, Color color, RectangleF rect,
            StringAlignment align = StringAlignment.Near, bool wrap = false, StringAlignment vertical = StringAlignment.Center)
        {
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            using (var brush = new SolidBrush(color))
            {
                format.Alignment = align;
                format.LineAlignment = vertical;
                format.Trimming = StringTrimming.EllipsisCharacter;
                if (!wrap) format.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(text, font, brush, rect, format);
            }
        }

        private static float Measure(Graphics g, string text, Font font)
        {
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                return g.MeasureString(text, font, 4000, format).Width;
            }
        }

        private void AddHit(RectangleF rect, Action click, Action<float> drag = null)
        {
            _hits.Add(new Hit { Rect = rect, Click = click, Drag = drag });
        }

        private void Toggle(Graphics g, float x, float y, bool on, Action click, RectangleF? hitArea = null)
        {
            var r = new RectangleF(x, y, 34, 18);
            FillRound(g, r, 9, on ? Accent : Color.FromArgb(51, 65, 85));
            float knobX = on ? r.Right - 16 : r.X + 2;
            using (var brush = new SolidBrush(Color.White)) g.FillEllipse(brush, knobX, r.Y + 2, 14, 14);
            AddHit(hitArea ?? RectangleF.Inflate(r, 6, 6), click);
        }

        private void Button(Graphics g, RectangleF r, string label, Font font, Color fill, Color border, Color text, Action click)
        {
            FillRound(g, r, 7, fill, border);
            TextIn(g, label, font, text, r, StringAlignment.Center);
            AddHit(r, click);
        }

        /// <summary>Sağdan sola hap biçimli etiket çizer; yeni sağ kenarı döndürür.</summary>
        private float Pill(Graphics g, float right, float y, string label, Font font, Color fill, Color border, Color text, Color? dot = null)
        {
            float w = Measure(g, label, font) + 22 + (dot.HasValue ? 13 : 0);
            var r = new RectangleF(right - w, y, w, 24);
            FillRound(g, r, 12, fill, border);
            float tx = r.X + 11;
            if (dot.HasValue)
            {
                using (var brush = new SolidBrush(dot.Value)) g.FillEllipse(brush, tx, r.Y + 8.5f, 7, 7);
                tx += 13;
            }
            TextIn(g, label, font, text, new RectangleF(tx, r.Y, r.Right - tx - 8, r.Height));
            return r.X - 8;
        }

        // ------------------------------------------------------------------ Ana çizim
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(_scale, _scale);
            g.Clear(Bg);
            _hits.Clear();

            DrawHeader(g);
            DrawStage(g, new RectangleF(14, 60, 698, LogicalH - 74));
            DrawPanel(g, new RectangleF(726, 60, 300, LogicalH - 74));
        }

        private void DrawHeader(Graphics g)
        {
            using (var brush = new SolidBrush(Color.FromArgb(15, 22, 34))) g.FillRectangle(brush, 0, 0, LogicalW, 48);
            using (var pen = new Pen(Border)) g.DrawLine(pen, 0, 48, LogicalW, 48);

            // Logo: geçit halkası
            var logo = new RectangleF(18, 12, 24, 24);
            using (var brush = new LinearGradientBrush(logo, Accent, Accent2, 0f)) g.FillEllipse(brush, logo);
            using (var brush = new SolidBrush(Color.FromArgb(15, 22, 34))) g.FillEllipse(brush, 23.5f, 17.5f, 13, 13);
            using (var brush = new SolidBrush(Accent)) g.FillEllipse(brush, 27.5f, 21.5f, 5, 5);

            Label(g,"Geçit", _fBrand, TextColor, 52, 8);
            Label(g,"Tek Fare · Tek Klavye", _fTiny, Muted, 52, 28);

            PeerInfo peer = _app.Net.Peer;
            float right = LogicalW - 16;
            if (peer != null)
            {
                if (_app.Net.LatencyMs >= 0)
                    right = Pill(g, right, 12, _app.Net.LatencyMs.ToString(CultureInfo.InvariantCulture) + " ms", _fMono,
                        Color.FromArgb(26, 6, 182, 212), Color.FromArgb(77, 6, 182, 212), Color.FromArgb(103, 232, 249));
                right = Pill(g, right, 12, "Şifreli", _fSmall,
                    Color.FromArgb(26, 6, 182, 212), Color.FromArgb(77, 6, 182, 212), Color.FromArgb(103, 232, 249), Accent2);
                Pill(g, right, 12, "Bağlı · " + peer.Name, _fBold,
                    Color.FromArgb(31, 16, 185, 129), Color.FromArgb(102, 16, 185, 129), Color.FromArgb(110, 231, 183), Accent);
            }
            else
            {
                Pill(g, right, 12, "İstemci Bekleniyor", _fBold,
                    Color.FromArgb(26, 148, 163, 184), Border, Color.FromArgb(253, 230, 138), Warn);
            }
        }

        // ------------------------------------------------------------------ Sol: ekran yerleşimi
        private void DrawStage(Graphics g, RectangleF r)
        {
            FillRound(g, r, 12, Surface, Border);
            Label(g,"Ekran Yerleşimi", _fTitle, TextColor, r.X + 16, r.Y + 13);
            Label(g,"Uzak ekranı sürükle: masandaki gerçek konumuna bırak", _fSmall, Muted, r.X + 16, r.Y + 33);

            // Geçit açık/kapalı
            float labelW = Measure(g, "Geçit Açık", _fBold);
            float toggleX = r.Right - 16 - labelW - 8 - 34;
            Toggle(g, toggleX, r.Y + 20, _app.S.BridgeEnabled, () => _app.SetBridgeEnabled(!_app.S.BridgeEnabled),
                new RectangleF(toggleX - 6, r.Y + 12, 34 + 8 + labelW + 12, 34));
            Label(g,"Geçit Açık", _fBold, TextColor, toggleX + 42, r.Y + 21);

            using (var pen = new Pen(Border)) g.DrawLine(pen, r.X, r.Y + 58, r.Right, r.Y + 58);

            if (_app.HookError != null)
                TextIn(g, "⚠ " + _app.HookError, _fSmall, Color.FromArgb(253, 230, 138), new RectangleF(r.X + 280, r.Y + 30, r.Width - 430, 20));

            // Tuval
            _canvas = new RectangleF(r.X + 1, r.Y + 59, r.Width - 2, r.Height - 59 - 41);
            using (var brush = new SolidBrush(CanvasBg)) g.FillRectangle(brush, _canvas);
            using (var brush = new SolidBrush(Color.FromArgb(34, 148, 163, 184)))
                for (float y = _canvas.Y + 10; y < _canvas.Bottom; y += 20)
                    for (float x = _canvas.X + 10; x < _canvas.Right; x += 20)
                        g.FillRectangle(brush, x, y, 1.2f, 1.2f);

            DrawMonitors(g);
            TextIn(g, "Sürükle veya ok tuşlarını kullan · parlak çizgi geçiş noktasıdır", _fTiny, Color.FromArgb(150, 148, 163, 184),
                new RectangleF(_canvas.X, _canvas.Bottom - 24, _canvas.Width, 18), StringAlignment.Center);

            // Alt bilgi
            float footY = r.Bottom - 40;
            using (var pen = new Pen(Border)) g.DrawLine(pen, r.X, footY, r.Right, footY);
            const string escapeLabel = "Acil Kurtarma: Ctrl + Alt + Esc";
            float escapeW = Measure(g, escapeLabel, _fTiny) + 20;
            var escape = new RectangleF(r.Right - 12 - escapeW, footY + 8, escapeW, 24);
            Button(g, escape, escapeLabel, _fTiny, Color.FromArgb(10, 255, 255, 255), Border, Muted, () => _app.ForceLocal());
            TextIn(g, _app.LastLog, _fSmall, Muted, new RectangleF(r.X + 14, footY, escape.X - r.X - 26, 40));
        }

        private void ComputeGeometry(string edge, double offset)
        {
            float w = _canvas.Width, h = _canvas.Height - 24;
            float lw0 = _app.LocalW, lh0 = _app.LocalH, rw0 = _app.S.RemoteW, rh0 = _app.S.RemoteH;
            // Uzak ekran hangi kenara giderse gitsin sığacak tek bir ölçek
            float scale = Math.Max(0.01f, Math.Min(w / (lw0 + 2 * rw0), h / (lh0 + 2 * rh0)) * 0.96f);
            float lw = lw0 * scale, lh = lh0 * scale, rw = rw0 * scale, rh = rh0 * scale;
            float lx = _canvas.X + (w - lw) / 2, ly = _canvas.Y + (h - lh) / 2;
            float rx, ry;
            if (edge == "right") { rx = lx + lw + Gap; ry = ly + (float)offset * lh; }
            else if (edge == "left") { rx = lx - rw - Gap; ry = ly + (float)offset * lh; }
            else if (edge == "bottom") { rx = lx + (float)offset * lw; ry = ly + lh + Gap; }
            else { rx = lx + (float)offset * lw; ry = ly - rh - Gap; }
            _localRect = new RectangleF(lx, ly, lw, lh);
            _remoteRect = new RectangleF(rx, ry, rw, rh);
        }

        private void DrawMonitors(Graphics g)
        {
            string edge = _dragging ? _dragEdge : _app.S.Edge;
            double offset = _dragging ? _dragOffset : _app.S.Offset;
            ComputeGeometry(edge, offset);

            PeerInfo peer = _app.Net.Peer;
            bool connected = peer != null;
            bool remoteActive = connected && _app.RemoteActive;

            // Geçiş çizgisi: iki ekranın ortak kenarında üst üste gelen kısım
            RectangleF seam;
            if (App.IsVertical(edge))
            {
                float top = Math.Max(_localRect.Top, _remoteRect.Top), bottom = Math.Min(_localRect.Bottom, _remoteRect.Bottom);
                float x = edge == "right" ? _localRect.Right + Gap / 2 : _localRect.Left - Gap / 2;
                seam = new RectangleF(x - 2, top + 4, 4, Math.Max(0, bottom - top - 8));
            }
            else
            {
                float left = Math.Max(_localRect.Left, _remoteRect.Left), right = Math.Min(_localRect.Right, _remoteRect.Right);
                float y = edge == "bottom" ? _localRect.Bottom + Gap / 2 : _localRect.Top - Gap / 2;
                seam = new RectangleF(left + 4, y - 2, Math.Max(0, right - left - 8), 4);
            }
            if (seam.Width > 0 && seam.Height > 0)
            {
                int alpha = connected ? 255 : 90;
                if (connected) FillRound(g, RectangleF.Inflate(seam, 3, 3), 5, Color.FromArgb(46, Accent));
                using (var brush = new LinearGradientBrush(RectangleF.Inflate(seam, 1, 1), Color.FromArgb(alpha, Accent),
                    Color.FromArgb(alpha, Accent2), App.IsVertical(edge) ? 90f : 0f))
                using (GraphicsPath path = Rounded(seam, 2)) g.FillPath(brush, path);
            }

            Monitor(g, _localRect, "WIN", _app.Net.DeviceName, "Ana Bilgisayar", !remoteActive, false, false);
            Monitor(g, _remoteRect, connected && peer.Platform != "darwin" ? "WIN" : "MAC",
                connected ? peer.Name : "Mac",
                !connected ? "Bağlantı bekleniyor" : _app.S.BridgeEnabled ? "Geçit Açık" : "Geçit Kapalı",
                remoteActive, connected, _dragging);
        }

        private void Monitor(Graphics g, RectangleF r, string os, string name, string role, bool active, bool remoteConnected, bool lifted)
        {
            if (active) FillRound(g, RectangleF.Inflate(r, 4, 4), 12, Color.FromArgb(34, Accent));
            if (lifted) FillRound(g, new RectangleF(r.X + 2, r.Y + 6, r.Width, r.Height), 10, Color.FromArgb(90, 0, 0, 0));

            using (GraphicsPath path = Rounded(r, 9))
            {
                Color top = remoteConnected ? Color.FromArgb(22, 40, 54) : Color.FromArgb(26, 36, 54);
                Color bottom = remoteConnected ? Color.FromArgb(15, 27, 41) : Color.FromArgb(17, 24, 39);
                using (var brush = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), top, bottom, 60f)) g.FillPath(brush, path);
                Color borderColor = lifted ? Accent2 : active ? Accent : BorderStrong;
                using (var pen = new Pen(borderColor, 1.5f)) g.DrawPath(pen, path);
            }

            // İşletim sistemi rozeti
            float badgeW = Measure(g, os, _fBadge) + 10;
            FillRound(g, new RectangleF(r.X + 8, r.Y + 7, badgeW, 15), 4, Color.FromArgb(20, 255, 255, 255));
            TextIn(g, os, _fBadge, Muted, new RectangleF(r.X + 8, r.Y + 7, badgeW, 15), StringAlignment.Center);

            bool compact = r.Height < 86;
            float centerY = r.Y + r.Height / 2;
            float nameY = compact ? centerY - 9 : centerY - (active ? 26 : 17);
            TextIn(g, name, _fBold, TextColor, new RectangleF(r.X + 8, nameY, r.Width - 16, 18), StringAlignment.Center);
            if (compact) return;
            TextIn(g, role, _fTiny, Muted, new RectangleF(r.X + 8, nameY + 18, r.Width - 16, 16), StringAlignment.Center);
            if (active)
            {
                const string label = "İmleç Burada";
                float w = Measure(g, label, _fBadge) + 16;
                var badge = new RectangleF(r.X + (r.Width - w) / 2, nameY + 39, w, 17);
                FillRound(g, badge, 8.5f, Color.FromArgb(41, Accent));
                TextIn(g, label, _fBadge, Color.FromArgb(110, 231, 183), badge, StringAlignment.Center);
            }
        }

        // ------------------------------------------------------------------ Sağ panel
        private void DrawPanel(Graphics g, RectangleF r)
        {
            // Sekmeler
            var tabs = new RectangleF(r.X, r.Y, r.Width, 34);
            FillRound(g, tabs, 9, Bg, Border);
            string[] names = { "Bağlantı", "Ayarlar" };
            for (int i = 0; i < 2; i++)
            {
                int index = i;
                var tab = new RectangleF(tabs.X + 3 + i * (tabs.Width - 6) / 2, tabs.Y + 3, (tabs.Width - 6) / 2, tabs.Height - 6);
                if (_tab == i) FillRound(g, tab, 7, Surface2);
                TextIn(g, names[i], _fBold, _tab == i ? TextColor : Muted, tab, StringAlignment.Center);
                AddHit(tab, () => { _tab = index; Invalidate(); });
            }

            float y = r.Y + 46;
            if (_tab == 0) DrawConnectionTab(g, r.X, y, r.Width);
            else DrawSettingsTab(g, r.X, y, r.Width);
        }

        private float Card(Graphics g, float x, float y, float w, float h, string title)
        {
            FillRound(g, new RectangleF(x, y, w, h), 12, Surface, Border);
            Label(g,title, _fCard, Muted, x + 14, y + 13);
            return y + 38;
        }

        private void DrawConnectionTab(Graphics g, float x, float y, float w)
        {
            bool connected = _app.Net.IsConnected;
            bool locked = _app.Net.PinLocked;
            float h = 166 + (locked ? 40 : 0) + (connected ? 44 : 0);
            float cy = Card(g, x, y, w, h, "BAĞLANTI BİLGİLERİ");

            // Yerel IP
            List<string> ips = Network.GetLocalIPs();
            string ip = ips.Count > 0 ? ips[0] : "127.0.0.1";
            Label(g,"Yerel IP", _fBody, Muted, x + 14, cy + 4);
            float ipW = Measure(g, ip, _fMono) + 18;
            var ipRect = new RectangleF(x + w - 14 - ipW, cy, ipW, 24);
            FillRound(g, ipRect, 6, Bg, Border);
            TextIn(g, ip, _fMono, TextColor, ipRect, StringAlignment.Center);
            cy += 36;

            // PIN
            Label(g,"Eşleştirme PIN", _fBody, Muted, x + 14, cy + 6);
            var regen = new RectangleF(x + w - 14 - 28, cy, 28, 28);
            Button(g, regen, "↻", _fTitle, Bg, Border, Muted, () => _app.RegeneratePin());
            string pin = _app.Net.Pin ?? "";
            string pinText = pin.Length == 6 ? pin.Substring(0, 3) + " " + pin.Substring(3) : pin;
            float pinW = Measure(g, pinText, _fPin) + 22;
            var pinRect = new RectangleF(regen.X - 8 - pinW, cy, pinW, 28);
            FillRound(g, pinRect, 7, Color.FromArgb(26, Accent), Color.FromArgb(77, Accent));
            TextIn(g, pinText, _fPin, Color.FromArgb(110, 231, 183), pinRect, StringAlignment.Center);
            cy += 38;

            TextIn(g, "PIN yalnızca ilk eşleşmede gerekir. Eşleşen cihaz hatırlanır ve sonraki açılışlarda kendiliğinden bağlanır.",
                _fSmall, Muted, new RectangleF(x + 14, cy, w - 28, 48), StringAlignment.Near, true, StringAlignment.Near);
            cy += 54;

            if (locked)
            {
                TextIn(g, "Çok fazla hatalı deneme: eşleşme kısa süreliğine kilitlendi ve PIN yenilendi.",
                    _fSmall, Color.FromArgb(252, 165, 165), new RectangleF(x + 14, cy - 4, w - 28, 36), StringAlignment.Near, true, StringAlignment.Near);
                cy += 40;
            }
            if (connected)
            {
                Button(g, new RectangleF(x + 14, cy - 2, w - 28, 32), "Bağlantıyı Kes", _fBold,
                    Color.FromArgb(36, Danger), Color.FromArgb(115, Danger), Color.FromArgb(252, 165, 165), () => _app.Disconnect());
            }

            // Hatırlanan cihazlar
            y += h + 12;
            List<KeyValuePair<string, TrustRecord>> trusted = _app.Net.GetTrusted();
            const int maxRows = 4;
            int rows = Math.Min(trusted.Count, maxRows);
            float listH = trusted.Count == 0 ? 40 : rows * 46 + (trusted.Count > maxRows ? 20 : 0);
            cy = Card(g, x, y, w, 46 + listH, "HATIRLANAN CİHAZLAR");

            if (trusted.Count == 0)
            {
                TextIn(g, "Henüz eşleşmiş cihaz yok.", _fSmall, Muted, new RectangleF(x + 14, cy - 4, w - 28, 32), StringAlignment.Center);
                return;
            }
            PeerInfo peer = _app.Net.Peer;
            for (int i = 0; i < rows; i++)
            {
                string id = trusted[i].Key;
                TrustRecord rec = trusted[i].Value;
                var row = new RectangleF(x + 14, cy, w - 28, 40);
                FillRound(g, row, 8, Bg, Border);
                TextIn(g, string.IsNullOrEmpty(rec.Name) ? "Cihaz" : rec.Name, _fBold, TextColor, new RectangleF(row.X + 10, row.Y + 4, row.Width - 76, 17));
                bool isPeer = peer != null && peer.Id == id;
                TextIn(g, (rec.Platform == "darwin" ? "macOS" : rec.Platform == "linux" ? "Linux" : "Windows") + (isPeer ? " · Bağlı" : ""),
                    _fTiny, isPeer ? Color.FromArgb(110, 231, 183) : Muted, new RectangleF(row.X + 10, row.Y + 21, row.Width - 76, 15));
                Button(g, new RectangleF(row.Right - 56, row.Y + 9, 46, 22), "Unut", _fTiny, Color.Transparent, Border, Muted,
                    () => _app.ForgetDevice(id));
                cy += 46;
            }
            if (trusted.Count > maxRows)
                TextIn(g, "+" + (trusted.Count - maxRows) + " cihaz daha", _fTiny, Muted, new RectangleF(x + 14, cy - 4, w - 28, 18), StringAlignment.Center);
        }

        private void DrawSettingsTab(Graphics g, float x, float y, float w)
        {
            Settings s = _app.S;
            float cy = Card(g, x, y, w, 492, "AYARLAR");

            cy = ToggleRow(g, x, cy, w, "Ctrl ↔ Cmd Eşleme", "Kopyala/yapıştır kısayollarını Mac'e uyarla", s.SwapCtrlCmd, () => _app.SetSwapCtrlCmd(!s.SwapCtrlCmd));
            cy = ToggleRow(g, x, cy, w, "Ortak Pano", "Metin kopyala-yapıştır eşitleme", s.ClipboardSync, () => _app.SetClipboardSync(!s.ClipboardSync));
            cy = ToggleRow(g, x, cy, w, "Görsel ve Dosya Panosu", "Ekran görüntüsü, görsel ve tek dosya (16 MB)", s.ImageClipboard && s.ClipboardSync, () => _app.SetImageClipboard(!s.ImageClipboard));
            cy = ToggleRow(g, x, cy, w, "Köşe Koruması", "Ekran köşelerinde yanlışlıkla geçişi önle", s.CornerGuard, () => _app.SetCornerGuard(!s.CornerGuard));
            cy = ToggleRow(g, x, cy, w, "Tam Ekranda Bekle", "Oyun veya tam ekran video açıkken geçme", s.SkipFullscreen, () => _app.SetSkipFullscreen(!s.SkipFullscreen));
            cy = ToggleRow(g, x, cy, w, "Kısayolla Geçiş", "Ctrl + Alt + ok tuşu ile ekran değiştir", s.Hotkeys, () => _app.SetHotkeys(!s.Hotkeys));
            cy = ToggleRow(g, x, cy, w, "Açılışta Başlat", "Bilgisayar açılınca arka planda başlasın", s.LaunchAtLogin, () => _app.SetLaunchAtLogin(!s.LaunchAtLogin));

            cy += 6;
            cy = SliderRow(g, x, cy, w, "Fare Hassasiyeti", s.MouseSensitivity.ToString("0.0", CultureInfo.InvariantCulture) + "x",
                (float)((s.MouseSensitivity - 0.5) / 1.5), t => _app.SetMouseSensitivity(Math.Round((0.5 + t * 1.5) * 10) / 10));
            SliderRow(g, x, cy, w, "Kenar Gecikmesi", s.EdgeDelayMs.ToString(CultureInfo.InvariantCulture) + " ms",
                s.EdgeDelayMs / 250f, t => _app.SetEdgeDelay((int)(Math.Round(t * 10) * 25)));

            TextIn(g, "Geçit " + Application.ProductVersion + " · Windows", _fTiny, Color.FromArgb(120, 148, 163, 184),
                new RectangleF(x, y + 500, w, 18), StringAlignment.Center);
        }

        private float ToggleRow(Graphics g, float x, float y, float w, string name, string desc, bool on, Action click)
        {
            TextIn(g, name, _fBold, TextColor, new RectangleF(x + 14, y, w - 76, 17));
            TextIn(g, desc, _fTiny, Muted, new RectangleF(x + 14, y + 17, w - 76, 15));
            Toggle(g, x + w - 14 - 34, y + 7, on, click, new RectangleF(x + 8, y - 3, w - 16, 38));
            return y + 44;
        }

        private float SliderRow(Graphics g, float x, float y, float w, string name, string value, float t, Action<float> change)
        {
            t = Math.Max(0, Math.Min(1, t));
            Label(g,name, _fBody, TextColor, x + 14, y);
            TextIn(g, value, _fMono, Color.FromArgb(110, 231, 183), new RectangleF(x + w - 94, y - 1, 80, 17), StringAlignment.Far);
            var track = new RectangleF(x + 14 + 8, y + 28, w - 28 - 16, 4);
            FillRound(g, track, 2, Color.FromArgb(51, 65, 85));
            FillRound(g, new RectangleF(track.X, track.Y, track.Width * t, track.Height), 2, Accent);
            float knobX = track.X + track.Width * t;
            using (var brush = new SolidBrush(Color.White)) g.FillEllipse(brush, knobX - 7, track.Y - 5, 14, 14);
            using (var pen = new Pen(Accent, 2f)) g.DrawEllipse(pen, knobX - 7, track.Y - 5, 14, 14);
            AddHit(new RectangleF(track.X - 8, y + 18, track.Width + 16, 24), null,
                px => change(Math.Max(0, Math.Min(1, px))));
            return y + 54;
        }

        // ------------------------------------------------------------------ Fare / klavye
        private PointF ToLogical(Point p) => new PointF(p.X / _scale, p.Y / _scale);

        private Hit FindHit(PointF p)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Rect.Contains(p)) return _hits[i];
            return null;
        }

        private static float SliderValue(Hit hit, PointF p)
        {
            float inner = hit.Rect.Width - 16;
            return inner <= 0 ? 0 : (p.X - hit.Rect.X - 8) / inner;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = ToLogical(e.Location);

            if (_remoteRect.Contains(p))
            {
                _dragging = true;
                _grab = new PointF(p.X - _remoteRect.X, p.Y - _remoteRect.Y);
                _dragEdge = _app.S.Edge;
                _dragOffset = _app.S.Offset;
                Capture = true;
                Cursor = Cursors.SizeAll;
                Invalidate();
                return;
            }

            Hit hit = FindHit(p);
            if (hit == null) return;
            if (hit.Drag != null)
            {
                _slider = hit;
                Capture = true;
                hit.Drag(SliderValue(hit, p));
            }
            else
            {
                _pressed = hit;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = ToLogical(e.Location);

            if (_dragging)
            {
                LayoutFromPosition(p.X - _grab.X, p.Y - _grab.Y);
                Invalidate();
                return;
            }
            if (_slider != null)
            {
                _slider.Drag(SliderValue(_slider, p));
                return;
            }
            Cursor = _remoteRect.Contains(p) ? Cursors.SizeAll : FindHit(p) != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            PointF p = ToLogical(e.Location);
            Capture = false;

            if (_dragging)
            {
                _dragging = false;
                _app.SetLayout(_dragEdge, _dragOffset);
                Invalidate();
                return;
            }
            if (_slider != null)
            {
                _slider = null;
                return;
            }
            Hit pressed = _pressed;
            _pressed = null;
            if (pressed != null && pressed.Rect.Contains(p) && pressed.Click != null) pressed.Click();
        }

        // İmlecin bıraktığı konumdan en yakın kenarı ve o kenardaki hizayı hesapla
        private void LayoutFromPosition(float remoteLeft, float remoteTop)
        {
            float cx = remoteLeft + _remoteRect.Width / 2, cy = remoteTop + _remoteRect.Height / 2;
            float ndx = (cx - (_localRect.X + _localRect.Width / 2)) / ((_localRect.Width + _remoteRect.Width) / 2);
            float ndy = (cy - (_localRect.Y + _localRect.Height / 2)) / ((_localRect.Height + _remoteRect.Height) / 2);

            string edge = Math.Abs(ndx) >= Math.Abs(ndy) ? (ndx >= 0 ? "right" : "left") : (ndy >= 0 ? "bottom" : "top");
            bool vertical = App.IsVertical(edge);
            double offset = vertical ? (remoteTop - _localRect.Y) / _localRect.Height : (remoteLeft - _localRect.X) / _localRect.Width;

            // Mıknatıs: baştan hizalı, ortalı, sondan hizalı
            double L = vertical ? _app.LocalH : _app.LocalW, R = vertical ? _app.S.RemoteH : _app.S.RemoteW;
            foreach (double target in new[] { 0.0, (L - R) / (2 * L), (L - R) / L })
            {
                if (Math.Abs(offset - target) < Snap) { offset = target; break; }
            }
            _dragEdge = edge;
            _dragOffset = _app.ClampOffset(edge, offset);
        }

        // Klavyeyle yerleşim: kenar boyunca ok tuşları kaydırır, karşı yöndeki ok ekranı o kenara taşır
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            string dir = e.KeyCode == Keys.Right ? "right" : e.KeyCode == Keys.Left ? "left"
                : e.KeyCode == Keys.Up ? "top" : e.KeyCode == Keys.Down ? "bottom" : null;
            if (dir == null) return;
            e.Handled = true;
            string edge = _app.S.Edge;
            if (App.IsVertical(dir) == App.IsVertical(edge)) _app.SetLayout(dir, _app.S.Offset);
            else _app.SetLayout(edge, _app.S.Offset + (dir == "top" || dir == "left" ? -0.05 : 0.05));
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (Font font in new[] { _fBrand, _fTitle, _fBody, _fBold, _fSmall, _fTiny, _fBadge, _fMono, _fPin, _fCard })
                    font?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
