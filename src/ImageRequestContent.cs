using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Serialize all normal fields with the existing JSON writer. Stream the image bytes as
    // base64, avoiding several full-size UTF-16 strings and HTTP buffers on a 32-bit PC.
    internal sealed class ImageRequestContent : HttpContent
    {
        private readonly List<byte[]> text = new List<byte[]>();
        private readonly ChatImage[] images;
        private readonly long length;

        internal ImageRequestContent(Obj payload, Obj user, string prompt, ChatImage[] attached, DesktopSession desktop = null,
            ProjectImages.Preview photo = null)
        {
            var wireImages = new List<ChatImage>();
            var meta = new Obj(payload);
            var input = (object[])meta["input"];
            meta.Remove("input");
            string header = Json.Encode(meta);
            var buffer = new StringBuilder();
            buffer.Append(header, 0, header.Length - 1).Append(",\"input\":[");
            bool wroteUser = false, wroteFrame = false, wrotePhoto = false;
            for (int i = 0; i < input.Length; i++) {
                if (i != 0) buffer.Append(',');
                var item = input[i] as Obj;
                bool isUser = attached != null && Object.ReferenceEquals(input[i], user);
                bool isFrame = desktop != null && desktop.ImageNote != null && item.Text("type") == "function_call_output" &&
                    item.Text("call_id") == desktop.CaptureId;
                bool isPhoto = photo != null && item.Text("type") == "function_call_output" && item.Text("call_id") == photo.CallId;
                if (!isUser && !isFrame && !isPhoto) {
                    buffer.Append(Json.Encode(input[i]));
                    continue;
                }
                if (isUser) {
                    if (wroteUser) throw new InvalidDataException("중복된 이미지 요청입니다.");
                    wroteUser = true;
                    buffer.Append("{\"role\":\"user\",\"content\":[");
                } else {
                    if (isPhoto ? wrotePhoto : wroteFrame) throw new InvalidDataException("중복된 이미지 도구 결과입니다.");
                    if (isPhoto) wrotePhoto = true;
                    else wroteFrame = true;
                    if (isFrame && desktop.LatestImage == null) {
                        // The control tree is a transient text result, never an attachment or a saved transcript field.
                        buffer.Append(Json.Encode(new { type = "function_call_output", call_id = desktop.CaptureId,
                            output = desktop.ImageNote }));
                        continue;
                    }
                    buffer.Append("{\"type\":\"function_call_output\",\"call_id\":").Append(Json.Encode(item.Text("call_id")))
                        .Append(",\"output\":[");
                }
                buffer.Append(Json.Encode(new { type = "input_text", text = isUser ? prompt : isPhoto ? photo.Text : desktop.ImageNote }));
                foreach (ChatImage image in (isUser ? attached : new[] { isPhoto ? photo.Image : desktop.LatestImage })) {
                    // These MIME types are an allowlist, never derived from an untrusted extension.
                    string mime = image.MimeType == "image/png" ? "image/png" :
                        image.MimeType == "image/jpeg" ? "image/jpeg" : null;
                    if (mime == null) throw new InvalidDataException("지원하지 않는 이미지 형식입니다.");
                    buffer.Append(",{\"type\":\"input_image\",\"detail\":\"high\",\"image_url\":\"data:")
                        .Append(mime).Append(";base64,");
                    text.Add(Encoding.UTF8.GetBytes(buffer.ToString()));
                    wireImages.Add(image);
                    buffer.Clear();
                    buffer.Append("\"}");
                }
                buffer.Append("]}");
            }
            if (attached != null && !wroteUser || desktop != null && desktop.ImageNote != null && !wroteFrame || photo != null && !wrotePhoto)
                throw new InvalidDataException("이미지를 전송할 요청 또는 캡처 결과가 없습니다.");
            buffer.Append("]}");
            text.Add(Encoding.UTF8.GetBytes(buffer.ToString()));
            images = wireImages.ToArray();
            length = text.Sum(t => (long)t.Length) + images.Sum(i => 4L * ((i.Bytes.Length + 2L) / 3));
            Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        protected override bool TryComputeLength(out long value)
        {
            value = length;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
        {
            const int chunk = 3 * 4096;
            var chars = new char[chunk / 3 * 4];
            var bytes = new byte[chars.Length];
            for (int i = 0; i < text.Count; i++) {
                await stream.WriteAsync(text[i], 0, text[i].Length).ConfigureAwait(false);
                if (i == images.Length) break;
                byte[] source = images[i].Bytes;
                for (int offset = 0; offset < source.Length; offset += chunk) {
                    int count = Convert.ToBase64CharArray(source, offset, Math.Min(chunk, source.Length - offset), chars, 0);
                    int n = Encoding.ASCII.GetBytes(chars, 0, count, bytes, 0);
                    await stream.WriteAsync(bytes, 0, n).ConfigureAwait(false);
                }
            }
        }
    }
}
