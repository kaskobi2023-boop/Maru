using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Maru
{
    // The composer owns only the normalized bytes. No open file, bitmap, EXIF or clipboard handle survives ingestion.
    internal sealed class ChatImage
    {
        internal const int MaxCount = 3, MaxBytes = 1024 * 1024;
        private const int MaxInputBytes = 12 * 1024 * 1024, MaxInputSide = 8192, MaxInputPixels = 12000000;
        private const int MaxSide = 1920, MaxPixels = 1920 * 1080;
        internal readonly string Name, MimeType;
        internal readonly byte[] Bytes;
        internal readonly int Width, Height;

        private ChatImage(string name, string mime, byte[] bytes, int width, int height)
        {
            Name = name; MimeType = mime; Bytes = bytes; Width = width; Height = height;
        }

        internal static bool IsSupportedFile(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path);
            return String.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        private static IOException InvalidImage()
        {
            return new IOException("이미지 파일을 읽을 수 없습니다. 정상적인 PNG 또는 JPEG 파일인지 확인하세요.");
        }

        internal static void CheckSize(long width, long height)
        {
            CheckSize(width, height, MaxInputPixels);
        }

        private static void CheckSize(long width, long height, int pixelLimit)
        {
            if (width <= 0 || height <= 0) throw InvalidImage();
            if (width > MaxInputSide || height > MaxInputSide || width * height > pixelLimit)
                throw new IOException("이미지가 너무 큽니다. 최대 " + (pixelLimit / 10000) + "만 픽셀, 긴 변 8192픽셀입니다.");
        }

        private static int ReadByte(Stream s)
        {
            int value = s.ReadByte();
            if (value < 0) throw InvalidImage();
            return value;
        }

        private static int U16(Stream s) { return (ReadByte(s) << 8) | ReadByte(s); }
        private static uint U32(Stream s) { return ((uint)U16(s) << 16) | (uint)U16(s); }

        // Read the declared dimensions and basic file structure before letting GDI+ allocate its decoded surface.
        private static Size ReadPng(Stream s, int pixelLimit)
        {
            if (U32(s) != 0x89504e47 || U32(s) != 0x0d0a1a0a || U32(s) != 13 || U32(s) != 0x49484452) throw InvalidImage();
            uint w = U32(s), h = U32(s);
            CheckSize(w, h, pixelLimit);
            s.Position = 33; // first chunk including its CRC
            bool pixels = false;
            for (int i = 0; i < 32768 && s.Position + 12 <= s.Length; i++) {
                uint length = U32(s), tag = U32(s);
                long end = s.Position + length + 4;
                if (end > s.Length || tag == 0x49484452) throw InvalidImage();
                if (tag == 0x6163544c) throw new IOException("움직이는 PNG 대신 한 장의 화면을 캡처해 첨부하세요.");
                if (tag == 0x49444154) pixels = true;
                if (tag == 0x49454e44) {
                    if (!pixels || length != 0) throw InvalidImage();
                    return new Size((int)w, (int)h);
                }
                s.Position = end;
            }
            throw InvalidImage();
        }

        private static Size ReadJpeg(Stream s, int pixelLimit)
        {
            if (s.Length < 4 || U16(s) != 0xffd8) throw InvalidImage();
            // Tolerate trailing bytes but reject truncated files that GDI+ can silently pad with gray pixels.
            int tail = (int)Math.Min(s.Length, 4096);
            s.Position = s.Length - tail;
            var last = new byte[tail];
            int off = 0; while (off < tail) { int n = s.Read(last, off, tail - off); if (n == 0) throw InvalidImage(); off += n; }
            bool eoi = false;
            for (int j = tail - 2; j >= 0; j--) if (last[j] == 0xff && last[j + 1] == 0xd9) { eoi = true; break; }
            if (!eoi) throw InvalidImage();
            s.Position = 2;
            for (int i = 0; i < 8192 && s.Position < s.Length; i++) {
                if (ReadByte(s) != 0xff) throw InvalidImage();
                int marker;
                do { marker = ReadByte(s); } while (marker == 0xff);
                if (marker == 0x00 || marker == 0xd9 || marker == 0xda) throw InvalidImage();
                if (marker == 0x01 || (marker >= 0xd0 && marker <= 0xd7)) continue;
                int len = U16(s);
                long end = s.Position + len - 2;
                if (len < 2 || end > s.Length) throw InvalidImage();
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc) {
                    if (len < 8) throw InvalidImage();
                    ReadByte(s); int h = U16(s), w = U16(s);
                    CheckSize(w, h, pixelLimit);
                    return new Size(w, h);
                }
                s.Position = end;
            }
            throw InvalidImage();
        }

        internal static ChatImage FromFile(string path) { return FromFile(path, false); }

        internal static ChatImage FromFile(string path, bool project)
        {
            if (!IsSupportedFile(path)) throw new IOException("첨부할 수 있는 이미지 형식은 PNG와 JPEG입니다.");
            bool png = String.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                int byteLimit = project ? 24 * 1024 * 1024 : MaxInputBytes;
                int pixelLimit = project ? 16000000 : MaxInputPixels;
                if (file.Length > byteLimit) throw new IOException("이미지 한 장은 " + (byteLimit / (1024 * 1024)) + "MiB 이하여야 합니다.");
                Size size = png ? ReadPng(file, pixelLimit) : ReadJpeg(file, pixelLimit);
                file.Position = 0;
                try {
                    using (Image image = Image.FromStream(file, false, true)) {
                        if (image.Width != size.Width || image.Height != size.Height ||
                            image.RawFormat.Guid != (png ? ImageFormat.Png.Guid : ImageFormat.Jpeg.Guid)) throw InvalidImage();
                        int orientation = 1;
                        if (!png && Array.IndexOf(image.PropertyIdList, 0x112) >= 0) {
                            var value = image.GetPropertyItem(0x112).Value;
                            if (value != null && value.Length >= 2) {
                                int v = BitConverter.ToUInt16(value, 0);
                                if (v >= 1 && v <= 8) orientation = v;
                            }
                        }
                        return Normalize(image, Path.GetFileName(path), png, orientation);
                    }
                } catch (ArgumentException) { throw InvalidImage(); }
                catch (ExternalException) { throw InvalidImage(); }
                catch (OutOfMemoryException) { throw InvalidImage(); } // GDI+ returns OutOfMemory for invalid encodings.
            }
        }

        internal static ChatImage FromClipboardImage(Image image)
        {
            if (!(image is Bitmap)) throw new IOException("클립보드에 첨부할 수 있는 화면 이미지가 없습니다.");
            CheckSize(image.Width, image.Height);
            try { return Normalize(image, "클립보드 캡처", true, 1); }
            catch (ExternalException) { throw InvalidImage(); }
            catch (OutOfMemoryException) { throw new IOException("이미지를 처리할 메모리가 부족합니다. 필요한 부분만 캡처해 주세요."); }
        }

        // GDI+ can seek while encoding. Retain at most MaxBytes even when a noisy PNG would take several MB.
        private sealed class EncodedStream : Stream
        {
            private readonly MemoryStream kept = new MemoryStream();
            private long position, length;
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return true; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { return length; } }
            public override long Position { get { return position; } set { if (value < 0) throw new IOException(); position = value; } }
            public override void Flush() { }
            public override void SetLength(long value)
            {
                if (value < 0) throw new IOException();
                kept.SetLength(Math.Min(MaxBytes, value)); length = value; if (position > value) position = value;
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = checked((origin == SeekOrigin.End ? length : origin == SeekOrigin.Current ? position : 0) + offset);
                return position;
            }
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (position < MaxBytes) {
                    kept.Position = position;
                    kept.Write(buffer, offset, (int)Math.Min(count, MaxBytes - position));
                }
                position = checked(position + count); length = Math.Max(length, position);
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (position >= length) return 0;
                count = (int)Math.Min(length - position, count);
                int n = 0;
                if (position < kept.Length) { kept.Position = position; n = kept.Read(buffer, offset, count); }
                if (n < count) Array.Clear(buffer, offset + n, count - n);
                position += count; return count;
            }
            internal byte[] ToArray() { return kept.ToArray(); }
            protected override void Dispose(bool disposing) { if (disposing) kept.Dispose(); base.Dispose(disposing); }
        }

        private static ChatImage Normalize(Image image, string name, bool tryPng, int orientation)
        {
            int ow = orientation >= 5 ? image.Height : image.Width, oh = orientation >= 5 ? image.Width : image.Height;
            double scale = Math.Min(1, Math.Min(MaxSide / (double)Math.Max(ow, oh), Math.Sqrt(MaxPixels / ((double)ow * oh))));
            for (int attempt = 0; attempt < 4; attempt++, scale *= 0.75) {
                int w = Math.Max(1, (int)Math.Floor(ow * scale)), h = Math.Max(1, (int)Math.Floor(oh * scale));
                using (var canvas = new Bitmap(w, h, PixelFormat.Format24bppRgb)) {
                    using (var g = Graphics.FromImage(canvas))
                    using (var attr = new ImageAttributes()) {
                        g.Clear(Color.White);
                        g.InterpolationMode = scale == 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        attr.SetWrapMode(WrapMode.TileFlipXY);
                        Point tl = new Point(0, 0), tr = new Point(w, 0), bl = new Point(0, h), br = new Point(w, h);
                        Point[] dest;
                        switch (orientation) {
                            case 2: dest = new[] { tr, tl, br }; break;
                            case 3: dest = new[] { br, bl, tr }; break;
                            case 4: dest = new[] { bl, br, tl }; break;
                            case 5: dest = new[] { tl, bl, tr }; break;
                            case 6: dest = new[] { tr, br, tl }; break;
                            case 7: dest = new[] { br, tr, bl }; break;
                            case 8: dest = new[] { bl, tl, br }; break;
                            default: dest = new[] { tl, tr, bl }; break;
                        }
                        g.DrawImage(image, dest, new Rectangle(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attr);
                    }
                    if (tryPng && attempt == 0) {
                        using (var stream = new EncodedStream()) {
                            canvas.Save(stream, ImageFormat.Png);
                            if (stream.Length <= MaxBytes) return new ChatImage(name, "image/png", stream.ToArray(), w, h);
                        }
                    }
                    var jpeg = Array.Find(ImageCodecInfo.GetImageEncoders(), x => x.FormatID == ImageFormat.Jpeg.Guid);
                    if (jpeg == null) throw new IOException("이 PC에서 JPEG 이미지를 변환할 수 없습니다.");
                    using (var stream = new EncodedStream())
                    using (var parameters = new EncoderParameters(1)) {
                        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, attempt == 0 ? 86L : 80L);
                        canvas.Save(stream, jpeg, parameters);
                        if (stream.Length <= MaxBytes) return new ChatImage(name, "image/jpeg", stream.ToArray(), w, h);
                    }
                }
            }
            throw new IOException("이미지가 너무 큽니다. 필요한 부분을 잘라서 첨부하세요.");
        }
    }
}
