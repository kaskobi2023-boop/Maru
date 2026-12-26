using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class WebChecks
    {
        private static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Web test failed: " + label);
        }

        private sealed class Reply : MemoryStream
        {
            internal Reply(string response) : base(Encoding.UTF8.GetBytes("HTTP/1.1 " + response)) { }

            public override void Write(byte[] buffer, int offset, int count)
            {
                string request = Encoding.ASCII.GetString(buffer, offset, count);
                Check(request.StartsWith("GET ", StringComparison.Ordinal) && !request.Contains("Authorization:") &&
                    !request.Contains("Cookie:") && !request.Contains("Referer:"), "anonymous GET");
            }
        }

        private static async Task Reject(Func<Task<string>> operation)
        {
            try { await operation(); }
            catch (InvalidDataException) { return; }
            catch (IOException) { return; }
            throw new Exception("Expected web refusal");
        }

        internal static async Task Run(string root)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "web-" + Guid.NewGuid().ToString("N"))).FullName;
            var reviews = new List<Review>();
            bool approve = false;
            int effects = 0;
            var work = new Workspace(dir, null, r => { reviews.Add(r); return approve; }, s => {});
            var calls = new List<Uri>();
            var replies = new Queue<string>();
            var args = new Obj { { "url", "https://example.org/start" }, { "reason", "테스트" },
                { "query", "한글 & 검색" }, { "path", "하위/download.bin" } };
            Action onConnect = null;
            Func<Uri, CancellationToken, Stream> connect = (u, ct) => {
                Check(approve && effects > 0 && reviews.Count > 0, "approval and steering before I/O");
                calls.Add(u);
                if (onConnect != null) onConnect();
                return new Reply(replies.Dequeue());
            };
            Func<string, Task<string>> run = name => WebTools.RunWith(name, args, work, CancellationToken.None, () => effects++, connect);
            foreach (string name in new[] { "web_search", "web_open", "web_download" })
                Check(WebTools.IsTool(name) && (await run(name)).Contains("거절"), "decline " + name);
            Check(calls.Count == 0 && reviews.Count == 3 && reviews.All(r => r.IsCommand && r.Reason == "테스트") &&
                Directory.GetFileSystemEntries(dir).Length == 0, "no I/O if declined");
            approve = true;
            foreach (string address in new[] { "http://example.org/", "https://example.org:8443/", "https://user:pass@example.org/",
                "https://localhost/", "https://host.local/", "https://127.0.0.1/", "https://[::1]/", "https://[fe80::1]/",
                "https://[::ffff:192.168.1.1]/", "https://10.1.2.3/", "https://169.254.169.254/", "https://example.org/?token=abc" }) {
                args["url"] = address;
                await Reject(() => run("web_open"));
            }
            foreach (string ip in new[] { "0.0.0.0", "172.31.1.2", "100.64.0.1", "192.0.2.12", "224.0.0.1", "fd00::1", "2001:db8::1" })
                Check(!WebTools.PublicAddress(IPAddress.Parse(ip)), "blocked address " + ip);
            Check(calls.Count == 0 && reviews.Count == 3, "URL validation before approval");
            args["url"] = "https://example.org/start";
            replies.Enqueue("302 Found\r\nLocation: https://192.168.1.1/test\r\n\r\n");
            await Reject(() => run("web_open"));
            Check(calls.Count == 1, "block private redirect");
            replies.Enqueue("302 Found\r\nLocation: /next\r\nSet-Cookie: test=1\r\n\r\n");
            replies.Enqueue("200 OK\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<style>hidden</style><script>alert(1)</script><p>한글 &amp; text</p>");
            Obj open = Json.Parse(await run("web_open"));
            Check(open.Text("url") == "https://example.org/next" && open.Text("text") == "한글 & text" && open.Number("next") == -1, "plain HTML");
            replies.Enqueue("200 OK\r\nContent-Type: text/plain\r\n\r\n" + new string('x', 11999) + "😀");
            Check(Json.Parse(await run("web_open")).Number("next") == 11999, "surrogate boundary");
            args["offset"] = 2;
            replies.Enqueue("200 OK\r\nTransfer-Encoding: chunked\r\nContent-Type: text/plain\r\n\r\n3\r\nabc\r\n2\r\nde\r\n0\r\n\r\n");
            Check(Json.Parse(await run("web_open")).Text("text") == "cde", "offset and chunk decoding");
            args.Remove("offset");
            replies.Enqueue("200 OK\r\nContent-Type: text/html\r\n\r\n<a href='/help'>도움</a><a href='/a.zip'>파일</a><a href='https://10.0.0.1/'>내부</a>");
            var links = Json.Parse(await run("web_open")).Items("links").ToList();
            Check(links.Count == 2 && links[0].Text("url") == "https://example.org/a.zip", "safe source links and download URLs");
            replies.Enqueue("200 OK\r\nContent-Type: application/octet-stream\r\n\r\nabc");
            await Reject(() => run("web_open"));
            replies.Enqueue("200 OK\r\nContent-Length: 2097153\r\n\r\n");
            await Reject(() => run("web_open"));
            replies.Enqueue("200 OK\r\nContent-Type: text/html\r\n\r\n<a href='//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Fdoc&amp;rut=r' class='result-link'>자료</a><td class='result-snippet'>본문</td>");
            Obj hit = Json.Parse(await run("web_search")).Items("results").Single();
            Check(hit.Text("url") == "https://example.org/doc" && hit.Text("snippet") == "본문" && calls.Last().Query.Contains("%26"), "search links");
            replies.Enqueue("429 Slow\r\n\r\n");
            string code = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://example.org/other")).TrimEnd('=');
            replies.Enqueue("200 OK\r\n\r\n<h2><a href='https://www.bing.com/ck/a?!&amp;u=a1" + code + "'>결과</a></h2><p>다른 결과</p>");
            Check(Json.Parse(await run("web_search")).Items("results").Single().Text("url") == "https://example.org/other", "fallback link");
            replies.Enqueue("202 Challenge\r\n\r\n");
            replies.Enqueue("200 OK\r\n\r\nno hits");
            Check(Json.Parse(await run("web_search")).Text("message") != "", "no fabricated hits");

            string path = work.Resolve(args.Text("path"));
            string folder = Path.GetDirectoryName(path);
            const string payload = "200 OK\r\nContent-Length: 3\r\n\r\nabc";
            args["path"] = "../escape.bin";
            await Reject(() => run("web_download"));
            args["path"] = "하위/download.bin";
            args["sha256"] = new string('0', 64);
            replies.Enqueue(payload);
            await Reject(() => run("web_download"));
            replies.Enqueue("200 OK\r\nContent-Length: 4\r\n\r\nabc");
            await Reject(() => run("web_download"));
            replies.Enqueue("200 OK\r\nContent-Length: 134217729\r\n\r\n");
            await Reject(() => run("web_download"));
            args["sha256"] = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            using (var cancel = new CancellationTokenSource()) {
                onConnect = cancel.Cancel;
                replies.Enqueue(payload);
                try {
                    await WebTools.RunWith("web_download", args, work, cancel.Token, null, connect);
                    throw new Exception("expected cancellation");
                } catch (OperationCanceledException) { }
                onConnect = null;
            }
            Check(!Directory.EnumerateFiles(folder).Any(), "cleanup on failures and cancellation");
            replies.Enqueue(payload);
            Obj saved = Json.Parse(await run("web_download"));
            Check(File.ReadAllText(path) == "abc" && saved.Text("sha256") == args.Text("sha256").ToUpperInvariant() &&
                saved.Text("signature") != "" && !(bool)saved.Value("executed"), "verified save and signature status");
            await Reject(() => run("web_download"));
            args["path"] = "하위/race.bin";
            string race = work.Resolve(args.Text("path"));
            onConnect = () => File.WriteAllText(race, "keep");
            replies.Enqueue(payload);
            await Reject(() => run("web_download"));
            Check(File.ReadAllText(race) == "keep" && Directory.GetFiles(folder).Length == 2 && replies.Count == 0, "recheck existing destination");
        }
    }
}

