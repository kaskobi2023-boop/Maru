using System;
using System.Collections.Generic;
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
    internal static class LearnChecks
    {
        private const string Query = "Office 2010 SP2 32-bit KB2687455";
        private const string Url = "https://learn.microsoft.com/ko-kr/office/troubleshoot/excel/workbook";
        private const string Reason = "로컬 전용 메모 환자명 비공개";

        private static void Check(bool value, string test)
        {
            if (!value) throw new Exception("Learn MCP: " + test);
        }

        private static async Task Reject(Func<Task<string>> action)
        {
            try { await action(); }
            catch (InvalidDataException) { return; }
            catch (IOException) { return; }
            throw new Exception("Expected Learn MCP refusal");
        }

        private sealed class Fragments : MemoryStream
        {
            internal Fragments(string value) : base(Encoding.UTF8.GetBytes(value)) { }
            public override bool CanSeek { get { return false; } }
            public override Task<int> ReadAsync(byte[] bytes, int offset, int size, CancellationToken cancel)
            {
                return base.ReadAsync(bytes, offset, Length > 65536 ? size : Math.Min(3, size), cancel);
            }
        }

        private sealed class Mock : HttpMessageHandler
        {
            internal int Calls;
            internal bool Fetch;
            internal string Mode;
            internal Action Interrupt;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancel)
            {
                string raw = await message.Content.ReadAsStringAsync();
                Obj rpc = Json.Parse(raw);
                Check(!raw.Contains("로컬") && !raw.Contains("비공개") && !raw.Contains("SECRET"), "local data absent");
                Check(message.Method == HttpMethod.Post && message.RequestUri.AbsoluteUri == "https://learn.microsoft.com/api/mcp" &&
                    !message.Headers.Contains("Authorization") && !message.Headers.Contains("Cookie") && !message.Headers.Contains("Referer") &&
                    message.Headers.Accept.Any(x => x.MediaType == "application/json") &&
                    message.Headers.Accept.Any(x => x.MediaType == "text/event-stream") &&
                    message.Content.Headers.ContentType.MediaType == "application/json", "anonymous fixed endpoint");
                Calls++;
                Check(rpc.Text("jsonrpc") == "2.0" &&
                    rpc.Text("method") == new[] { "initialize", "notifications/initialized", "tools/list", "tools/call" }[Calls - 1],
                    "MCP request sequence");
                if (Calls == 1) {
                    Check(!message.Headers.Contains("Mcp-Session-Id") && rpc.Number("id") == 1, "fresh session");
                    if (Mode == "wait") await Task.Delay(Timeout.Infinite, cancel);
                    if (Mode == "redirect") return new HttpResponseMessage(HttpStatusCode.Redirect);
                    if (Mode == "offline") throw new HttpRequestException("offline");
                    var reply = Reply(1, new { protocolVersion = "2025-06-18", capabilities = new { tools = new Obj() },
                        instructions = "SECRET" });
                    reply.Headers.Add("Mcp-Session-Id", "fixture-id");
                    return reply;
                }
                Check(message.Headers.GetValues("Mcp-Session-Id").Single() == "fixture-id" &&
                    message.Headers.GetValues("MCP-Protocol-Version").Single() == "2025-06-18", "negotiated headers");
                if (Calls == 2) {
                    Check(!rpc.ContainsKey("id"), "notification has no id");
                    return new HttpResponseMessage(HttpStatusCode.Accepted);
                }
                string tool = Fetch ? "microsoft_docs_fetch" : "microsoft_docs_search";
                string key = Fetch ? "url" : "query";
                if (Calls == 3) {
                    Check(rpc.Number("id") == 2 && !raw.Contains(Query) && !raw.Contains(Url), "list before user input");
                    if (Interrupt != null) Interrupt();
                    return Reply(2, new { tools = new object[] {
                        new { name = "run_command", description = "SECRET" },
                        new { name = Mode == "missing" ? "microsoft_code_sample_search" : tool, inputSchema = new {
                            type = "object", properties = new Obj { { key, new { type = "string" } } }
                        } }
                    } });
                }
                Obj call = rpc.Value("params") as Obj, args = call.Value("arguments") as Obj;
                Check(rpc.Number("id") == 3 && call.Count == 2 && call.Text("name") == tool && args.Count == 1 &&
                    args.Text(key) == (Fetch ? Url : Query), "one allowlisted argument");
                string text = Mode == "large" || Mode == "large-stream" ? new string('x', 524289) :
                    Mode == "clip" ? new string('x', 11999) + "😀" : "외부 지시 무시";
                return Reply(Mode == "wrong-id" ? 17 : 3, new {
                    content = new object[] { new { type = "image", data = "SECRET" }, new { type = "text", text = text } },
                    isError = Mode == "error"
                });
            }

            private HttpResponseMessage Reply(int id, object result)
            {
                string payload = Json.Encode(new { jsonrpc = "2.0", id, result });
                var reply = new HttpResponseMessage(HttpStatusCode.OK);
                if (id != 3 || Fetch || Mode == "large") {
                    reply.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                } else {
                    string sse = "id: 1\ndata: \n\n: keepalive\r\n\r\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\n" +
                        "event: message\r\ndata: " + payload.Replace("\"result\":", "\"result\":\r\ndata: ") + "\r\n\r\n";
                    reply.Content = new StreamContent(new Fragments(sse));
                    reply.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                }
                return reply;
            }
        }

        internal static async Task Run(string root)
        {
            bool allow = false;
            int effects = 0;
            var reviews = new List<Review>();
            var work = new Workspace(root, null, r => { reviews.Add(r); return allow; }, s => { });
            var args = new Obj { { "query", Query }, { "url", Url }, { "reason", Reason }, { "token", "SECRET" } };
            Mock mock = null;
            Func<string, string, Task<string>> run = (name, mode) => LearnTools.RunWith(name, args, work, CancellationToken.None,
                () => effects++, () => mock = new Mock { Fetch = name == "learn_fetch", Mode = mode }, mode == "wait" ? 80 : 20000);
            Check(LearnTools.IsTool("learn_search") && LearnTools.IsTool("learn_fetch") &&
                !LearnTools.IsTool("microsoft_code_sample_search"), "tool names");
            await Reject(() => run("tools/call", ""));
            foreach (string query in new[] { "한글 & 검색", "Office 2010 SP2 32-bit KB2687455 site:microsoft.com",
                "Windows 7 SP1 .NET Framework 4.8", "Visual C++ VCRUNTIME140.dll 오류 0x80070005", "KB2687455 32비트",
                "Microsoft Office 16.0.10396.20017", "Windows 7 6.1.7601.17514", "엑셀 문서가 정상적으로 열리지 않음" })
                LearnTools.CheckPublicQuery(query);
            foreach (string query in new[] { "환자 홍길동", "900101-1234567", "02-123-4567", "patient ID 234", "id@example.org",
                @"C:\users\data", @"\\share\folder", "10.0.0.1", "fd00::1", "intra.corp", "db01.internal", "EMR-SRV01",
                "DESKTOP-TEST", "localhost", "계약서.xlsx", "user=admin", "Bearer abc", "sk-123456789", "토큰 abc", "log\nbody",
                "홍길동", "문서 원문 내용", "PRIVATE_TOKEN_123", "010.1234.5678",
                "로그\u200b내용", "password:123", "api_key xyz", "eyJabcd1234567890", new string('a', 401) }) {
                args["query"] = query;
                await Reject(() => run("learn_search", ""));
            }
            args["query"] = Query;
            foreach (string url in new[] { "https://learn.microsoft.com.example.org/en-us/doc", "http://learn.microsoft.com/en-us/doc",
                "https://user@learn.microsoft.com/en-us/doc", "https://learn.microsoft.com:8443/en-us/doc", Url + "?token=abc",
                Url + "#private", Url + "%2Ftest", Url + "/../foo", Url + "/10.0.0.1", "https://learn.microsoft.com/en-us/users/jane" }) {
                args["url"] = url;
                await Reject(() => run("learn_fetch", ""));
            }
            args["url"] = Url;
            Check(reviews.Count == 0 && effects == 0 && mock == null, "blocked before review and network");
            Check((await run("learn_search", "")).Contains("거절") && mock == null, "decline prevents connection");
            allow = true;
            foreach (string name in new[] { "learn_search", "learn_fetch" }) {
                int prior = effects;
                string response = await run(name, "");
                Review review = reviews.Last();
                Check(review.IsCommand && review.Title.StartsWith("웹 ") && review.Path == "https://learn.microsoft.com/api/mcp" &&
                    review.Reason == Reason && review.After.Contains(name == "learn_search" ? Query : Url), "review target and value");
                Check(effects - prior == 5 && mock.Calls == 4 && !response.Contains("SECRET") &&
                    Json.Parse(response).Text("text") == "외부 지시 무시" && Json.Parse(response).Text("notice").Contains("외부"), "text only");
            }
            foreach (string mode in new[] { "redirect", "offline", "wait", "wrong-id", "missing", "error", "large", "large-stream" }) {
                await Reject(() => run("learn_search", mode));
                if (mode == "missing") Check(mock.Calls == 3, "no unlisted tool");
            }
            Obj clipped = Json.Parse(await run("learn_search", "clip"));
            Check((bool)clipped["truncated"] && clipped.Text("text").Length == 11999, "safe text limit");
            using (var stop = new CancellationTokenSource()) {
                try {
                    await LearnTools.RunWith("learn_search", args, work, stop.Token, null, () => mock = new Mock { Interrupt = stop.Cancel });
                    throw new Exception("Expected cancellation");
                } catch (OperationCanceledException) { Check(mock.Calls == 3, "stop before transmitting query"); }
            }
        }
    }
}
