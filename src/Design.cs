using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Maru
{
    internal static class Design
    {
        internal static readonly Color Ink = Color.FromArgb(25, 31, 40);
        internal static readonly Color Gray = Color.FromArgb(78, 89, 104);
        internal static readonly Color Hint = Color.FromArgb(108, 119, 135);
        internal static readonly Color Blue = Color.FromArgb(35, 118, 247);
        internal static readonly Color Light = Color.FromArgb(243, 246, 250);
        internal static readonly Color Line = Color.FromArgb(228, 233, 240);
        internal static readonly Image Folder = Picture("folder"), Login = Picture("login");
        private static readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();
        private static readonly PrivateFontCollection family = new PrivateFontCollection();
        private static readonly List<IntPtr> buffers = new List<IntPtr>();
        private static readonly List<IntPtr> handles = new List<IntPtr>();
        private static readonly FontFamily face = LoadFont();

        [DllImport("gdi32.dll")]
        private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint length, IntPtr reserved, ref uint count);
        [DllImport("gdi32.dll")]
        private static extern bool RemoveFontMemResourceEx(IntPtr handle);

        internal static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        private static Image Picture(string name)
        {
            using (Stream stream = Resource(name))
            using (Image original = Image.FromStream(stream)) return new Bitmap(original);
        }

        private static FontFamily LoadFont()
        {
            // Keep the buffers alive for GDI+ and register the same faces privately for native Win32 controls.
            AppDomain.CurrentDomain.ProcessExit += delegate {
                foreach (Font font in fonts.Values) font.Dispose();
                family.Dispose();
                foreach (IntPtr handle in handles) RemoveFontMemResourceEx(handle);
                foreach (IntPtr data in buffers) Marshal.FreeCoTaskMem(data);
            };
            try {
                foreach (string name in new[] { "regular", "bold" }) {
                    byte[] bytes;
                    using (var stream = Resource(name))
                    using (var reader = new BinaryReader(stream)) bytes = reader.ReadBytes((int)stream.Length);
                    IntPtr data = Marshal.AllocCoTaskMem(bytes.Length);
                    buffers.Add(data);
                    Marshal.Copy(bytes, 0, data, bytes.Length);
                    uint count = 0;
                    IntPtr handle = AddFontMemResourceEx(data, (uint)bytes.Length, IntPtr.Zero, ref count);
                    if (handle == IntPtr.Zero) return new FontFamily("Malgun Gothic");
                    handles.Add(handle);
                    family.AddMemoryFont(data, bytes.Length);
                }
                return family.Families[0];
            } catch { return new FontFamily("Malgun Gothic"); }
        }

        internal static Font Type(int pixels, bool bold = false)
        {
            int key = bold ? -pixels : pixels;
            if (!fonts.ContainsKey(key))
                fonts[key] = new Font(face, pixels * 0.75f, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            return fonts[key];
        }

        internal static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Max(1, Math.Min(Math.Min(r.Width, r.Height), radius * 2));
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void Fill(Graphics g, RectangleF rect, float radius, Color color)
        {
            using (var path = Round(rect, radius))
            using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        }

        internal static void Glyph(Graphics g, string icon, RectangleF area, Color color)
        {
            if (icon == "login") {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(Login, area);
                return;
            }
            var state = g.Save();
            g.TranslateTransform(area.X, area.Y);
            g.ScaleTransform(area.Width / 24f, area.Height / 24f);
            using (var pen = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color)) {
                switch (icon) {
                    case "bolt":
                        g.DrawPolygon(pen, new[] { new Point(14,2), new Point(5,14), new Point(11,14), new Point(10,22),
                            new Point(19,10), new Point(13,10) }); break;
                    case "copy":
                        g.DrawRectangle(pen, 8, 8, 12, 13);
                        g.DrawLines(pen, new[] { new Point(5,16), new Point(4,16), new Point(4,3), new Point(16,3), new Point(16,5) });
                        break;
                    case "monitor":
                        g.DrawRectangle(pen, 3, 4, 18, 13);
                        g.DrawLine(pen, 12, 17, 12, 20);
                        g.DrawLine(pen, 8, 20, 16, 20);
                        break;
                    case "terminal":
                        g.DrawRectangle(pen, 2, 4, 20, 16);
                        g.DrawLines(pen, new[] { new Point(6,9), new Point(9,12), new Point(6,15) });
                        g.DrawLine(pen, 12, 15, 17, 15);
                        break;
                    case "sidebar":
                        g.DrawRectangle(pen, 3, 4, 18, 16);
                        g.DrawLine(pen, 9, 4, 9, 20);
                        break;
                    case "more":
                        g.FillEllipse(brush, 4, 10.5f, 3, 3);
                        g.FillEllipse(brush, 10.5f, 10.5f, 3, 3);
                        g.FillEllipse(brush, 17, 10.5f, 3, 3);
                        break;
                    case "search":
                        g.DrawEllipse(pen, 4, 4, 12, 12); g.DrawLine(pen, 14, 14, 21, 21); break;
                    case "file":
                        g.DrawLines(pen, new[] { new Point(5,2), new Point(14,2), new Point(19,7), new Point(19,22), new Point(5,22), new Point(5,2) });
                        g.DrawLine(pen, 9, 12, 15, 12); g.DrawLine(pen, 9, 16, 14, 16); break;
                    case "plus": g.DrawLine(pen, 5, 12, 19, 12); g.DrawLine(pen, 12, 5, 12, 19); break;
                    case "check": g.DrawLines(pen, new[] { new Point(4, 12), new Point(10, 18), new Point(20, 6) }); break;
                    case "folder":
                        g.DrawLines(pen, new[] { new Point(3, 6), new Point(3, 18), new Point(4, 19), new Point(20, 19),
                            new Point(21, 18), new Point(21, 9), new Point(20, 8), new Point(12, 8), new Point(9, 5), new Point(4, 5), new Point(3, 6) });
                        break;
                    case "pulse":
                        g.DrawLines(pen, new[] { new Point(2, 12), new Point(7, 12), new Point(10, 4), new Point(14, 20), new Point(17, 12), new Point(22, 12) });
                        break;
                    case "new":
                        g.DrawLines(pen, new[] { new Point(12, 5), new Point(5, 5), new Point(4, 6), new Point(4, 19), new Point(5, 20), new Point(18, 20), new Point(19, 19), new Point(19, 12) });
                        g.DrawPolygon(pen, new[] { new Point(10, 11), new Point(18, 3), new Point(21, 6), new Point(13, 14), new Point(9, 15) });
                        break;
                    case "person": g.DrawEllipse(pen, 8, 3, 8, 8); g.DrawArc(pen, 4, 14, 16, 13, 185, 170); break;
                    case "down": g.DrawLines(pen, new[] { new Point(6, 9), new Point(12, 15), new Point(18, 9) }); break;
                    case "send":
                        pen.Width = 2.4f;
                        g.DrawLine(pen, 12, 20, 12, 5);
                        g.DrawLines(pen, new[] { new Point(5, 12), new Point(12, 5), new Point(19, 12) }); break;
                    case "stop": Fill(g, new RectangleF(5, 5, 14, 14), 2.5f, color); break;
                    case "mark":
                        pen.Width = 2.7f;
                        g.DrawLines(pen, new[] { new Point(4, 16), new Point(7, 7), new Point(12, 15), new Point(17, 7), new Point(20, 16) }); break;
                }
            }
            g.Restore(state);
        }
    }

    // Retain native keyboard navigation, scrolling, tooltips and checked accessibility state.
    internal sealed class ModelItem : ToolStripMenuItem
    {
        private readonly Model model;
        private readonly int unit;
        private int Px(int n) { return (int)Math.Round(n * unit / 96f); }

        internal ModelItem(Model entry, bool current, int dpi)
        {
            model = entry;
            unit = dpi;
            AutoSize = false;
            Size = new Size(Px(348), Px(56));
            Text = entry.Label.Replace("&", "&&");
            Checked = current;
            AccessibleName = entry.Label;
            AccessibleDescription = ToolTipText = entry.Id + "\n" + entry.Description +
                (entry.Speeds.Count == 0 ? "" : "\n" + String.Join(" · ", entry.Speeds.ConvertAll(Model.SpeedName)));
            Padding = new Padding(Px(6), Px(17), Px(6), Px(17));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            if (Selected || Checked)
                Design.Fill(g, new RectangleF(Px(3), Px(2), Width - Px(6), Height - Px(4)), Px(9),
                    Selected ? Color.FromArgb(228, 239, 255) : Design.Light);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            int y = (Height - Px(41)) / 2;
            int w = Math.Max(1, Width - Px(60));
            string description = String.IsNullOrWhiteSpace(model.Description) ? model.Id : model.Description;
            if (model.Speeds.Count > 0) description = String.Join(" · ", model.Speeds.ConvertAll(Model.SpeedName)) + "    " + description;
            TextRenderer.DrawText(g, model.Label, Design.Type(15, true), new Rectangle(Px(16), y, w, Px(22)),
                Checked ? Design.Blue : Design.Ink, flags);
            TextRenderer.DrawText(g, description, Design.Type(13), new Rectangle(Px(16), y + Px(22), w, Px(19)), Design.Gray, flags);
            if (Checked) Design.Glyph(g, "check", new RectangleF(Width - Px(37), (Height - Px(20)) / 2, Px(20), Px(20)), Design.Blue);
        }
    }

    internal sealed class SoftButton : Button
    {
        internal string Symbol, Tone;
        internal bool Chevron;
        private bool hover, pressed;

        internal SoftButton(string label, string icon = "", string tone = "plain")
        {
            Text = label;
            Symbol = icon;
            Tone = tone;
            Font = Design.Type(15, true);
            BackColor = Color.White;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = g.DpiX / 96f;
            Color fill = Tone == "black" ? Color.FromArgb(20, 20, 22) : Tone == "blue" ? Design.Blue :
                Tone == "light" ? Design.Light : BackColor;
            Color ink = Tone == "black" || Tone == "blue" ? Color.White : Design.Gray;
            if (Enabled && hover) fill = Tone == "plain" ? Design.Light : ControlPaint.Dark(fill, pressed ? 0.12f : 0.03f);
            if (!Enabled) {
                fill = Tone == "blue" ? Color.FromArgb(175, 204, 248) : Design.Light;
                ink = Tone == "blue" ? Color.White : Design.Hint;
            }
            if (Tone == "warning") {
                fill = Enabled && hover ? Color.FromArgb(255, 225, 214) : Color.FromArgb(255, 241, 235);
                ink = Color.FromArgb(168, 51, 21);
            }
            float radius = Tone == "black" || Width == Height ? Height / 2f : 11 * scale;
            Design.Fill(g, new RectangleF(0, 0, Width - 1, Height - 1), radius, fill);
            int icon = Symbol == "" ? 0 : (int)((Symbol == "send" || Symbol == "stop" || Symbol == "login" ? 22 : 19) * scale);
            int gap = icon > 0 && Text != "" ? (int)(7 * scale) : 0;
            int arrow = Chevron ? (int)(19 * scale) : 0;
            int natural = Text == "" ? 0 : TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int label = Math.Max(0, Math.Min(natural, Width - icon - gap - arrow - (int)(18 * scale)));
            int x = (Width - icon - gap - label - arrow) / 2;
            if (icon > 0) Design.Glyph(g, Symbol, new RectangleF(x, (Height - icon) / 2f, icon, icon), ink);
            x += icon + gap;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, label, Height), ink,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Chevron) Design.Glyph(g, "down", new RectangleF(x + label + 4 * scale, (Height - 15 * scale) / 2, 15 * scale, 15 * scale), ink);
            if (Focused && ShowFocusCues) {
                using (var path = Design.Round(new RectangleF(2, 2, Width - 5, Height - 5), radius))
                using (var pen = new Pen(Tone == "blue" || Tone == "black" ? Color.White : Design.Blue, 1.5f)) g.DrawPath(pen, path);
            }
        }
    }

    internal sealed class PromptBox : TextBox
    {
        internal bool Composing { get; private set; }

        protected override void WndProc(ref Message message)
        {
            // Let the IME finish composing Korean text before Enter can submit a request.
            if (message.Msg == 0x010D) Composing = true; // WM_IME_STARTCOMPOSITION
            if (message.Msg == 0x010E || message.Msg == 0x0008) Composing = false;
            base.WndProc(ref message);
        }
    }

    internal sealed class Composer : Panel
    {
        internal Composer()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float scale = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var card = new RectangleF(14 * scale, 11 * scale, Width - 28 * scale, Height - 29 * scale);
            for (int i = 12; i >= 1; i--) {
                var shadow = card;
                shadow.Inflate(i * scale, i * scale);
                shadow.Offset(0, 4 * scale);
                Design.Fill(g, shadow, (21 + i) * scale, Color.FromArgb(i > 8 ? 1 : 2, 36, 66, 105));
            }
            Design.Fill(g, card, 21 * scale, Color.White);
            using (var border = Design.Round(card, 21 * scale))
            using (var pen = new Pen(ContainsFocus ? Color.FromArgb(120, 171, 248) : Color.FromArgb(220, 226, 234), scale))
                g.DrawPath(pen, border);
        }
    }
}
