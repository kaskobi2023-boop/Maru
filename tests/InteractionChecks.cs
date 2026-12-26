using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class InteractionChecks
    {
        private sealed class Mock : HttpMessageHandler
        {
            internal Func<Obj, HttpResponseMessage> Reply;
            internal Task<HttpResponseMessage> Pending;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                if (request.RequestUri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                    return JsonResponse(new { models = new[] { new { slug = "mock", display_name = "테스트 모델", visibility = "list" } } }, HttpStatusCode.OK);
                if (Pending != null) return await Pending.ConfigureAwait(false);
                return Reply(Json.Parse(await request.Content.ReadAsStringAsync().ConfigureAwait(false)));
            }
        }
        private static HttpResponseMessage JsonResponse(object value, HttpStatusCode status)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(Json.Encode(value), Encoding.UTF8, "application/json") };
        }
        private static HttpResponseMessage Done(object item)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                Json.Encode(new { type = "response.completed", response = new { status = "completed", output = new[] { item } } }) +
                "\n\n", Encoding.UTF8, "text/event-stream") };
        }
        private static object Message()
        {
            return new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "점검 완료" } } };
        }
        private static object Call(string name, string id, object args)
        {
            return new { type = "function_call", @namespace = "local", name, call_id = id, arguments = Json.Encode(args) };
        }

        internal static async Task Run(string root)
        {
            foreach (var pair in new[] {
                new[] { "reg.exe add HKCU\\Software\\Fixture", "Set-ItemProperty HKCU:\\Software\\Fixture" },
                new[] { "Restart-Service Fixture", "sc.exe stop Fixture" },
                new[] { "msiexec /i fixture", "Install-Package fixture" }
            }) {
                using (var owner = WindowsChangeGuard.Enter(pair[0])) {
                    bool blocked = false;
                    try { using (WindowsChangeGuard.Enter(pair[1])) { } } catch (IOException) { blocked = true; }
                    Checks.Assert(owner != null && blocked && WindowsChangeGuard.Enter("reg query HKCU\\Software") == null,
                        "maintenance guard detects overlap without blocking queries " + pair[0]);
                }
                using (var again = WindowsChangeGuard.Enter(pair[1])) Checks.Assert(again != null, "maintenance slot released");
            }
            var shell = new Mock();
            int pass = 0;
            shell.Reply = body => ++pass == 1 ? Done(Call("terminal_start", "bg-only", new { shell = "cmd", command = "echo test", reason = "fixture" })) : Done(Message());
            using (var service = new Service(shell)) {
                var record = ChatRecord.New("fixture", root, "terminal");
                var worker = new Agent(service, new Workspace(root, null, review => true, delegate { }), delegate { }, record);
                await worker.Ask("test", "mock", ct => Task.FromResult("fixture"), CancellationToken.None);
                var step = record.Repairs.Single();
                Checks.Assert(step.Tool == "terminal_start" && (step.State == "exited" || step.State == "stopped") &&
                    step.Summary.Contains("exit_code"), "Ask cleanup persists final terminal state instead of stale running marker");
                step.State = "running";
                RepairJournal.InterruptedTerminals(record);
                Checks.Assert(step.State == "unknown" && record.UnconfirmedActions.Contains(step.Fingerprint), "crash leaves an explicit terminal replay guard");
            }
            foreach (string param in new[] { "reasoning.effort", "service_tier", "other", "cancel", "again", "detail" }) {
                var calls = new List<Obj>();
                int prompts = 0;
                var mock = new Mock();
                mock.Reply = body => {
                    calls.Add(body);
                    if (calls.Count == 1 || param == "again") {
                        if (param == "detail") return JsonResponse(new { detail = "Unsupported value: ultrafast" }, (HttpStatusCode)422);
                        return JsonResponse(new { error = new { code = "unsupported_value", message = "Value not supported",
                            param = param == "cancel" || param == "again" ? "reasoning.effort" : param } }, HttpStatusCode.BadRequest);
                    }
                    return Done(Message());
                };
                using (var service = new Service(mock)) {
                    var worker = new Agent(service, new Workspace(root, null, review => false, delegate { }), delegate { });
                    worker.PromptUser = (text, options, retry, cancel) => {
                        if (retry) prompts++;
                        return Task.FromResult(param == "cancel" ? null : "retry");
                    };
                    bool failed = false;
                    try { await worker.Ask("test", "mock", ct => Task.FromResult("fixture"), CancellationToken.None,
                        "ultra", speed:"ultrafast", summaries:false); }
                    catch (ServiceError) { failed = true; }
                    bool expected = param != "cancel" && param != "other" && param != "again";
                    Checks.Assert(failed != expected && prompts == (param == "other" ? 0 : 1) &&
                        calls.Count == (param == "cancel" || param == "other" ? 1 : 2), "Ultra single opt-in retry boundary " + param);
                    if (expected) {
                        bool effort = param == "reasoning.effort";
                        Checks.Assert(calls[0].Text("service_tier") == "ultrafast" && (calls[0].Value("reasoning") as Obj).Text("effort") == "ultra" &&
                            (effort ? !calls[1].ContainsKey("reasoning") && calls[1].Text("service_tier") == "ultrafast" :
                            !calls[1].ContainsKey("service_tier") && (calls[1].Value("reasoning") as Obj).Text("effort") == "ultra") &&
                            Json.Encode(calls[0].Value("input")) == Json.Encode(calls[1].Value("input")), "reset only rejected setting " + param);
                    }
                }
            }
            foreach (int status in new[] { 0, 401, 403, 429, 500 }) {
                var err = ServiceError.From(status, new Obj { { "message", "Unsupported reasoning.effort ultra or service_tier ultrafast" } }, "", false);
                Checks.Assert(!err.RejectedEffort && !err.RejectedSpeed, "no settings retry on HTTP or stream error " + status);
            }
            var endpoint = new Mock();
            int round = 0, reviewCount = 0;
            endpoint.Reply = body => {
                var tools = body.Items("tools").Single().Items("tools").Select(t => t.Text("name")).ToList();
                string last = body.Items("input").Last().Text("output");
                switch (++round) {
                    case 1:
                        Checks.Assert(new[] { "web_search", "web_open", "web_download", "terminal_start", "patch_files", "rollback_patch" }.All(tools.Contains),
                            "web, terminal and batch actions are advertised");
                        return Done(Call("web_search", "web", new { query = "offline test", reason = "test" }));
                    case 2:
                        Checks.Assert(last.Contains("거절"), "web command requires permission before network");
                        return Done(Call("cmd", "fg", new { command = "echo off", reason = "test" }));
                    case 3: return Done(Call("terminal_start", "bg", new { shell = "cmd", command = "echo off", reason = "test" }));
                    default:
                        Checks.Assert(last.Contains("거절") && reviewCount == 2, "terminal cannot repeat a denied foreground command");
                        return Done(Message());
                }
            };
            using (var service = new Service(endpoint)) {
                var worker = new Agent(service, new Workspace(root, null, review => { reviewCount++; return false; }, delegate { }), delegate { });
                await worker.Ask("test", "mock", ct => Task.FromResult("fixture"), CancellationToken.None);
            }
        }

        private static T Field<T>(Window f, string name)
        {
            return (T)typeof(Window).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f);
        }
        private static void Wait(Func<bool> check, string label)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!check() && watch.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(10); }
            if (!check()) throw new TimeoutException(label);
        }

        internal static void Ui(string root)
        {
            var handler = new Mock();
            int seq = 0;
            var answers = new List<string>();
            handler.Reply = body => {
                var latest = body.Items("input").Last();
                if (latest.Text("type") == "function_call_output") {
                    answers.Add(latest.Text("output"));
                    return Done(Message());
                }
                return Done(Call("ask_user", "ask-" + (++seq), new { question = "어느 시점에 오류가 표시되나요?", options = "프로그램을 시작할 때\n화면을 열 때" }));
            };
            using (var profile = new Profile(Path.Combine(root, "interactive-profile")))
            using (var service = new Service(handler)) {
                var account = new Account { ClientId = "offline-interactive", Access = "fixture", Scopes = "chatgpt.tokens.use.direct",
                    Folder = Directory.CreateDirectory(Path.Combine(root, "질문 테스트")).FullName,
                    Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
                profile.Data.Accounts.Add(account);
                profile.Data.Active = account.ClientId;
                using (var f = new Window(profile,service)) {
                    f.ShowInTaskbar = false;
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-4000,-4000);
                    f.Show();
                    f.Size = new Size(980,720);
                    var prompt = Field<PromptBox>(f, "prompt");
                    var send = Field<Button>(f, "send");
                    var sidebar = Field<ProjectSidebar>(f, "sidebar");
                    Action<string> ask = text => {
                        prompt.Text = text;
                        Wait(() => send.Visible && send.Enabled, "sendable");
                        send.PerformClick();
                        Wait(() => Field<Panel>(f,"questionPanel") != null && Field<Panel>(f,"questionPanel").Visible, "question");
                    };
                    ask("실행 오류를 확인해 줘");
                    var box = Field<ComboBox>(f,"answerBox");
                    var ok = Field<Button>(f,"answerSubmit");
                    var skip = Field<Button>(f,"answerSkip");
                    var first = Field<ChatRecord>(f,"conversation").Id;
                    var worker = Field<Agent>(f,"agent");
                    Checks.Assert(worker.AcquireHelper() && worker.AcquireHelper() && !worker.AcquireHelper(), "three slots shared with helpers");
                    Checks.Assert(box.Items.Count == 2 && !ok.Enabled && box.Text == "", "no implicit answer in editable question card");
                    box.Text = "첫 번째 대화의 임시 답변";
                    Field<Button>(f,"reset").PerformClick();
                    prompt.Text = "네 번째 요청";
                    Checks.Assert(!send.Enabled, "two helpers plus one parent prevent a fourth send");
                    worker.ReleaseHelper();
                    Checks.Assert(send.Enabled, "helper release enables new chat");
                    worker.ReleaseHelper();
                    ask("새 대화에서 로그를 확인해 줘");
                    Checks.Assert(box.Text == "" && !ok.Enabled && Field<Dictionary<string,string>>(f,"runStates")[first] == "답변 대기",
                        "unanswered question state is private to first conversation");
                    box.SelectedIndex = 1;
                    ok.PerformClick();
                    Wait(() => send.Visible, "choice completion");
                    Checks.Assert(answers.Count == 1 && answers[0].Contains("화면을 열 때"), "chosen option returned to correct request");
                    sidebar.OpenThread(first);
                    Wait(() => box.Visible, "question restored");
                    Checks.Assert(box.Text == "첫 번째 대화의 임시 답변" && ok.Enabled, "restore custom answer across chats");
                    string build = AppDomain.CurrentDomain.BaseDirectory;
                    using (var image = new Bitmap(f.Width,f.Height)) {
                        f.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(Path.Combine(build, "question-card.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    f.ClientSize = new Size(600,480);
                    Application.DoEvents();
                    var card = Field<Panel>(f,"questionPanel");
                    Checks.Assert(card.Top >= 0 && card.Bottom < Field<Control>(f,"composer").Top && box.Right < skip.Left && skip.Right < ok.Left,
                        "question fits narrow 600x480 window");
                    ok.PerformClick();
                    Wait(() => send.Visible, "answer completion");
                    Checks.Assert(answers.Count == 2 && answers[1].Contains("임시 답변"), "free text reached model once");
                    ask("건너뛰기 확인");
                    skip.PerformClick();
                    Wait(() => send.Visible, "skip");
                    Checks.Assert(answers.Count == 3 && answers[2].Contains("건너뛰"), "skip is not approval");
                    ask("중지 확인");
                    Field<Button>(f,"stop").PerformClick();
                    Wait(() => send.Visible, "question canceled");
                    Checks.Assert(!box.Visible && answers.Count == 3, "stopping a question releases the job without another request");
                    var input = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    handler.Pending = input.Task;
                    prompt.Text = "명령 출력 확인";
                    send.PerformClick();
                    Wait(() => Field<Button>(f,"stop").Visible, "active job for terminal");
                    {
                        var jobs = Field<System.Collections.IDictionary>(f,"jobs");
                        var job = jobs[Field<ChatRecord>(f,"conversation").Id];
                        var tail = job.GetType().GetField("Tail",BindingFlags.NonPublic | BindingFlags.Instance).GetValue(job);
                        tail.GetType().GetMethod("Append",BindingFlags.NonPublic | BindingFlags.Instance)
                            .Invoke(tail, new object[] { new string('A',20000) + "최근 출력" });
                        typeof(Window).GetMethod("RefreshOutput",BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f,null);
                        var output = Field<TextBox>(f,"consoleText");
                        var fold = Field<Button>(f,"consoleToggle");
                        Checks.Assert(output.Visible && output.TextLength <= 8192 && output.Text.EndsWith("최근 출력"), "console shows bounded tail in active chat");
                        fold.PerformClick();
                        Checks.Assert(!output.Visible && fold.Visible, "console tail folds during a job");
                    }
                    input.TrySetResult(Done(Message()));
                    Wait(() => send.Visible, "output cleanup");
                    Checks.Assert(!Field<Button>(f,"consoleToggle").Visible && !Field<TextBox>(f,"consoleText").Visible, "console hidden after completion");
                    f.Close();
                }
            }
        }
    }
}
