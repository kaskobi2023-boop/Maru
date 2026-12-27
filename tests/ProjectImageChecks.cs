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

        private static async Task CheckExportConsent(string dir, ChatRecord record)
        {
            const string request = "판독 결과를 엑셀로 저장해 줘";
            Checks.Assert(new[] { "엑셀은 안 만들어도 돼", "엑셀로 저장 안 해도 돼", "엑셀 생성은 나중에",
                "엑셀 저장 취소해", "엑셀 취소해", "엑셀 저장 보류", "저장 취소해", "파일 저장하지 마", "Don't save to Excel" }
                .All(text => !ProjectImages.WorkbookRequested(text, true)), "negative and deferred instructions revoke an earlier export request");
            Checks.Assert(!ProjectImages.WorkbookRequested("엑셀로 저장할 수 있어?") &&
                !ProjectImages.WorkbookRequested("엑셀은 만들 필요가 없어") &&
                !ProjectImages.WorkbookRequested("엑셀로 저장해 줘. 아니, 저장 취소해"),
                "capability questions and withdrawn instructions do not authorize export");
            Checks.Assert(ProjectImages.WorkbookRequested("결과.xlsx로 저장해 줘") &&
                ProjectImages.WorkbookRequested("시리얼 앞자리 0은 꼭 유지해", true) &&
                ProjectImages.WorkbookRequested(request, ProjectImages.WorkbookRequested("엑셀 취소", true)),
                "file extension, unrelated steering and explicit reauthorization preserve intended export");

            var inbox = new TurnSteering();
            int approvals = 0;
            var area = new Workspace(dir, Path.Combine(dir, "backups"), review => {
                approvals++;
                string error;
                if (!inbox.TryQueue("엑셀 저장 취소해", out error)) throw new Exception(error);
                return true;
            }, delegate { });
            using (var service = new Service(new Endpoint { Reply = (body, n) => {
                if (n == 1) {
                    Checks.Assert(Offers(body, "image_batch_export"), "export is available before withdrawal during file review");
                    return new[] { Call("image_batch_export", "withdraw", PathArg(Export)) };
                }
                if (n == 2) {
                    Checks.Assert(!Offers(body, "image_batch_export"), "withdrawal removes export from the next request");
                    return new[] { Call("image_batch_export", "retry-after-withdrawal", PathArg(Export)) };
                }
                Checks.Assert(body.Items("input").Last().Text("output").Contains("명시적으로"),
                    "an unoffered export retry cannot bypass withdrawal");
                return new[] { Final() };
            } })) await Worker(service, area, record).Ask(request, "fixture", Access, CancellationToken.None, steering: inbox);
            Checks.Assert(approvals == 1 && !Directory.EnumerateFiles(dir, "*.xlsx").Any(),
                "withdrawal during approval leaves no workbook and no second approval");

            string path = Path.Combine(dir, "엑셀저장.png");
            File.Copy(Path.Combine(dir, Relative(1)), path);
            using (var service = new Service(new Endpoint { Reply = (body, n) => {
                Checks.Assert(!Offers(body, "image_batch_export"), "an attachment name cannot grant export permission");
                return new[] { Final() };
            } })) await Worker(service, area, record).Ask("사진을 봐 줘", "fixture", Access, CancellationToken.None,
                images: new[] { ChatImage.FromFile(path) });
        }

        private static XmlDocument Part(ZipArchive zip, string path)
        {
            var doc = new XmlDocument();
            using (var stream = zip.GetEntry(path).Open()) doc.Load(stream);
            return doc;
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

            await CheckExportConsent(dir, record);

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
                var sheet = Part(zip, "xl/worksheets/sheet1.xml");
                var ns = new XmlNamespaceManager(sheet.NameTable);
                ns.AddNamespace("x", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                ns.AddNamespace("r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                Checks.Assert(sheet.SelectNodes("//x:row", ns).Count == Total + 1 &&
                    sheet.SelectSingleNode("//x:c[@r='B2']/x:is/x:t", ns).InnerText == "00002345" &&
                    sheet.SelectSingleNode("//x:c[@r='B4']/x:is/x:t", ns).InnerText == "=1+1" &&
                    sheet.SelectNodes("//x:f", ns).Count == 0 &&
                    sheet.SelectSingleNode("//x:c[@r='F2']/x:is/x:t", ns).InnerText == "중복 후보",
                    "requested workbook contains all rows and preserves leading zeroes, literal formulas and duplicate flags");
                var review = Part(zip, "xl/worksheets/sheet2.xml");
                Checks.Assert(Part(zip, "xl/workbook.xml").SelectSingleNode("//x:sheet[@name='재확인' and @r:id='rId2']", ns) != null &&
                    Part(zip, "xl/_rels/workbook.xml.rels").SelectSingleNode("//*[@Id='rId2' and @Target='worksheets/sheet2.xml']") != null &&
                    Part(zip, "[Content_Types].xml").SelectSingleNode("//*[@PartName='/xl/worksheets/sheet2.xml']") != null,
                    "workbook links the review worksheet with its content type");
                Checks.Assert(review.SelectNodes("//x:row/x:c[1]", ns).Cast<XmlNode>().Skip(1).Select(c => c.InnerText)
                    .SequenceEqual(new[] { 1, 2, 4, 5, Invalid }.Select(Relative)) &&
                    review.SelectSingleNode("//x:c[@r='B2']", ns).InnerText == "00002345",
                    "review lists both duplicate candidates, unclear, missing and broken photos in the original order");
                Checks.Assert(new[] { sheet, review }.All(doc =>
                    doc.SelectSingleNode("//x:pane[@state='frozen' and @ySplit='1']", ns) != null &&
                    doc.SelectNodes("//x:col[@customWidth='1']", ns).Count == 7 &&
                    doc.SelectSingleNode("//x:autoFilter/@ref", ns).Value == "A1:G" + doc.SelectNodes("//x:row", ns).Count),
                    "each sheet freezes its header and filters its own rows");
            }
            var clean = new[] { new ImageLabel { Path = "ok.png", Status = "read", Serial = "00001" } };
            using (var stream = new MemoryStream(ImageWorkbook.Build(clean, CancellationToken.None)))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
                Checks.Assert(zip.GetEntry("xl/worksheets/sheet2.xml") == null &&
                    !Part(zip, "xl/workbook.xml").OuterXml.Contains("재확인") &&
                    !Part(zip, "xl/_rels/workbook.xml.rels").OuterXml.Contains("sheet2.xml") &&
                    !Part(zip, "[Content_Types].xml").OuterXml.Contains("sheet2.xml"),
                    "clean results have no empty review sheet or dangling references");
            }
            var repeated = new[] { new ImageLabel { Path = "a.png", Status = "read", Serial = "=Ab" },
                new ImageLabel { Path = "b.png", Status = "read", Serial = "=aB" } };
            using (var stream = new MemoryStream(ImageWorkbook.Build(repeated, CancellationToken.None)))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
                var review = Part(zip, "xl/worksheets/sheet2.xml");
                Checks.Assert(review.GetElementsByTagName("row").Count == 3 && review.GetElementsByTagName("f").Count == 0 &&
                    review.InnerText.Contains("=Ab") && review.InnerText.Contains("=aB"),
                    "case-insensitive duplicates retain the two original literal serials on the review sheet");
            }
        }
    }
}
