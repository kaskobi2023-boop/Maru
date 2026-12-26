using System;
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
    internal static class LongRunChecks
    {
        private const int Reads = 104;
        private const string Prompt = "긴 작업 확인", Answer = "마지막 결과까지 확인했습니다.";
        private static readonly string Evidence = new string(Enumerable.Range(0, Reads).Select(i => (char)('가' + i)).ToArray());
        private static readonly Func<CancellationToken, Task<string>> Access = ct => Task.FromResult("fixture");

        // Every scenario has a finite script, even if the guard or cancellation regresses.
        private sealed class Endpoint : HttpMessageHandler
        {
            internal int Requests, Tools;
            internal Func<int, bool> Missing = n => false;
            internal Obj LastInput;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                int n = ++Requests;
                object item;
                if (n <= Tools) {
                    bool missing = Missing(n);
                    var args = new Obj { { "path", missing ? "absent.txt" : "evidence.txt" }, { "offset", missing ? 0 : n - 1 } };
                    if (missing) args["reason"] = "retry-" + n;
                    item = new { type = "function_call", name = "read", @namespace = "local",
                        call_id = "read-" + n, arguments = Json.Encode(args) };
                } else {
                    if (n > Tools + 1) throw new Exception("Unexpected request after the long-run fixture completed.");
                    LastInput = Json.Parse(await request.Content.ReadAsStringAsync()).Items("input").Last();
                    item = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = Answer } } };
                }
                var response = new { status = "completed", output = new[] { item } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "data: " + Json.Encode(new { type = "response.completed", response }) + "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }

        internal static async Task Run(string root)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "long-run")).FullName;
            File.WriteAllText(Path.Combine(dir, "evidence.txt"), Evidence, Encoding.UTF8);
            var area = new Workspace(dir, null, r => false, s => { });
            var record = ChatRecord.New("long-run", dir, Prompt);
            var server = new Endpoint { Tools = Reads };
            using (var api = new Service(server))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45))) {
                bool compacted = false;
                var agent = new Agent(api, area, (k, v) => { }, record) { ModelContextTokens = 8192 };
                agent.ContextChanged = (chars, budget, turns, results) => { if (turns > 0 || results > 0) compacted = true; };
                await agent.Ask(Prompt, "fixture", Access, limit.Token, readOnly: true, steering: new TurnSteering());
                Checks.Assert(server.Requests == Reads + 1 && compacted && server.LastInput.Text("call_id") == "read-" + Reads &&
                    Json.Parse(server.LastInput.Text("output")).Text("text") == Evidence.Substring(Reads - 1),
                    "main agent follows more than 100 distinct reads through context reduction to the final model response");
            }
            var storage = new History(root, record.Account);
            storage.Save(record);
            var items = storage.Read(record.Id).Turns.Single().Cast<Obj>().ToArray();
            Checks.Assert(items.Length == 2 * Reads + 2 && items.First().Text("content") == Prompt &&
                items.Last().Items("content").Single().Text("text") == Answer &&
                Enumerable.Range(0, Reads).All(i => items[2 * i + 1].Text("call_id") == "read-" + (i + 1) &&
                    items[2 * i + 2].Text("call_id") == "read-" + (i + 1) &&
                    Json.Parse(items[2 * i + 2].Text("output")).Text("text") == Evidence.Substring(i)),
                "reopening a long turn preserves the original prompt, every call and full result, and the final answer");

            server = new Endpoint { Tools = 42 };
            using (var api = new Service(server))
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                int results = 0;
                bool stopped = false;
                var agent = new Agent(api, area, (k, v) => { if (k == "result" && ++results == 40) stop.Cancel(); });
                try { await agent.Ask(Prompt, "fixture", Access, stop.Token, readOnly: true); }
                catch (OperationCanceledException) { stopped = stop.IsCancellationRequested; }
                Checks.Assert(stopped && results == 40 && server.Requests == 40,
                    "Stop still interrupts a progressing request beyond 32 rounds without another model call");
            }

            server = new Endpoint { Tools = 5, Missing = n => true };
            using (var api = new Service(server))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                var failed = ChatRecord.New("long-run", dir, Prompt);
                var agent = new Agent(api, area, (k, v) => { }, failed, () => storage.Save(failed));
                bool paused = false;
                try { await agent.Ask(Prompt, "fixture", Access, limit.Token, readOnly: true); }
                catch (InvalidOperationException e) { paused = e.Message.Contains("반복"); }
                var saved = storage.Read(failed.Id).Turns.Single().Cast<Obj>().Where(i => i.Text("type") == "function_call_output").ToArray();
                Checks.Assert(paused && server.Requests == 4 && saved.Length == 4 && saved.All(i => i.Text("output").Contains("도구 오류")) &&
                    saved.Select(i => i.Text("output")).Distinct().Count() == 1,
                    "four identical failures are checkpointed then paused despite different request IDs and explanations");
            }

            server = new Endpoint { Tools = 7, Missing = n => n != 4 };
            using (var api = new Service(server))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                int succeeded = 0;
                var agent = new Agent(api, area, (k, v) => { if (k == "result" && v.Contains(Evidence.Substring(3))) succeeded++; });
                await agent.Ask(Prompt, "fixture", Access, limit.Token, readOnly: true);
                Checks.Assert(succeeded == 1 && server.Requests == 8,
                    "successful progress between two groups of three failed calls clears the repetition streak");
            }

            server = new Endpoint { Tools = 4, Missing = n => true };
            using (var api = new Service(server))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                const string redirect = "재시도하지 말고 확인한 내용만 보고해 줘";
                var inbox = new TurnSteering();
                var steered = ChatRecord.New("long-run", dir, Prompt);
                int errors = 0, applied = 0;
                var agent = new Agent(api, area, (k, v) => {
                    if (k == "result" && v.Contains("도구 오류") && ++errors == 4) {
                        string error;
                        if (!inbox.TryQueue(redirect, out error)) throw new Exception(error);
                    }
                    if (k == "steering" && v == redirect) applied++;
                }, steered);
                await agent.Ask(Prompt, "fixture", Access, limit.Token, readOnly: true, steering: inbox);
                Checks.Assert(server.Requests == 5 && errors == 4 && applied == 1 && !inbox.IsOpen && inbox.PendingCount == 0 &&
                    server.LastInput.Text("role") == "user" && server.LastInput.Text("content") == redirect &&
                    steered.Turns.Single().Cast<Obj>().Last().Items("content").Single().Text("text") == Answer,
                    "steering accepted at the fourth failure reaches the model once and allows the final answer");
            }
        }
    }
}
