using System;
using System.Collections.Generic;
using System.Diagnostics;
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

namespace Maru
{
    internal static class ParallelUiChecks
    {
        private const string A = "프로그램 실행 오류 확인", B = "시스템 로그 점검", C = "설정 파일 변경 내역 검토",
            D = "네 번째 병렬 요청", Extra = "첫 작업만 추가 확인", Failure = "parallel-fixture-rejection",
            Review = "백그라운드 파일 승인", CancelReview = "대기 요청 중지", Refused = "승인 거절 확인", ProtectedFile = "실행금지.txt";
        private static readonly string[] Closing = { "종료 대기 하나", "종료 대기 둘", "종료 대기 셋" };

        // Hold the actual HTTP calls open until the test decides their order of completion.
        // No network, shared account, external program or machine data is used.
        private sealed class Gate
        {
            internal readonly TaskCompletionSource<bool> Release =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal volatile bool Started, Canceled;
        }

        private sealed class Replies : HttpMessageHandler
        {
            internal readonly Dictionary<string, Gate> Calls = new Dictionary<string, Gate>();
            internal int Count, InFlight;
            internal volatile bool Invalid;

            internal Replies()
            {
                foreach (string key in new[] { A, B, C, D, Extra, Review, CancelReview, Refused }) Calls.Add(key, new Gate());
                foreach (string key in Closing) Calls.Add(key, new Gate());
                Calls[Refused].Release.SetResult(true);
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json.Encode(new {
                        models = new object[] {
                            new { slug = "parallel-fixture", display_name = "점검용 모델", visibility = "list" },
                            new { slug = "second-fixture", display_name = "검토용 모델", visibility = "list",
                                supported_reasoning_levels = new[] { new { effort = "ultra" } },
                                service_tiers = new[] { new { id = "ultrafast" } } }
                        }
                    }), Encoding.UTF8, "application/json") };
                var body = Json.Parse(await req.Content.ReadAsStringAsync().ConfigureAwait(false));
                string[] messages = body.Items("input").Where(i => i.Text("role") == "user").Select(i => i.Text("content")).ToArray();
                string key = messages.LastOrDefault() ?? "";
                if (key == D && (body.Text("model") != "second-fixture" || body.Text("service_tier") != "ultrafast" ||
                    (body.Value("reasoning") as Dictionary<string,object>).Text("effort") != "ultra" ||
                    body.Items("tools").Single().Items("tools").Any(t => t.Text("name") == "cmd"))) Invalid = true;
                if (key == Extra && (body.Text("model") != "parallel-fixture" || body.ContainsKey("service_tier"))) Invalid = true;
                if (key == Review && body.Items("input").Any(i => i.Text("type") == "function_call_output"
                    && i.Text("call_id") == "review-file" && i.Text("output").Contains("거절"))) key = Refused;
                Gate gate;
                if (!Calls.TryGetValue(key, out gate) || gate.Started ||
                    !(key == Extra ? messages.SequenceEqual(new[] { A, Extra }) : messages.Length == 1)) {
                    Invalid = true;
                    throw new InvalidOperationException("Mixed or duplicate chat payload");
                }
                Interlocked.Increment(ref Count);
                if (Interlocked.Increment(ref InFlight) > 3) Invalid = true;
                gate.Started = true;
                try {
                    using (cancel.Register(() => gate.Release.TrySetCanceled()))
                        await gate.Release.Task.ConfigureAwait(false);
                } catch (OperationCanceledException) { gate.Canceled = true; throw; }
                finally { Interlocked.Decrement(ref InFlight); }
                if (key == D) return new HttpResponseMessage(HttpStatusCode.BadRequest) {
                    Content = new StringContent(Json.Encode(new { error = new { message = Failure } }), Encoding.UTF8, "application/json") };
                object item = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "완료-" + key } } };
                if (key == Review || key == CancelReview) item = new { type = "function_call", name = "create", @namespace = "local", call_id = "review-file",
                    arguments = Json.Encode(new { path = ProtectedFile, content = "forbidden", reason = "검토 대기 확인" }) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                    Json.Encode(new { type = "response.completed", response = new { status = "completed", output = new[] { item } } }) +
                    "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }

        private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;
        private static T Get<T>(Window f, string name)
        {
            return (T)typeof(Window).GetField(name, Fields).GetValue(f);
        }

        private static void Wait(Func<bool> condition, string step)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 12000) { Application.DoEvents(); Thread.Sleep(10); }
            if (!condition()) throw new TimeoutException("Parallel chat UI did not reach " + step);
        }

        private static void NewThread(Window f)
        {
            var reset = Get<Button>(f, "reset");
            if (!reset.Visible) Get<Button>(f, "toggleSidebar").PerformClick();
            if (!reset.Enabled || !reset.Visible) throw new InvalidOperationException("New chat unavailable during another task");
            reset.PerformClick();
        }

        private static void CaptureParallel(Window f, string name = "parallel-active")
        {
            string executable = Assembly.GetExecutingAssembly().Location;
            if (!String.Equals(Path.GetFileName(executable), "Checks.exe", StringComparison.OrdinalIgnoreCase)) return;
            string build = Path.GetDirectoryName(executable);
            if (!String.Equals(Path.GetFileName(build), ".build", StringComparison.OrdinalIgnoreCase)) return;
            f.Refresh();
            Application.DoEvents();
            using (var image = new Bitmap(f.Width, f.Height)) {
                f.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(build, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        internal static void Run(string root)
        {
            var replies = new Replies();
            using (var profile = new Profile(Path.Combine(root, "parallel-profile")))
            using (var service = new Service(replies)) {
                var account = new Account { ClientId = "offline-parallel", Access = "fixture", Scopes = "chatgpt.tokens.use.direct",
                    Folder = Directory.CreateDirectory(Path.Combine(root, "PC 점검 예시")).FullName,
                    Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
                profile.Data.Accounts.Add(account);
                profile.Data.Active = account.ClientId;
                var history = new History(profile.DirectoryPath, account.ClientId);
                using (var f = new Window(profile, service)) {
                    f.ShowInTaskbar = false;
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-4000, -4000);
                    f.Show();
                    f.Size = new Size(980, 720);
                    var send = Get<Button>(f, "send");
                    var stop = Get<Button>(f, "stop");
                    var steer = Get<Button>(f, "steer");
                    var prompt = Get<PromptBox>(f, "prompt");
                    var sidebar = Get<ProjectSidebar>(f, "sidebar");
                    var threads = Get<List<ChatSummary>>(f, "sidebarThreads");
                    Func<string> text = () => Get<ConversationView>(f, "chat").Transcript;
                    var ids = new Dictionary<string, string>();
                    Action<string> start = key => {
                        prompt.Text = key;
                        Wait(() => send.Visible && send.Enabled, "ready to send " + key);
                        send.PerformClick();
                        Wait(() => replies.Calls[key].Started && stop.Visible && threads.Any(t => t.Title == key), "running " + key);
                        ids.Add(key, threads.Single(t => t.Title == key).Id);
                    };
                    start(A);
                    Checks.Assert(sidebar.Enabled && Get<Button>(f, "reset").Enabled, "running request leaves sidebar and new chat usable");
                    NewThread(f); start(B);
                    NewThread(f); start(C);
                    Checks.Assert(replies.InFlight == 3 && replies.Count == 3 && ids.Values.Distinct().Count() == 3 &&
                        text().Contains(C) && !text().Contains(A) && !text().Contains(B), "three independent requests overlap in one window");
                    var tree = sidebar.Controls.OfType<TreeView>().Single();
                    Checks.Assert(ids.Values.All(id => tree.Nodes.Find(id, true).Any(n => n.ToolTipText.Contains("진행 중"))) &&
                        !Get<Button>(f, "account").Enabled, "sidebar tracks all three jobs and account switching stays locked");
                    CaptureParallel(f);
                    Checks.Assert(Get<ConversationView>(f, "chat").AllowDrop, "newly created transcript supports file drops after switching");
                    // Simulate a granted selection without reading any real window. Only the
                    // current conversation can proceed, and never during someone else's lease.
                    var jobs = Get<System.Collections.IDictionary>(f, "jobs");
                    var selectedJob = jobs[ids[C]];
                    var download = (DownloadControl)selectedJob.GetType().GetField("Downloads", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(selectedJob);
                    using (var finish = new ManualResetEventSlim()) {
                        var simulated = Task.Run(() => download.Run("Office-update.msp", CancellationToken.None, token => {
                            download.Receiving(0, 640L << 20);
                            download.Progress(320L << 20);
                            if (!finish.Wait(15000, token)) throw new TimeoutException("transfer fixture");
                            return "done";
                        }));
                        Wait(() => Get<Panel>(f, "transfer") != null && Get<Panel>(f, "transfer").Visible, "download progress");
                        var panel = Get<Panel>(f, "transfer");
                        Checks.Assert(Get<Label>(f, "transferStatus").Text.Contains("50%") && panel.Bottom <= Get<Control>(f, "composer").Top,
                            "transfer progress fits above composer while three chats run");
                        CaptureParallel(f, "download");
                        Get<Button>(f, "transferExtend").PerformClick();
                        Get<Button>(f, "transferPause").PerformClick();
                        Checks.Assert(download.Paused && download.Status.Contains("120분"), "per-chat pause and extension controls");
                        var switching = Stopwatch.StartNew();
                        sidebar.OpenThread(ids[A]);
                        Wait(() => !panel.Visible && text().Contains(A), "transfer is private to C");
                        Console.WriteLine("Parallel switch " + switching.ElapsedMilliseconds + " ms, private " +
                            Process.GetCurrentProcess().PrivateMemorySize64 + " bytes");
                        sidebar.OpenThread(ids[C]);
                        Wait(() => panel.Visible && text().Contains(C), "paused transfer restored");
                        Get<Button>(f, "transferPause").PerformClick();
                        finish.Set();
                        Wait(() => simulated.IsCompleted && !panel.Visible, "transfer complete");
                        Checks.Assert(simulated.Result == "done" && replies.InFlight == 3 && replies.Count == 3, "transfer updates have no model round trips");
                    }
                    var owner = typeof(Window).GetField("desktopOwner", Fields);
                    owner.SetValue(f, jobs[ids[A]]);
                    var foreground = Get<Agent>(f, "agent");
                    var desktopReady = foreground.BeforeTool("desktop_capture", false, CancellationToken.None);
                    Checks.Assert(!desktopReady.IsCompleted && tree.Nodes.Find(ids[C], true).Any(n => n.ToolTipText.Contains("화면 대기")),
                        "second desktop request cannot enter while a different chat owns the desktop");
                    sidebar.OpenThread(ids[A]);
                    Application.DoEvents();
                    Checks.Assert(owner.GetValue(f) == jobs[ids[A]] &&
                        Get<Agent>(f, "agent").BeforeTool("desktop_controls", false, CancellationToken.None).IsCompleted,
                        "switching conversations preserves the desktop owner's access");
                    typeof(Window).GetMethod("EndDesktopAccess", Fields).Invoke(f, null);
                    Application.DoEvents();
                    Checks.Assert(!desktopReady.IsCompleted, "releasing a desktop does not grant an inactive chat access");
                    sidebar.OpenThread(ids[C]);
                    Wait(() => desktopReady.IsCompleted, "release waiting desktop request in foreground");
                    Checks.Assert(desktopReady.Status == TaskStatus.RanToCompletion, "selected chat may request desktop consent after prior owner releases");
                    Func<bool> newShortcut = () => (bool)typeof(Window).GetMethod("ProcessCmdKey", Fields)
                        .Invoke(f, new object[] { new Message(), Keys.Control | Keys.N });
                    bool shortcut = newShortcut();
                    var second = Get<List<Model>>(f, "choices").Single(m => m.Id == "second-fixture");
                    typeof(Window).GetMethod("SelectModel", Fields).Invoke(f, new object[] { second });
                    typeof(Window).GetField("reasoning", Fields).SetValue(f, "ultra");
                    typeof(Window).GetMethod("SetSpeed", Fields).Invoke(f, new object[] { "ultrafast" });
                    var permissionType = typeof(Window).GetNestedType("Mode", BindingFlags.NonPublic);
                    typeof(Window).GetMethod("SelectMode", Fields).Invoke(f, new[] { Enum.Parse(permissionType, "ReadOnly") });
                    prompt.Text = D;
                    send.PerformClick();
                    Application.DoEvents();
                    Checks.Assert(shortcut && send.Visible && !send.Enabled && prompt.Text == D && replies.Count == 3 && threads.Count == 3,
                        "Ctrl+N opens a fourth draft without starting a fourth job");
                    sidebar.OpenThread(ids[B]);
                    Checks.Assert(steer.Visible && prompt.TextLength == 0, "the unsent fourth prompt does not become a steering instruction");
                    prompt.Text = "두 번째 작업의 초안";
                    sidebar.OpenThread(ids[A]);
                    Checks.Assert(steer.Visible && prompt.TextLength == 0, "switching a running chat keeps steering drafts separate");
                    prompt.Text = Extra;
                    sidebar.OpenThread(ids[B]);
                    Checks.Assert(prompt.Text == "두 번째 작업의 초안" && newShortcut() && prompt.Text == D && !send.Enabled &&
                        replies.Count == 3, "Ctrl+N restores the previous fourth draft independently of unsent steering text");
                    Checks.Assert(Get<Model>(f, "chosen") == second && Get<string>(f, "reasoning") == "ultra" &&
                        Get<string>(f, "tier") == "ultrafast" && Get<object>(f, "mode").ToString() == "ReadOnly",
                        "new draft restores its selected model, effort, tier and read-only permission after a switch");
                    replies.Calls[C].Release.SetResult(true);
                    Wait(() => send.Enabled, "slot released after background completion");
                    Checks.Assert(prompt.Text == D && !text().Contains(C) && !history.Read(ids[C]).Pending,
                        "background completion saves the correct record, preserves the foreground draft and frees one slot");
                    start(D);
                    Checks.Assert(replies.InFlight == 3 && replies.Count == 4, "fourth job starts when a slot is free");
                    if (!sidebar.Visible) Get<Button>(f, "toggleSidebar").PerformClick();
                    sidebar.Controls.OfType<Button>().Single(b => b.Tag is ChatSummary && ((ChatSummary)b.Tag).Id == ids[B]).PerformClick();
                    Wait(() => stop.Visible && stop.Enabled && text().Contains(B), "activate second running chat");
                    var stopping = Stopwatch.StartNew();
                    stop.PerformClick();
                    Wait(() => replies.Calls[B].Canceled && !stop.Visible && send.Visible, "second job stopped");
                    Console.WriteLine("Parallel stop " + stopping.ElapsedMilliseconds + " ms");
                    Checks.Assert(replies.InFlight == 2 && !replies.Calls[A].Canceled && !replies.Calls[D].Canceled &&
                        !text().Contains(D) && !text().Contains(A), "stop affects only the selected running request");
                    sidebar.OpenThread(ids[A]);
                    Wait(() => steer.Visible && text().Contains(A), "activate first running chat");
                    Checks.Assert(prompt.Text == Extra && steer.Enabled, "the first job restores its own unsent steering text");
                    steer.PerformClick();
                    Wait(() => replies.Calls[Extra].Started && text().Contains(Extra), "first chat steering");
                    Checks.Assert(replies.Calls[A].Canceled && !replies.Calls[D].Canceled && !replies.Invalid && replies.InFlight == 2,
                        "steering cancels and replaces only the selected prediction with its own conversation");
                    sidebar.OpenThread(ids[D]);
                    Wait(() => stop.Visible && text().Contains(D), "activate fourth chat");
                    replies.Calls[D].Release.SetResult(true);
                    Wait(() => send.Visible && text().Contains(Failure), "isolated error");
                    Checks.Assert(replies.InFlight == 1 && !replies.Calls[Extra].Canceled && !text().Contains(Extra),
                        "one model rejection does not cancel the remaining chat or leak its input");
                    sidebar.OpenThread(ids[A]);
                    Wait(() => stop.Visible && text().Contains(Extra), "return to steered request");
                    replies.Calls[Extra].Release.SetResult(true);
                    Wait(() => send.Visible && text().Contains("완료-" + Extra), "finish steered request");
                    Checks.Assert(!text().Contains(Failure) && !text().Contains(B) && !text().Contains(C) && !text().Contains(D) &&
                        replies.InFlight == 0 && replies.Count == 5 && !replies.Invalid, "the original chat finishes without duplicate or foreign responses");
                    sidebar.OpenThread(ids[C]);
                    Wait(() => text().Contains("완료-" + C), "read background transcript");
                    Checks.Assert(!text().Contains(Extra) && !text().Contains(Failure) && !stop.Visible,
                        "switching to a finished background thread restores its answer");
                    Checks.Assert(history.Ids().Count() == 4 && ids.All(pair => {
                        var record = history.Read(pair.Value);
                        string turns = Json.Encode(record.Turns);
                        return record.Title == pair.Key && turns.Contains(pair.Key) &&
                            ids.Keys.Where(k => k != pair.Key).All(k => !turns.Contains(k)) &&
                            (pair.Key == A) == turns.Contains(Extra) && (pair.Key != A && pair.Key != C || !record.Pending);
                    }), "encrypted records keep every simultaneous chat and its steering isolated");
                    NewThread(f); start(Review);
                    NewThread(f); start(CancelReview);
                    NewThread(f);
                    prompt.Text = "다른 작업 초안";
                    int dialogs = 0;
                    string marker = Path.Combine(account.Folder, ProtectedFile);
                    using (var timer = new System.Windows.Forms.Timer { Interval = 40 }) {
                        timer.Tick += delegate {
                            var dialog = Application.OpenForms.OfType<ApprovalDialog>().FirstOrDefault(d => d.Visible);
                            if (dialog == null) return;
                            dialogs++;
                            dialog.DialogResult = DialogResult.No;
                        };
                        timer.Start();
                        foreach (var key in new[] { Review, CancelReview }) replies.Calls[key].Release.SetResult(true);
                        Func<string, string, bool> state = (key, value) => tree.Nodes.Find(ids[key], true).Any(n => n.ToolTipText.Contains(value));
                        Wait(() => dialogs > 0 || state(Review, "승인 대기") && state(CancelReview, "승인 대기"), "sidebar pending reviews");
                        Checks.Assert(dialogs == 0 && !File.Exists(marker) && prompt.Text == "다른 작업 초안" && send.Enabled,
                            "a background file request waits in the sidebar without stealing focus or writing");
                        sidebar.Manage(account.Folder, ids[CancelReview], sidebar.PointToScreen(Point.Empty));
                        Get<ContextMenuStrip>(f, "menu").Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "이 작업 중지").PerformClick();
                        Wait(() => state(CancelReview, "중지됨"), "cancel one pending background review");
                        Checks.Assert(dialogs == 0 && !File.Exists(marker) && state(Review, "승인 대기") && prompt.Text == "다른 작업 초안",
                            "stopping one pending approval does not wake the other or change the foreground draft");
                        sidebar.OpenThread(ids[CancelReview]);
                        Application.DoEvents();
                        Checks.Assert(!stop.Visible && dialogs == 0 && !File.Exists(marker), "opening the stopped thread cannot revive its canceled dialog");
                        sidebar.OpenThread(ids[Review]);
                        Wait(() => send.Visible && text().Contains("완료-" + Refused), "decline after switching to pending request");
                        timer.Stop();
                    }
                    Checks.Assert(dialogs == 1 && !File.Exists(marker) && !replies.Invalid,
                        "returning to the requesting chat shows one approval and preserves the denial");
                    foreach (string title in Closing) { NewThread(f); start(title); }
                    NewThread(f);
                    f.Close();
                    Wait(() => f.IsDisposed, "close all running chats while viewing a fresh draft");
                    Checks.Assert(replies.InFlight == 0 && Closing.All(key => replies.Calls[key].Canceled &&
                        history.Read(ids[key]).Title == key), "closing cancels all three background calls and preserves their own records");
                }
            }
        }
    }
}
