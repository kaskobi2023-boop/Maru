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
    internal static class ContextRetentionChecks
    {
        private const string Initial = "검사 대상은 연습용 뷰어입니다. 실행 로그를 확인해 줘.";
        private const string Restriction = "수정하지 말고 보고만 해줘";
        private const string Conclusion = "연습용 뷰어의 설정 검사만 남았습니다.";
        private const string Continue = "계속해";
        private const int Page = 24000, Reads = 13;
        private static readonly Func<CancellationToken, Task<string>> Access = ct => Task.FromResult("fixture");

        private sealed class Model : HttpMessageHandler
        {
            internal Func<Obj, HttpResponseMessage> Respond;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var input = Json.Parse(await request.Content.ReadAsStringAsync());
                return Respond(input);
            }
        }

        private static HttpResponseMessage Reply(params object[] output)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("data: " + Json.Encode(new { type = "response.completed",
                    response = new { status = "completed", output } }) + "\n\n", Encoding.UTF8, "text/event-stream")
            };
        }

        private static Obj User(string text)
        {
            return new Obj { { "role", "user" }, { "content", text } };
        }

        private static Obj Say(string text)
        {
            return Json.Parse(Json.Encode(new { type = "message", role = "assistant",
                content = new[] { new { type = "output_text", text } } }));
        }

        private static Obj Read(int index)
        {
            return Json.Parse(Json.Encode(new { type = "function_call", @namespace = "local", name = "read",
                call_id = "page-" + index, arguments = Json.Encode(new { path = "시험.txt", offset = index * Page }) }));
        }

        private static string[] Users(Obj payload)
        {
            return payload.Items("input").Where(i => i.Text("role") == "user").Select(i => i.Text("content")).ToArray();
        }

        private static bool ValidPairs(Obj payload, int expected = -1)
        {
            var calls = new HashSet<string>();
            var completed = new HashSet<string>();
            foreach (var item in payload.Items("input")) {
                string id = item.Text("call_id");
                if (item.Text("type") == "function_call" && (id.Length == 0 || !calls.Add(id))) return false;
                if (item.Text("type") == "function_call_output" && (!calls.Contains(id) || !completed.Add(id))) return false;
            }
            return calls.SetEquals(completed) && (expected < 0 || expected == calls.Count);
        }

        private static async Task ShortHistory(string folder, Workspace area)
        {
            var record = ChatRecord.New("fixture", folder, "짧은 대화");
            for (int i = 0; i < 50; i++)
                record.Turns.Add(new List<object> { User("질문 " + i), Say("답변 " + i) });
            var expected = record.Turns.SelectMany(t => t).Concat(new object[] { User(Continue) }).ToArray();
            var model = new Model();
            model.Respond = body => {
                Checks.Assert(Json.Encode(body["input"]) == Json.Encode(expected),
                    "all 50 short turns reach the model in order regardless of the 20-row UI page");
                return Reply(Say(Conclusion));
            };
            using (var api = new Service(model))
                await new Agent(api, area, (k,v) => {}, record).Ask(Continue, "fixture", Access, CancellationToken.None);
        }

        private static async Task GrowingTurn(string folder, Workspace area, string profile)
        {
            // The previous cutoff lost an entire turn once 13 reads contributed 312,000 characters.
            string file = Path.Combine(folder, "시험.txt");
            string[] pages = Enumerable.Range(0, Reads).Select(i => new string((char)('가' + i), Page)).ToArray();
            File.WriteAllText(file, String.Concat(pages), new UTF8Encoding(false));
            var record = ChatRecord.New("fixture", folder, Initial);
            var inbox = new TurnSteering();
            int requested = 0, executed = 0, largest = 0, continuations = 0;
            bool paired = true;
            var model = new Model();
            model.Respond = body => {
                largest = Math.Max(largest, Json.Encode(body["input"]).Length);
                paired &= ValidPairs(body, requested);
                if (requested < Reads) return Reply(Read(requested++));
                Checks.Assert(Users(body).SequenceEqual(new[] { Initial, Restriction }),
                    "current request and steering survive a large tool sequence");
                Checks.Assert(body.Items("input").Any(i => i.Text("type") == "function_call_output" &&
                    i.Text("call_id") == "page-12" && i.Text("output").Contains(pages[12].Substring(0, 40))),
                    "the last read contributes evidence to the current request");
                return Reply(Say(Conclusion));
            };
            using (var api = new Service(model)) {
                var agent = new Agent(api, area, (kind, text) => {
                    if (kind != "result") return;
                    if (Json.Parse(text).Text("text") != pages[executed++]) throw new InvalidDataException("Read fixture mismatch");
                    if (executed == 6) {
                        string error;
                        if (!inbox.TryQueue(Restriction, out error)) throw new InvalidOperationException(error);
                    }
                }, record);
                await agent.Ask(Initial, "fixture", Access, CancellationToken.None, fullAccess:true, steering:inbox);
                Checks.Assert(requested == Reads && executed == Reads && paired,
                    "all 13 actual reads are issued exactly once with 13 matched call IDs");
                Checks.Assert(Json.Encode(record.Turns[0]).Length > 300000 && largest <= 300000,
                    "every model request is bounded as the active turn grows beyond 300,000 characters");

                var store = new History(profile, "fixture");
                store.Save(record);
                var restored = new History(profile, "fixture").Read(record.Id);
                model.Respond = body => {
                    continuations++;
                    Checks.Assert(Users(body).SequenceEqual(new[] { Initial, Restriction, Continue }) &&
                        body.Items("input").Any(i => i.Text("role") == "assistant" &&
                            i.Items("content").Any(part => part.Text("text").Contains(Conclusion))),
                        "continue includes original request, steering restriction and last conclusion" +
                        (continuations == 2 ? " after reopening the encrypted thread" : " in the same session"));
                    Checks.Assert(ValidPairs(body) && Json.Encode(body["input"]).Length <= 300000,
                        "compacted history has no orphaned or duplicate calls and fits the request budget");
                    return Reply(Say("확인했습니다."));
                };
                await agent.Ask(Continue, "fixture", Access, CancellationToken.None, fullAccess:true);
                await new Agent(api, area, (k,v) => {}, restored).Ask(Continue, "fixture", Access, CancellationToken.None, fullAccess:true);
                Checks.Assert(continuations == 2 && new[] { record, restored }.All(chat => chat.Turns[0].OfType<Obj>()
                    .Where(i => i.Text("type") == "function_call_output")
                    .Select(i => Json.Parse(i.Text("output")).Text("text")).SequenceEqual(pages)),
                    "compaction preserves all original Korean tool results in memory and in encrypted storage");
            }
        }

        private static async Task LongHistory(string folder, Workspace area)
        {
            const string recent = "네트워크 설정도 그대로 둬.";
            var record = ChatRecord.New("fixture", folder, Initial);
            for (int i = 0; i < 22; i++) {
                var turn = new List<object> { User(i == 0 ? Initial : "추가 점검 " + i) };
                if (i == 0) turn.Add(User(Restriction));
                if (i == 21) turn.Add(User(recent));
                turn.Add(Read(2*i));
                turn.Add(Read(2*i + 1));
                for (int j = 2*i; j < 2*i+2; j++)
                    turn.Add(RepairJournal.Result("page-" + j, Json.Encode(new { text = new string('일', 15600), next = -1 })));
                turn.Add(Say(i == 21 ? Conclusion : "점검 결과 " + i));
                record.Turns.Add(turn);
            }
            var before = Json.Encode(record.Turns);
            var model = new Model();
            model.Respond = body => {
                string[] relevant = Users(body).Where(s => s == Initial || s == Restriction || s == recent || s == Continue).ToArray();
                Checks.Assert(relevant.SequenceEqual(new[] { Initial, Restriction, recent, Continue }) &&
                    Json.Encode(body["input"]).Contains(Conclusion),
                    "first and recent restrictions stay in chronological order across many large turns");
                Checks.Assert(ValidPairs(body) && Json.Encode(body["input"]).Length <= 300000 &&
                    body.Items("input").Any(i => i.Text("type") == "function_call_output"),
                    "multi-call turns retain bounded evidence and only complete call/result pairs");
                return Reply(Say("추가 변경은 없습니다."));
            };
            using (var api = new Service(model))
                await new Agent(api, area, (k,v) => {}, record).Ask(Continue, "fixture", Access, CancellationToken.None, readOnly:true);
            Checks.Assert(Json.Encode(record.Turns.Take(22).ToArray()) == before,
                "compaction never edits source items or drops stored turns");
        }

        private static HttpResponseMessage Rejected(int status, string code)
        {
            var response = new { error = new { code } };
            if (status == 0) return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("data: " + Json.Encode(new { type = "response.failed", response }) +
                    "\n\n", Encoding.UTF8, "text/event-stream")
            };
            return new HttpResponseMessage((HttpStatusCode)status) {
                Content = new StringContent(Json.Encode(response), Encoding.UTF8, "application/json")
            };
        }

        private static async Task Retry(string root, string label, int status, string code, bool retry, bool succeeds)
        {
            // Fail only after a real, approved change. No retry should re-run either local tool.
            string folder = Directory.CreateDirectory(Path.Combine(root, "context-" + label)).FullName;
            File.WriteAllText(Path.Combine(folder, "시험.txt"), new string('끝', Page), new UTF8Encoding(false));
            const string request = "시험 표시 파일을 한 번 만들고 시험.txt를 확인해 줘.";
            var record = ChatRecord.New("fixture", folder, request);
            int sent = 0, approved = 0, results = 0, rejectedLength = 0;
            var area = new Workspace(folder, Path.Combine(folder, "backups"), r => { approved++; return true; }, s => {});
            var model = new Model();
            model.Respond = body => {
                if (++sent == 1) return Reply(new { type = "function_call", @namespace = "local", name = "create",
                    call_id = "receipt", arguments = Json.Encode(new { path = "receipt.txt", content = "ok", reason = "표시 파일" }) }, Read(0));
                var size = Json.Encode(body["input"]).Length;
                if (sent == 2) { rejectedLength = size; return Rejected(status, code); }
                if (sent > 3 || !retry) throw new InvalidOperationException("Unexpected retry for " + label);
                Checks.Assert(size < rejectedLength && Users(body).SequenceEqual(new[] { request }) &&
                    ValidPairs(body, 2) && body.Items("input").Any(i => i.Text("call_id") == "receipt" && i.Text("output").Contains("receipt.txt")),
                    label + " retry shrinks the prompt while preserving the instruction and the completed write result");
                return succeeds ? Reply(Say("점검을 마쳤습니다.")) : Rejected(status, code);
            };
            bool failed = false;
            using (var api = new Service(model)) {
                var agent = new Agent(api, area, (k,v) => { if (k == "result") results++; }, record);
                try { await agent.Ask(request, "fixture", Access, CancellationToken.None); }
                catch (ServiceError) { failed = true; }
            }
            Checks.Assert(failed != succeeds && sent == (retry ? 3 : 2) && approved == 1 && results == 2 &&
                File.ReadAllText(Path.Combine(folder, "receipt.txt")) == "ok" &&
                record.Turns.Count == 1 && record.Turns[0].OfType<Obj>().Count(i => i.Text("type") == "function_call_output") == 2,
                label + " has bounded model attempts and never repeats the completed local operations");
        }

        private static async Task RejectSmallPrompt(Workspace area)
        {
            int attempts = 0;
            bool failed = false;
            var model = new Model { Respond = body => { attempts++; return Rejected(400, "context_length_exceeded"); } };
            using (var api = new Service(model)) {
                try { await new Agent(api, area, (k,v) => {}).Ask(Initial, "fixture", Access, CancellationToken.None); }
                catch (ServiceError) { failed = true; }
            }
            Checks.Assert(failed && attempts == 1, "no retry when a short prompt offers nothing to compact");
        }

        internal static async Task Run(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "context-work")).FullName;
            var area = new Workspace(folder, Path.Combine(root, "context-backups"), r => false, s => {});
            await ShortHistory(folder, area);
            await GrowingTurn(folder, area, Path.Combine(root, "context-profile"));
            await LongHistory(folder, area);
            await Retry(root, "smaller-request", 400, "context_length_exceeded", true, true);
            await Retry(root, "rejected-twice", 400, "context_length_exceeded", true, false);
            await Retry(root, "other-error", 400, "invalid_request_error", false, false);
            await Retry(root, "rate-limit", 429, "context_length_exceeded", false, false);
            await Retry(root, "stream-failure", 0, "context_length_exceeded", false, false);
            await RejectSmallPrompt(area);
        }
    }
}
