using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class JournalChecks
    {
        private sealed class ModelReplies : HttpMessageHandler
        {
            internal readonly Queue<Func<Obj, object[]>> Replies = new Queue<Func<Obj, object[]>>();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                var payload = Json.Parse(await request.Content.ReadAsStringAsync());
                var output = Replies.Dequeue()(payload);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(new {
                    type = "response.completed", response = new { status = "completed", output }
                }) + "\n\n") };
            }
        }

        private static Obj Call(string id, string tool, object args)
        {
            return new Obj { { "type","function_call" }, { "namespace","local" }, { "call_id",id }, { "name",tool }, { "arguments",Json.Encode(args) } };
        }

        private static readonly object Answer = new { type = "message", role = "assistant",
            content = new[] { new { type = "output_text", text = "확인했습니다." } } };

        internal static async Task Run(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "journal-work")).FullName;
            string profile = Path.Combine(root, "before-stop"), copy = Path.Combine(root, "after-stop");
            string config = Path.Combine(work, "example.ini");
            File.WriteAllText(config, "mode=old");
            var storage = new History(profile, "test");
            var chat = ChatRecord.New("test", work, "수리");
            chat.Pending = true;
            var provider = new ModelReplies();
            var step = Call("edit", "replace", new { path = "example.ini", old_text = "old", new_text = "new", reason = "수정" });
            var later = Call("later", "create", new { path = "unexpected.txt", content = "unexpected", reason = "다음 단계" });
            provider.Replies.Enqueue(req => new object[] { step, later });
            // Take the exact persisted state after replacement and before the tool returns to the agent.
            var workspace = new Workspace(work, Path.Combine(root, "journal-backup"), r => true, msg => {
                foreach (string source in Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories)) {
                    string destination = Path.Combine(copy, source.Substring(profile.Length + 1));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.Copy(source, destination);
                }
            });
            Func<CancellationToken, Task<string>> access = ct => Task.FromResult("fixture");
            using (var service = new Service(provider)) {
                var agent = new Agent(service, workspace, (kind, value) => {
                    if (kind == "result") throw new OperationCanceledException();
                }, chat, null, null, storage);
                try { await agent.Ask("고쳐 줘", "fixture", access, CancellationToken.None); }
                catch (OperationCanceledException) { }
                var restoredStore = new History(copy, "test");
                var restored = restoredStore.Read(chat.Id);
                Checks.Assert(restoredStore.Recover(restored, workspace) && !restoredStore.Recover(restored, workspace),
                    "restart repairs an interrupted call batch once");
                Checks.Assert(restored.Repairs.Single(s => s.Id == "edit").State == "matches_expected" &&
                    File.ReadAllText(config) == "mode=new" && !File.Exists(Path.Combine(work, "unexpected.txt")),
                    "file hash proves the observed post-write state; queued change never executes");
                var visible = new List<string>();
                Agent.Replay(restored, (kind, value) => { if (kind == "tool" || kind == "result") visible.Add(value); });
                Checks.Assert(visible.Count == 4 && visible[0].Contains("example.ini") && visible[1].Contains("일치") &&
                    visible[2].Contains("unexpected.txt") && visible[3].Contains("미실행"),
                    "replayed tool cards show their own correlated recovery results");
                provider.Replies.Enqueue(req => {
                    var items = req.Items("input").Where(i => i.Text("type") == "function_call_output").ToList();
                    Checks.Assert(items.Count == 2 && items[0].Text("call_id") == "edit" && items[0].Text("output").Contains("일치") &&
                        items[1].Text("call_id") == "later" && items[1].Text("output").Contains("미실행"),
                        "resumed model receives one ordered result for every interrupted batch call");
                    return new object[] { Answer };
                });
                await new Agent(service, workspace, (k,v) => {}, restored, () => restoredStore.Save(restored), null, restoredStore)
                    .Ask("이어서 확인", "fixture", access, CancellationToken.None);

                var command = new { command = "Set-Content -LiteralPath unexpected.txt -Value ran", reason = "사용자 요청" };
                var pending = ChatRecord.New("test", work, "중단된 명령");
                Obj original = Call("command1", "powershell", command);
                pending.Turns.Add(new List<object> { original });
                var prepared = RepairJournal.Plan(original);
                prepared.Step.State = "started";
                storage.Save(pending);
                storage.WriteBatch(new RepairBatch { Chat = pending.Id, Turn = 0, Calls = new List<PendingTool> { prepared } });
                provider.Replies.Enqueue(req => new object[] { Call("new_command_id", "powershell", command) });
                provider.Replies.Enqueue(req => {
                    Checks.Assert(req.Items("input").Last().Text("output").Contains("재실행 승인") && !File.Exists(Path.Combine(work, "unexpected.txt")),
                        "uncertain shell action is blocked even with a new model call ID and full access");
                    return new object[] { Answer };
                });
                await new Agent(service, workspace, (k,v) => {}, pending, () => storage.Save(pending), null, storage)
                    .Ask("상태 확인", "fixture", access, CancellationToken.None, null, false, true);
            }
        }
    }
}
