using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MicFixer.V6
{
    // Design tokens sampled from andreacastagna.info. Fonts are private to this
    // process and embedded in the executable; no download or installation at run time.
    internal static class Theme
    {
        internal static readonly Color Background = ColorTranslator.FromHtml("#060914");
        internal static readonly Color Card = ColorTranslator.FromHtml("#0c1021");
        internal static readonly Color Input = ColorTranslator.FromHtml("#151a30");
        internal static readonly Color Line = ColorTranslator.FromHtml("#2e3470");
        internal static readonly Color Text = ColorTranslator.FromHtml("#e6fff6");
        internal static readonly Color Muted = ColorTranslator.FromHtml("#9db4ad");
        internal static readonly Color Mint = ColorTranslator.FromHtml("#00ffa3");
        internal static readonly Color Pink = ColorTranslator.FromHtml("#ff2e88");
        internal static readonly Color Amber = ColorTranslator.FromHtml("#ffce73");
        internal static readonly Color Red = ColorTranslator.FromHtml("#ff698c");
        internal static readonly Color Blue = ColorTranslator.FromHtml("#a5b4fc");
        private static readonly PrivateFontCollection fonts = new PrivateFontCollection();
        private static readonly List<IntPtr> memory = new List<IntPtr>(), registrations = new List<IntPtr>();
        private static FontFamily mono = new FontFamily("Consolas"), display = new FontFamily("Segoe UI");
        [DllImport("gdi32.dll")] private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint size, IntPtr reserved, ref uint count);
        [DllImport("gdi32.dll")] private static extern bool RemoveFontMemResourceEx(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
        static Theme()
        {
            Assembly assembly = typeof(Theme).Assembly;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (!name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                using (Stream stream = assembly.GetManifestResourceStream(name))
                {
                    byte[] bytes = new byte[stream.Length]; int offset = 0, read;
                    while ((read = stream.Read(bytes, offset, bytes.Length - offset)) > 0) offset += read;
                    IntPtr pointer = Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes, 0, pointer, bytes.Length);
                    memory.Add(pointer); fonts.AddMemoryFont(pointer, bytes.Length);
                    uint count = 0; registrations.Add(AddFontMemResourceEx(pointer, (uint)bytes.Length, IntPtr.Zero, ref count));
                }
            }
            foreach (FontFamily family in fonts.Families)
            {
                if (family.Name == "IBM Plex Mono") { mono.Dispose(); mono = family; }
                else if (family.Name == "Space Grotesk") { display.Dispose(); display = family; }
            }
        }
        internal static Font Font(float size, bool bold = false) { return new Font(mono, size, bold ? FontStyle.Bold : FontStyle.Regular); }
        internal static Font Display(float size, bool bold = true) { return new Font(display, size, bold ? FontStyle.Bold : FontStyle.Regular); }
        internal static TerminalButton Button(string text, bool primary) { return new TerminalButton { Text = text, Primary = primary }; }
        internal static Label Label(string text, float size, Color color, bool bold = false)
        { return new Label { Text = text, Font = Font(size, bold), ForeColor = color, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }; }
        internal static Icon Icon()
        {
            using (var bitmap = new Bitmap(48, 48))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                using (var ink = new SolidBrush(Mint))
                using (var border = new Pen(Mint, 2))
                {
                    g.Clear(Background); g.DrawRectangle(border, 2, 2, 43, 43);
                    g.FillRectangle(ink, 19, 10, 10, 19);
                    g.DrawArc(border, 13, 18, 22, 18, 0, 180);
                    g.DrawLine(border, 24, 35, 24, 40); g.DrawLine(border, 17, 40, 31, 40);
                }
                IntPtr handle = bitmap.GetHicon();
                try { using (Icon temporary = System.Drawing.Icon.FromHandle(handle)) return (Icon)temporary.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
        // Called only after Application.Run and all Forms have been disposed.
        internal static void Shutdown()
        {
            fonts.Dispose();
            foreach (IntPtr handle in registrations) if (handle != IntPtr.Zero) RemoveFontMemResourceEx(handle);
            foreach (IntPtr pointer in memory) Marshal.FreeHGlobal(pointer);
            registrations.Clear(); memory.Clear();
        }
    }

    internal class TerminalButton : Button
    {
        internal bool Primary;
        private bool hover;
        internal TerminalButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Font = Theme.Font(9, true); Height = 40; Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
            BackColor = Theme.Background; ForeColor = Theme.Text; UseVisualStyleBackColor = false;
            Margin = new Padding(0, 0, 10, 0);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill = Primary && Enabled ? Theme.Mint : hover && Enabled ? Theme.Input : Theme.Background;
            Color color = !Enabled ? Color.FromArgb(95, 113, 118) : Primary ? Theme.Background : Theme.Text;
            e.Graphics.Clear(fill);
            using (var pen = new Pen(Focused || hover || Primary ? Theme.Mint : Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(4, 4, Width - 8, Height - 8), color, fill);
        }
    }

    internal sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Input; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Input; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Input; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Input; } }
        public override Color MenuItemSelected { get { return Theme.Line; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.Mint; } }
    }

    internal sealed class DevicePicker : TerminalButton
    {
        internal readonly List<DeviceChoice> Items = new List<DeviceChoice>();
        private int selected = -1;
        private ContextMenuStrip menu;
        internal event EventHandler SelectedIndexChanged;
        internal object SelectedItem { get { return selected >= 0 && selected < Items.Count ? Items[selected] : null; } }
        internal int SelectedIndex
        {
            get { return selected; }
            set { selected = value; Text = SelectedItem == null ? "Seleziona microfono" : ((DeviceChoice)SelectedItem).Name; Invalidate(); if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty); }
        }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (menu == null) menu = new ContextMenuStrip { BackColor = Theme.Input, ForeColor = Theme.Text, Font = Font, ShowImageMargin = false,
                Renderer = new ToolStripProfessionalRenderer(new MenuColors()) };
            while (menu.Items.Count > 0) { ToolStripItem previous = menu.Items[0]; menu.Items.RemoveAt(0); previous.Dispose(); }
            for (int i = 0; i < Items.Count; i++)
            {
                int index = i;
                var item = new ToolStripMenuItem((i == selected ? "> " : "  ") + Items[i].Name) { ForeColor = Theme.Text, Padding = new Padding(8, 6, 8, 6) };
                item.Click += (sender, args) => SelectedIndex = index; menu.Items.Add(item);
            }
            menu.Show(this, new Point(0, Height));
        }
        protected override void Dispose(bool disposing) { if (disposing && menu != null) { menu.Dispose(); menu = null; } base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Input);
            using (var border = new Pen(Focused ? Theme.Mint : Theme.Line)) e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(12, 0, Width - 40, Height), Enabled ? Theme.Text : Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, "v", Font, new Rectangle(Width - 29, 0, 20, Height), Theme.Mint, TextFormatFlags.VerticalCenter);
        }
    }

    internal sealed class TargetPicker : UserControl
    {
        private readonly TextBox input = new TextBox();
        private decimal current = 100;
        internal decimal Minimum = 0, Maximum = 100;
        internal event EventHandler ValueChanged;
        internal decimal Value
        {
            get { ValidateInput(); return current; }
            set { decimal next = Math.Min(Maximum, Math.Max(Minimum, value)); bool changed = next != current; current = next;
                input.Text = current.ToString("0", CultureInfo.InvariantCulture); if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
        }
        internal TargetPicker()
        {
            BackColor = Theme.Input; Padding = new Padding(1); Height = 40;
            var minus = Theme.Button("-", false); var plus = Theme.Button("+", false);
            minus.Dock = DockStyle.Left; plus.Dock = DockStyle.Right; minus.Width = plus.Width = 29;
            minus.AccessibleName = "Riduci target"; plus.AccessibleName = "Aumenta target";
            input.BorderStyle = BorderStyle.None; input.BackColor = Theme.Input; input.ForeColor = Theme.Text;
            input.Font = Theme.Font(12, true); input.TextAlign = HorizontalAlignment.Center; input.Text = "100";
            input.MaxLength = 3; input.AccessibleName = "Volume target percentuale";
            input.TextChanged += (s, e) => { if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); };
            Controls.Add(input); Controls.Add(minus); Controls.Add(plus);
            Resize += (s, e) => input.SetBounds(31, Math.Max(2, (Height - input.PreferredHeight) / 2), Math.Max(30, Width - 62), input.PreferredHeight);
            minus.Click += (s, e) => Value = Value - 1; plus.Click += (s, e) => Value = Value + 1;
            input.Leave += (s, e) => ValidateInput();
            input.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { ValidateInput(); e.SuppressKeyPress = true; } };
        }
        private void ValidateInput() { decimal value; Value = Decimal.TryParse(input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : current; }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); }
    }

    internal sealed class FramePanel : Panel
    {
        internal FramePanel() { DoubleBuffered = true; BackColor = Theme.Card; }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); }
    }

    internal sealed class StatusCard : Control
    {
        internal float Volume = Single.NaN, Target = 100;
        internal string Heading = "Collegamento...", Device = "Predefiniti Windows", Note = "Il mute resta sotto il tuo controllo.";
        internal long Corrections, Drops;
        internal Color Accent = Theme.Mint;
        internal bool Effects = true, Compact;
        internal int Flash;
        internal readonly Queue<float> History = new Queue<float>();
        private readonly Font big = Theme.Display(76), compactValue = Theme.Display(52), title = Theme.Display(21), body = Theme.Font(9), small = Theme.Font(8), ascii = Theme.Font(7);
        private string renderedState;
        private Bitmap art;
        private int artColor;
        internal StatusCard() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Theme.Background; Dock = DockStyle.Fill; AccessibleRole = AccessibleRole.StaticText; }
        internal void Sample(float value) { if (!Single.IsNaN(value)) { History.Enqueue(value); while (History.Count > 60) History.Dequeue(); } }
        internal void ClearHistory() { History.Clear(); }
        internal void RefreshIfChanged()
        {
            int historyHash = 17; foreach (float sample in History) unchecked { historyHash = historyHash * 31 + sample.GetHashCode(); }
            string state = String.Join("|", new object[] { Volume, Target, Heading, Device, Note, Corrections, Drops, Accent.ToArgb(), Effects, Flash, Compact, Compact ? 0 : historyHash });
            if (state == renderedState) return;
            renderedState = state; Invalidate();
        }
        private void DrawAscii(Graphics g, RectangleF frame)
        {
            if (art == null || artColor != Accent.ToArgb())
            {
                if (art != null) art.Dispose(); artColor = Accent.ToArgb(); art = new Bitmap(230, 174);
                using (Graphics ink = Graphics.FromImage(art))
                {
                    ink.Clear(Theme.Background); ink.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    for (int row = 0; row < 19; row++) for (int column = 0; column < 35; column++)
                    {
                        double x = (column - 17) / 6.0, y = (row - 8) / 6.0;
                        bool capsule = Math.Abs(x) < .73 && y > -1.15 && y < .5;
                        bool arc = Math.Abs(x) > .95 && Math.Abs(x) < 1.2 && y > -.35 && y < .65 || y >= .65 && y < .83 && Math.Abs(x) < 1.15;
                        bool stand = Math.Abs(x) < .18 && y > .8 && y < 1.4 || y >= 1.4 && y < 1.58 && Math.Abs(x) < .7;
                        char glyph = capsule ? (row + column) % 3 == 0 ? '#' : '+' : arc || stand ? '*' : (column * 7 + row * 13) % 31 == 0 ? '.' : ' ';
                        if (glyph == ' ') continue;
                        Color color = capsule || arc || stand ? Color.FromArgb(120 + (row * 9 + column * 3) % 130, Accent) : Theme.Line;
                        using (var brush = new SolidBrush(color)) ink.DrawString(glyph.ToString(), ascii, brush, column * 6.4f, row * 9);
                    }
                }
            }
            g.DrawImage(art, frame.X + (frame.Width - 230) / 2, frame.Y + 35, 230, 164);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); Graphics g = e.Graphics; float scale = DeviceDpi / 96f;
            g.ScaleTransform(scale, scale); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float w = Width / scale, h = Height / scale, split = w * .65f;
            if (Compact)
            {
                using (var border = new Pen(Flash > 0 && Effects ? Accent : Theme.Line))
                using (var text = new SolidBrush(Theme.Text))
                using (var dim = new SolidBrush(Theme.Muted))
                using (var accent = new SolidBrush(Accent))
                {
                    g.DrawRectangle(border, 0, 0, w - 1, h - 1);
                    g.DrawString((Single.IsNaN(Volume) ? "--" : Volume.ToString("0")) + "%", compactValue, text, 12, 20);
                    g.DrawString("TARGET / " + Target.ToString("0") + "%", small, dim, 22, h - 27);
                    g.DrawString("> " + Heading.ToUpperInvariant(), small, accent, 240, 17);
                    g.DrawString(Device, body, text, new RectangleF(240, 46, w - 260, 37));
                    g.DrawString(Note, small, dim, new RectangleF(240, 87, w - 260, 30));
                    g.DrawString(Corrections + " CORREZIONI / " + Drops + " CALI", small, accent, 240, h - 27);
                }
                return;
            }
            RectangleF left = new RectangleF(0, 0, split - 10, h - 1), right = new RectangleF(split + 8, 0, w - split - 9, h - 1);
            using (var border = new Pen(Flash > 0 && Effects ? Accent : Theme.Line))
            using (var text = new SolidBrush(Theme.Text))
            using (var dim = new SolidBrush(Theme.Muted))
            using (var accent = new SolidBrush(Accent))
            {
                g.DrawRectangle(border, left.X, left.Y, left.Width, left.Height);
                g.DrawRectangle(border, right.X, right.Y, right.Width, right.Height);
                g.DrawString("> " + Heading.ToUpperInvariant(), small, accent, 22, 18);
                string value = Single.IsNaN(Volume) ? "--" : Volume.ToString("0", CultureInfo.InvariantCulture);
                g.DrawString(value, big, text, 14, 37);
                float percentX = 20 + g.MeasureString(value, big).Width;
                g.DrawString("%", title, accent, Math.Min(percentX, left.Width - 56), 100);
                g.DrawString("TARGET / " + Target.ToString("0") + "%", small, dim, left.Width - 132, 67);
                for (int i = 0; i < 14; i++)
                {
                    float x = left.Width - 132 + i * 7;
                    using (var led = new SolidBrush(!Single.IsNaN(Volume) && i < Volume * .14f ? Accent : Theme.Line)) g.FillRectangle(led, x, 91, 4, 25);
                }
                g.DrawString(Device, body, text, new RectangleF(22, 157, left.Width - 42, 38));
                g.DrawString(Note, small, dim, new RectangleF(22, 201, left.Width - 42, 34));
                g.DrawLine(border, 22, h - 50, left.Width - 22, h - 50);
                g.DrawString(Corrections.ToString("00") + " CORREZIONI", small, accent, 22, h - 32);
                g.DrawString(Drops.ToString("00") + " CALI", small, dim, 177, h - 32);
                g.DrawString("./MICROPHONE", small, dim, right.X + 16, 17);
                if (Effects) DrawAscii(g, right); else g.DrawString("[ MIC ]", title, accent, right.X + 55, 85);
                g.DrawLine(border, right.X + 16, 209, right.Right - 16, 209);
                g.DrawString("ULTIME LETTURE", small, dim, right.X + 16, 224);
                if (History.Count > 1)
                {
                    float[] values = History.ToArray(); var points = new PointF[values.Length];
                    for (int i = 0; i < values.Length; i++) points[i] = new PointF(right.X + 17 + i * (right.Width - 34) / Math.Max(1, values.Length - 1), h - 17 - values[i] * .22f);
                    using (var line = new Pen(Accent, 1.4f)) g.DrawLines(line, points);
                }
            }
        }
        internal void UpdateAccessibleName() { string name = Heading + ". Volume " + (Single.IsNaN(Volume) ? "non disponibile" : Volume.ToString("0") + "%") + ". " + Device + ". " + Note; if (AccessibleName != name) AccessibleName = name; }
        protected override void Dispose(bool disposing)
        { if (disposing) { if (art != null) { art.Dispose(); art = null; } big.Dispose(); compactValue.Dispose(); title.Dispose(); body.Dispose(); small.Dispose(); ascii.Dispose(); } base.Dispose(disposing); }
    }
}
