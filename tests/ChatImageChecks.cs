using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Maru
{
    internal static class ChatImageChecks
    {
        private static bool Rejects(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }

        private static bool HasPixels(ChatImage image, bool exact)
        {
            using (var stream = new MemoryStream(image.Bytes))
            using (var stored = new Bitmap(stream)) {
                Color ink = stored.GetPixel(stored.Width / 4, stored.Height / 2);
                Color paper = stored.GetPixel(3 * stored.Width / 4, stored.Height / 2);
                return ink.B > 180 && ink.R < 40 && (!exact || (ink.B == 255 && ink.R == 0)) &&
                    paper.R > 245 && paper.G > 245 && paper.B > 245 && stored.Width == image.Width && stored.Height == image.Height;
            }
        }

        internal static void Run(string root)
        {
            string folder = Path.Combine(root, "이미지 변환 시험");
            Directory.CreateDirectory(folder);
            string png = Path.Combine(folder, "오류 화면.PNG");
            string jpeg = Path.Combine(folder, "사진.JPEG");
            using (var source = new Bitmap(160, 100)) {
                using (var g = Graphics.FromImage(source)) {
                    g.Clear(Color.Transparent);
                    g.FillRectangle(Brushes.Blue, 0, 0, 80, 100);
                }
                source.Save(png, ImageFormat.Png);
                ChatImage pasted = ChatImage.FromClipboardImage(source);
                Checks.Assert(pasted.MimeType == "image/png" && HasPixels(pasted, true) && source.Width == 160,
                    "pasted screenshot retains visible pixels, flattens transparency and does not dispose clipboard bitmap");
                using (var g = Graphics.FromImage(source)) g.FillRectangle(Brushes.White, 80, 0, 80, 100);
                source.Save(jpeg, ImageFormat.Jpeg);
            }
            ChatImage picked = ChatImage.FromFile(png);
            Checks.Assert(ChatImage.IsSupportedFile(png) && picked.Bytes.Length <= ChatImage.MaxBytes &&
                picked.MimeType == "image/png" && picked.Name == "오류 화면.PNG" && HasPixels(picked, true),
                "PNG file attachment retains screenshot colors and carries only the leaf name");
            ChatImage photo = ChatImage.FromFile(jpeg);
            Checks.Assert(ChatImage.IsSupportedFile(jpeg) && photo.MimeType == "image/jpeg" && HasPixels(photo, false),
                "JPEG file attachment is a decodable bounded JPEG");
            string rotatedPath = Path.Combine(folder, "rotated.jpg");
            byte[] srcJpeg = File.ReadAllBytes(jpeg);
            using (var rotatedFile = new FileStream(rotatedPath, FileMode.Create)) {
                byte[] exif = { 255, 225, 0, 34, 69, 120, 105, 102, 0, 0, 73, 73, 42, 0, 8, 0, 0, 0,
                    1, 0, 18, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0 };
                rotatedFile.Write(srcJpeg, 0, 2); rotatedFile.Write(exif, 0, exif.Length);
                rotatedFile.Write(srcJpeg, 2, srcJpeg.Length - 2);
            }
            ChatImage rotated = ChatImage.FromFile(rotatedPath);
            using (var stream = new MemoryStream(rotated.Bytes))
            using (var pixels = new Bitmap(stream)) {
                Color top = pixels.GetPixel(50, 40), bottom = pixels.GetPixel(50, 120);
                Checks.Assert(rotated.Width == 100 && rotated.Height == 160 && top.B > 200 && top.R < 30 && bottom.R > 240 &&
                    Array.IndexOf(pixels.PropertyIdList, 0x112) < 0, "phone photo oriented for model and source EXIF removed");
            }
            using (var source = new Bitmap(2560, 1440)) {
                using (var g = Graphics.FromImage(source)) g.Clear(Color.Navy);
                ChatImage reduced = ChatImage.FromClipboardImage(source);
                Checks.Assert(reduced.Width == 1920 && reduced.Height == 1080 && reduced.Bytes.Length <= ChatImage.MaxBytes,
                    "oversize desktop capture is downscaled proportionally for x86");
            }
            using (var noise = new Bitmap(800, 600, PixelFormat.Format24bppRgb)) {
                var data = noise.LockBits(new Rectangle(0, 0, noise.Width, noise.Height), ImageLockMode.WriteOnly, noise.PixelFormat);
                try {
                    var bytes = new byte[data.Stride * data.Height]; new Random(729).NextBytes(bytes);
                    Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                } finally { noise.UnlockBits(data); }
                ChatImage compressed = ChatImage.FromClipboardImage(noise);
                Checks.Assert(compressed.MimeType == "image/jpeg" && compressed.Width == 800 && compressed.Bytes.Length <= ChatImage.MaxBytes,
                    "noisy capture uses JPEG when lossless bytes would exceed the limit");
            }
            byte[] valid = File.ReadAllBytes(png);
            string bad = Path.Combine(folder, "bad.png");
            byte[] bomb = (byte[])valid.Clone();
            bomb[16] = 0x7f; File.WriteAllBytes(bad, bomb);
            Checks.Assert(Rejects(() => ChatImage.FromFile(bad)), "huge advertised PNG dimensions rejected before GDI allocation");
            File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4, 5 });
            Checks.Assert(Rejects(() => ChatImage.FromFile(bad)), "non-image with a PNG extension is rejected");
            Array.Resize(ref valid, valid.Length - 12); File.WriteAllBytes(bad, valid);
            Checks.Assert(Rejects(() => ChatImage.FromFile(bad)), "truncated PNG input is rejected");
            using (var oversized = new FileStream(bad, FileMode.Create)) oversized.SetLength(12L * 1024 * 1024 + 1);
            Checks.Assert(Rejects(() => ChatImage.FromFile(bad)), "large image file rejected by file size before parsing");
            byte[] jpegBytes = File.ReadAllBytes(jpeg);
            File.WriteAllBytes(bad, jpegBytes);
            Checks.Assert(Rejects(() => ChatImage.FromFile(bad)), "mismatched image signature and file extension rejected");
            Array.Resize(ref jpegBytes, jpegBytes.Length - 2); File.WriteAllBytes(jpeg, jpegBytes);
            Checks.Assert(Rejects(() => ChatImage.FromFile(jpeg)), "truncated JPEG input is rejected");
        }
    }
}
