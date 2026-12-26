using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ProjectImageChecks
    {
        private const int Total = 300, Invalid = 121, Interrupted = 157;
        private const string Export = "자산 목록.xlsx";
        private static readonly Func<CancellationToken, Task<string>> Access = token => Task.FromResult("fixture");

        private static string FileName(int n) { return "자산-" + n.ToString("D3") + ".png"; }
        private static string Relative(int n) { return Path.Combine("라벨", FileName(n)); }
        private static string Serial(int n) { return n <= 2 ? "00002345" : n == 3 ? "=1+1" : "SN-" + n.ToString("D5"); }
        private static Color Ink(int n) { return Color.FromArgb(30, n % 256, n / 256); }

        private sealed class Endpoint : HttpMessageHandler
        {
            internal Func<Obj, int, object[]> Reply;
            internal int Requests;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                object[] output = Reply(Json.Parse(await request.Content.ReadAsStringAsync()), ++Requests);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "data: " + Json.Encode(new { type = "response.completed", response = new { status = "completed", output } }) +
                    "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }

        private static object Call(string name, string id, Obj args)
        {
            return new { type = "function_call", name, @namespace = "local", call_id = id, arguments = Json.Encode(args) };
        }

        private static Obj PathArg(string path) { return new Obj { { "path", path } }; }
        private static Obj Label(string path, string serial, string status)
        {
            return new Obj { { "path", path }, { "serial", serial }, { "status", status }, { "manufacturer", "" }, { "model", "" }, { "note", "" } };
        }

        private static object Final() { return new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "완료" } } }; }
        private static bool Offers(Obj body, string tool) { return body.Items("tools").SelectMany(group => group.Items("tools")).Any(t => t.Text("name") == tool); }
        private static Agent Worker(Service service, Workspace area, ChatRecord record, History history = null)
        {
            return new Agent(service, area, delegate { }, record, storage: history) { SupportsProjectImages = true, ModelContextTokens = 8192 };
        }

        private static Obj Photo(Obj body, int n)
        {
            var binary = body.Items("input").Where(i => i.Items("output").Any(p => p.Text("type") == "input_image")).ToArray();
            if (binary.Length != 1) throw new Exception("Expected one live photo and no previous images.");
            var parts = binary[0].Items("output").ToArray();
            var receipt = Json.Parse(parts[0].Text("text"));
            string image = parts[1].Text("image_url");
            using (var bytes = new MemoryStream(Convert.FromBase64String(image.Substring(image.IndexOf(',') + 1))))
            using (var bitmap = new Bitmap(bytes)) {
                if (bitmap.GetPixel(0, 0).ToArgb() != Ink(n).ToArgb() || receipt.Text("path") != Relative(n))
                    throw new Exception("Image bytes or path did not match the expected photo.");
            }
            return receipt;
        }

        private static Endpoint Scan(int first, bool resume, CancellationTokenSource stop, bool stopEarly)
        {
            int n = first;
            return new Endpoint { Reply = (body, request) => {
                if (Offers(body, "image_batch_export")) throw new Exception("Excel export was enabled without consent.");
                if (request == 1) return new[] { resume
                    ? Call("image_batch_next", "resume-300", Label("", "", ""))
                    : Call("image_batch_start", "start-300", PathArg("라벨")) };
                if (n > Total) {
                    var result = Json.Parse(body.Items("input").Last().Text("output"));
                    Checks.Assert(result.Text("state") == "complete" && result.Number("duplicates") == 2 &&
                        result.Number("total") == Total && result.Number("saved") == Total && result.Number("errors") == 1 &&
                        result.Number("review") == 1 && result.Number("missing_serial") == 1,
                        "300-photo response counts processed, duplicate, unclear, missing and broken photos correctly");
                    return new[] { Final() };
                }
                if (n == Invalid) n++;
                var live = Photo(body, n);
                if (live.Number("saved") != n - 1) throw new Exception("Unexpected persisted batch position.");
                if (stopEarly && n == Interrupted) {
                    stop.Cancel();
                    throw new OperationCanceledException(stop.Token);
                }
                string state = n == 4 ? "unclear" : n == 5 ? "no_serial" : "read";
                var answer = Call("image_batch_next", "photo-" + n, Label(Relative(n), state == "read" ? Serial(n) : "", state));
                n++;
                return new object[] { new { type = "reasoning", id = "reason-" + n, encrypted_content = new string('z', 3200),
                    summary = new[] { new { type = "summary_text", text = "사진 확인" } } }, answer };
            } };
        }

        internal static async Task Run(string root)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "project photos")).FullName;
            string photos = Directory.CreateDirectory(Path.Combine(dir, "라벨")).FullName;
            using (var bitmap = new Bitmap(16, 12))
            using (var draw = Graphics.FromImage(bitmap)) {
                for (int n = Total; n > 0; n--) {
                    string path = Path.Combine(photos, FileName(n));
                    if (n == Invalid) File.WriteAllText(path, "invalid image");
                    else { draw.Clear(Ink(n)); bitmap.Save(path, ImageFormat.Png); }
                }
            }
            var area = new Workspace(dir, Path.Combine(dir, "backups"), review => true, delegate { });
            var record = ChatRecord.New("photos", dir, "샘플 사진 보기");
            using (var service = new Service(new Endpoint { Reply = (body, n) => {
                if (n == 1) return new[] { Call("view_image", "escape", PathArg("..\\hidden.png")) };
                if (n == 2) {
                    Checks.Assert(body.Items("input").Last().Text("output").Contains("도구 오류"), "view_image rejects project path traversal");
                    return new[] { Call("view_image", "one", PathArg(Relative(1))), Call("view_image", "two", PathArg(Relative(2))) };
                }
                Checks.Assert(Photo(body, 1).Text("state") == "image" &&
                    body.Items("input").Last().Text("output").Contains("한 장씩"), "view_image preserves the first result when a model calls twice in one response");
                return new[] { Final() };
            } })) {
                await Worker(service, area, record).Ask("샘플 사진을 봐 줘", "fixture", Access, CancellationToken.None, readOnly: true);
            }

            record = ChatRecord.New("photos", dir, "자산 사진 스캔");
            record.Pending = true;
            var history = new History(root, record.Account);
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(100)))
            using (var service = new Service(Scan(1, false, stop, true))) {
                bool stopped = false;
                try { await Worker(service, area, record, history).Ask("라벨 사진 300장의 시리얼 번호를 읽어 줘", "fixture", Access, stop.Token); }
                catch (OperationCanceledException) { stopped = true; }
                Checks.Assert(stopped && record.ImageBatch.Rows.Count == Interrupted - 1,
                    "Stop preserves completed rows and leaves the in-flight photo unrecorded");
            }
            record = history.Read(record.Id);
            Checks.Assert(record.ImageBatch.Rows.Count == Interrupted - 1 &&
                !Json.Encode(record).Contains("data:image/"), "encrypted checkpoint restores the batch queue and text without image bytes");
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(100)))
            using (var service = new Service(Scan(Interrupted, true, stop, false)))
                await Worker(service, area, record, history).Ask("판독 이어서 해 줘", "fixture", Access, stop.Token);
            Checks.Assert(record.ImageBatch.Rows.Select(row => row.Path).SequenceEqual(Enumerable.Range(1, Total).Select(Relative)) &&
                !Directory.EnumerateFiles(dir, "*.xlsx").Any(), "300 ordered rows survive resumption and no workbook is generated during extraction");

            using (var service = new Service(new Endpoint { Reply = (body, n) => {
                if (n == 1) {
                    Checks.Assert(!Offers(body, "image_batch_export"), "workbook tool is hidden when Excel is conditional");
                    return new[] { Call("image_batch_export", "blocked-export", PathArg(Export)) };
                }
                Checks.Assert(body.Items("input").Last().Text("output").Contains("명시적으로"),
                    "unoffered workbook call is rejected at execution");
                return new[] { Final() };
            } })) await Worker(service, area, record).Ask("엑셀 생성은 요청시에만", "fixture", Access, CancellationToken.None);

            using (var service = new Service(new Endpoint { Reply = (body, n) => {
                if (n == 1) {
                    Checks.Assert(Offers(body, "image_batch_export"), "express workbook request exposes export");
                    return new[] { Call("image_batch_export", "export-requested", PathArg(Export)) };
                }
                return new[] { Final() };
            } })) await Worker(service, area, record).Ask("저장된 결과를 엑셀로 정리해 줘", "fixture", Access, CancellationToken.None);
            using (var stream = File.OpenRead(Path.Combine(dir, Export)))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
                var sheet = new XmlDocument();
                using (var part = zip.GetEntry("xl/worksheets/sheet1.xml").Open()) sheet.Load(part);
                var ns = new XmlNamespaceManager(sheet.NameTable);
                ns.AddNamespace("x", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                Checks.Assert(zip.Entries.Count == 5 && sheet.SelectNodes("//x:row", ns).Count == Total + 1 &&
                    sheet.SelectSingleNode("//x:c[@r='B2']/x:is/x:t", ns).InnerText == "00002345" &&
                    sheet.SelectSingleNode("//x:c[@r='B4']/x:is/x:t", ns).InnerText == "=1+1" &&
                    sheet.SelectNodes("//x:f", ns).Count == 0 &&
                    sheet.SelectSingleNode("//x:c[@r='F2']/x:is/x:t", ns).InnerText == "중복 후보",
                    "requested workbook contains all rows and preserves leading zeroes, literal formulas and duplicate flags");
            }
        }
    }
}
