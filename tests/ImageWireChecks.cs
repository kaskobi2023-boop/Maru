using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ImageWireChecks
    {
        private const string Prompt = "오류 \"메시지\"와 줄바꿈\n내용을 확인해 줘.";
        internal static async Task Run(string root)
        {
            string photo = Path.Combine(root, "사용자 캡처.png");
            ChatImage image, clipboard;
            using (var bitmap = new Bitmap(200, 130)) {
                var random = new Random(33);
                for (int y = 0; y < bitmap.Height; y++) for (int x = 0; x < bitmap.Width; x++)
                    bitmap.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
                bitmap.Save(photo, ImageFormat.Png);
                image = ChatImage.FromFile(photo);
                clipboard = ChatImage.FromClipboardImage(bitmap);
            }
            var images = new[] { image, clipboard };
            Checks.Assert(image.Bytes.Length > 12288, "wire fixture spans multiple base64 blocks");
            var history = new History(Path.Combine(root, "image-wire-profile"), "image-test");
            var workspace = new Workspace(root, Path.Combine(root, "image-wire-backups"), review => false, s => { });
            ChatRecord record = ChatRecord.New("image-test", root, Prompt);
            var provider = new ImageProvider(images, root);
            var log = new List<string>();
            Func<CancellationToken, Task<string>> access = ct => Task.FromResult("unit-test");
            using (var service = new Service(provider)) {
                var agent = new Agent(service, workspace, (kind, value) => log.Add(value), record, () => history.Save(record));
                await agent.Ask(Prompt, "vision-test", access, CancellationToken.None, images: images);
                ChatRecord saved = history.Read(record.Id);
                string diskJson = Json.Encode(saved);
                string base64 = Convert.ToBase64String(image.Bytes, 0, 39);
                Checks.Assert(!diskJson.Contains(base64) && !diskJson.Contains("base64,") && !diskJson.Contains("image_url")
                    && !log.Any(s => s.Contains(base64)), "persistent history and activity logs omit image bytes");
                var shown = new List<string>();
                Agent.Replay(saved, (kind, text) => { if (kind == "user") shown.Add(text); });
                Checks.Assert(shown.SequenceEqual(new[] { Agent.ImageCaption(Prompt, images) }) && shown[0].Contains(image.Name),
                    "reopened image turn shows prompt and attachment labels");
                var reopened = new Agent(service, workspace, (kind, value) => { }, saved, () => history.Save(saved));
                await reopened.Ask("이어서 설명해 줘", "vision-test", access, CancellationToken.None);
                bool rejected = false;
                try { await reopened.Ask("", "vision-test", access, CancellationToken.None, images: images); }
                catch (ServiceError e) { rejected = e.Status == 400 && e.Message.Contains("이미지") && !e.Message.Contains(base64); }
                Checks.Assert(rejected && provider.Round == 5, "image-only request preserves explicit unsupported-image rejection without text-only retry or data leak");
            }
        }

        private sealed class ImageProvider : HttpMessageHandler
        {
            private readonly ChatImage[] images;
            private readonly string root;
            internal int Round;
            internal ImageProvider(ChatImage[] images, string root) { this.images = images; this.root = root; }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Round++;
                byte[] raw = await request.Content.ReadAsByteArrayAsync();
                var body = Json.Parse(Encoding.UTF8.GetString(raw));
                var users = body.Items("input").Where(i => i.Text("role") == "user").ToList();
                var parts = users.Last().Items("content").ToArray();
                if (Round != 4) {
                    Checks.Assert(request.Content.Headers.ContentLength == raw.Length && parts.Length == 3 &&
                        parts[0].Text("type") == "input_text" && (Round == 5 ? parts[0].Text("text").Length != 0 : parts[0].Text("text") == Prompt),
                        "image request has exact content length, user text and two image parts (round " + Round + ")");
                    for (int i = 0; i < images.Length; i++) {
                        string url = parts[1 + i].Text("image_url"), prefix = "data:" + images[i].MimeType + ";base64,";
                        Checks.Assert(parts[1 + i].Text("type") == "input_image" && parts[1 + i].Text("detail") == "high"
                            && url.StartsWith(prefix, StringComparison.Ordinal) && Convert.FromBase64String(url.Substring(prefix.Length)).SequenceEqual(images[i].Bytes),
                            "image part " + i + " decodes to the normalized pixels' exact file on round " + Round);
                    }
                }
                if (Round == 1 || Round == 5) {
                    var e = Round == 1 ? new { code = "unsupported_value", param = "reasoning.summary", message = "reasoning.summary is not supported" } :
                        new { code = "unsupported_image_input", param = "input", message = "model does not accept images: " + parts[1].Text("image_url").Substring(0, 200) };
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Json.Encode(new { error = e })) };
                }
                if (Round == 3) {
                    Checks.Assert(body.Items("input").Last().Text("type") == "function_call_output", "same-turn tool follow-up includes image and local tool result");
                } else if (Round == 4) {
                    string json = Encoding.UTF8.GetString(raw);
                    Checks.Assert(users.Count == 2 && users[0].Text("content").Contains(images[0].Name) && parts.Length == 0 &&
                        !json.Contains("data:image/") && !json.Contains("input_image") && !users[0].Text("content").Contains(root),
                        "next turn after restart has attachment labels without file paths or retransmitted pixels");
                }
                object item = Round == 2 ? (object)new { type = "function_call", name = "repair_history", call_id = "image-inspect-test", arguments = "{}" } :
                    new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "시험 응답" } } };
                var result = new { type = "response.completed", response = new { status = "completed", output = new[] { item } } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(result) + "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }
    }
}
