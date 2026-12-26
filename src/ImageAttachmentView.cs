using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Maru
{
    internal static class ClipboardImageSize
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBitmap
        {
            public int Type, Width, Height, BytesPerRow;
            public ushort Planes, BitsPerPixel;
            public IntPtr Pixels;
        }

        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint previous);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("gdi32.dll", EntryPoint = "GetObjectW", ExactSpelling = true)]
        private static extern int GetBitmapInfo(IntPtr bitmap, int size, out NativeBitmap info);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr handle);

        // Standard screenshots expose a DIB header or an HBITMAP. Reject oversized captures
        // before WinForms copies pixel data into this 32-bit process. Leave OLE-only formats to WinForms.
        internal static void Check()
        {
            if (!OpenClipboard(IntPtr.Zero)) throw new IOException("클립보드가 사용 중입니다. 잠시 뒤 다시 붙여 넣으세요.");
            try {
                uint format = 0;
                while ((format = EnumClipboardFormats(format)) != 0) {
                    if (format != 2 && format != 8 && format != 17) continue; // CF_BITMAP, CF_DIB, CF_DIBV5
                    IntPtr handle = GetClipboardData(format);
                    if (handle == IntPtr.Zero) continue;
                    if (format == 2) {
                        NativeBitmap info;
                        if (GetBitmapInfo(handle, Marshal.SizeOf(typeof(NativeBitmap)), out info) <= 0) continue;
                        ChatImage.CheckSize(info.Width, Math.Abs((long)info.Height));
                        return;
                    }
                    if (GlobalSize(handle).ToUInt64() < 12) continue;
                    IntPtr data = GlobalLock(handle);
                    if (data == IntPtr.Zero) continue;
                    try {
                        int header = Marshal.ReadInt32(data);
                        if (header == 12) {
                            ChatImage.CheckSize((ushort)Marshal.ReadInt16(data, 4), (ushort)Marshal.ReadInt16(data, 6));
                            return;
                        }
                        if (header >= 40) {
                            ChatImage.CheckSize(Marshal.ReadInt32(data, 4), Math.Abs((long)Marshal.ReadInt32(data, 8)));
                            return;
                        }
                    } finally { GlobalUnlock(handle); }
                }
            } finally { CloseClipboard(); }
        }
    }

    // Only the small preview is retained as a GDI object while the draft is open.
    internal sealed class ImageAttachmentChip : Button
    {
        private ChatImage image;
        private Bitmap preview;
        internal ChatImage Attachment { get { return image; } }

        internal ImageAttachmentChip()
        {
            Visible = false;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            Font = Design.Type(13);
            AccessibleName = "이미지 첨부 제거";
            BackColor = Color.White;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void SetImage(ChatImage value)
        {
            if (Object.ReferenceEquals(image, value)) return;
            if (preview != null) { preview.Dispose(); preview = null; }
            image = value;
            AccessibleDescription = value == null ? "" : value.Name + " · " + value.Width + " × " + value.Height + " · 눌러서 첨부 제거";
            if (value != null) {
                // The source has already passed size checks and has been normalized.
                using (var stream = new MemoryStream(value.Bytes, false))
                using (var source = System.Drawing.Image.FromStream(stream)) {
                    double ratio = Math.Min(64.0 / source.Width, 38.0 / source.Height);
                    preview = new Bitmap(Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
                    using (var g = Graphics.FromImage(preview)) {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(source, 0, 0, preview.Width, preview.Height);
                    }
                }
            }
            Visible = value != null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.White);
            if (image == null) return;
            float scale = g.DpiX / 96f;
            int pad = (int)(8 * scale), thumb = (int)(36 * scale), close = (int)(19 * scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Design.Fill(g, new RectangleF(0, 0, Width - 1, Height - 1), 7 * scale, Design.Light);
            if (preview != null) {
                double zoom = Math.Min((double)thumb / preview.Width, (double)Math.Max(1, Height - 6) / preview.Height);
                int w = Math.Max(1, (int)(preview.Width * zoom)), h = Math.Max(1, (int)(preview.Height * zoom));
                g.DrawImage(preview, pad + (thumb - w) / 2, (Height - h) / 2, w, h);
            }
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(g, image.Name, Font, new Rectangle(pad * 2 + thumb, 0,
                Math.Max(1, Width - pad * 3 - thumb - close), Height), Design.Gray, flags | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, "×", Design.Type(16), new Rectangle(Width - pad - close, 0, close, Height),
                Enabled ? Design.Gray : Design.Hint, flags | TextFormatFlags.HorizontalCenter);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && preview != null) { preview.Dispose(); preview = null; }
            base.Dispose(disposing);
        }
    }
}
