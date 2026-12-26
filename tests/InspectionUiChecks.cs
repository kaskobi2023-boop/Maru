using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    internal static class InspectionUiChecks
    {
        // Both model discovery and inference stay inside the test. The model can ask only for metadata.
        private sealed class Replies : DelegatingHandler
        {
            internal int Round;
            internal string FirstPrompt;
            internal bool ReadSelected;
            private readonly string selected;

            internal Replies(string path) : base(new Provider { Interactive = true }) { selected = path; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                if (!request.RequestUri.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal))
                    return await base.SendAsync(request, cancel).ConfigureAwait(false);
                var input = Json.Parse(await request.Content.ReadAsStringAsync().ConfigureAwait(false)).Items("input").ToList();
                object item;
                if (Interlocked.Increment(ref Round) == 1) {
                    FirstPrompt = input.Last(i => i.Text("role") == "user").Text("content");
                    item = new { type = "function_call", name = "file_info", @namespace = "local", call_id = "metadata",
                        arguments = Json.Encode(new { path = selected }) };
                } else {
                    var last = input.Last();
                    ReadSelected = last.Text("type") == "function_call_output" && last.Text("call_id") == "metadata" &&
                        last.Text("output").Contains(Path.GetFileName(selected));
                    item = new { type = "message", role = "assistant",
                        content = new[] { new { type = "output_text", text = "선택한 파일 정보를 확인했습니다." } } };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                    Json.Encode(new { type = "response.completed", response = new { status = "completed", output = new[] { item } } }) +
                    "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }

        private static IEnumerable<Control> Inside(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (Control next in Inside(child)) yield return next;
            }
        }

        private static void Await(Func<bool> ready)
        {
            var age = Stopwatch.StartNew();
            while (!ready() && age.ElapsedMilliseconds < 12000) { Application.DoEvents(); Thread.Sleep(12); }
            if (!ready()) throw new TimeoutException("Inspection UI did not become ready");
        }

        private static Account Connect(Profile profile)
        {
            var account = new Account { ClientId = "oaiapp_inspect_ui", Access = "mock-rotated",
                Scopes = "chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
            profile.Data.Accounts.Add(account);
            profile.Data.Active = account.ClientId;
            return account;
        }

        private static void Open(Window window)
        {
            window.ShowInTaskbar = false;
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-4000, -4000);
            window.Show();
            var models = Inside(window).OfType<Button>().Single(b => b.AccessibleName == "모델 선택");
            Await(() => models.Enabled && models.Text == "예시 모델 A");
        }

        internal static void Run(string root)
        {
            string outside = Path.Combine(root, "외부 진단 예제");
            string shortcut = LaunchChecks.CreateFixture(outside);
            string exe = Path.Combine(outside, "MaruLaunchFixture.exe");
            string project = Directory.CreateDirectory(Path.Combine(root, "직접 등록한 프로젝트")).FullName;
            var fake = new Replies(shortcut);
            using (var profile = new Profile(Path.Combine(root, "inspect-ui")))
            using (var service = new Service(fake)) {
                var account = Connect(profile);
                string folder = Path.Combine(profile.DirectoryPath, "Workspace", "이 PC 점검");
                var history = new History(profile.DirectoryPath, account.ClientId);
                using (var window = new Window(profile, service)) {
                    Open(window);
                    var sidebar = Inside(window).OfType<ProjectSidebar>().Single();
                    var prompt = Inside(window).OfType<PromptBox>().Single();
                    var send = Inside(window).OfType<Button>().Single(b => b.AccessibleName == "보내기");
                    var chat = Inside(window).OfType<ConversationView>().Single();
                    prompt.Text = "실행되지 않는 이유를 확인해 줘.";
                    Checks.Assert(account.Folder == null && !Directory.Exists(folder) && !send.Enabled,
                        "a new account can draft a request without choosing a project");
                    if (!sidebar.Visible)
                        Inside(window).OfType<Button>().Single(b => b.AccessibleName == "프로젝트 사이드바 열기/닫기").PerformClick();
                    Checks.Assert(sidebar.Inspect.Visible && sidebar.Inspect.Enabled && sidebar.Inspect.Text == "이 PC 점검",
                        "inspection available in the project sidebar");
                    sidebar.Inspect.PerformClick();
                    Await(() => send.Enabled && send.Visible);
                    Checks.Assert(account.Folder == folder && Directory.Exists(folder) &&
                        profile.Data.ProjectFolders.Count(p => p == folder) == 1 && prompt.Text.Contains("실행되지"),
                        "inspection prepares a dedicated project and retains the unsent draft");
                    sidebar.Inspect.PerformClick();
                    prompt.SelectionStart = prompt.TextLength;
                    window.AddReferences(new[] { shortcut, exe, shortcut });
                    Checks.Assert(prompt.Text.Contains("\"" + shortcut + "\"") && prompt.Text.Contains("\"" + exe + "\"") &&
                        prompt.Text.IndexOf(shortcut, StringComparison.Ordinal) == prompt.Text.LastIndexOf(shortcut, StringComparison.Ordinal) &&
                        profile.Data.ProjectFolders.Count(p => p == folder) == 1, "program drops keep original absolute shortcut and exe references once");
                    Checks.Assert(fake.Round == 0 && chat.Empty && !history.Ids().Any() && !Directory.EnumerateFileSystemEntries(folder).Any(),
                        "inspection and program selection do not run a model task, stage files or create history before send");
                    prompt.Text = "진단 대상 \"" + shortcut + "\" 파일 정보만 확인해 줘.";
                    send.PerformClick();
                    Await(() => fake.Round >= 2 && send.Visible && !chat.Empty);
                    Checks.Assert(fake.Round == 2 && fake.ReadSelected && fake.FirstPrompt.Contains(shortcut) &&
                        !fake.FirstPrompt.Contains(exe) && chat.Transcript.Contains("선택한 파일 정보를 확인했습니다."),
                        "send only the retained program and allow the model to query that exact external file");
                    var saved = history.Read(history.Ids().Single());
                    Checks.Assert(saved.Folder == folder && !saved.Pending && saved.LaunchTargets != null &&
                        saved.LaunchTargets.SequenceEqual(new[] { shortcut }) && !Json.Encode(saved).Contains(Path.GetFileName(exe)),
                        "encrypted thread restores only explicitly selected paths still present at send");
                    Checks.Assert(window.SetProject(project, true), "switch back to an ordinary project");
                    window.AddReferences(new[] { exe });
                    Checks.Assert(account.Folder == project && prompt.Text.Contains(exe) && !prompt.Text.Contains(shortcut) &&
                        profile.Data.ProjectFolders.Contains(folder) && profile.Data.ProjectFolders.Contains(project) && fake.Round == 2,
                        "program drops in existing projects leave the current project and inspection history intact");
                    window.Close();
                }
            }
            var auto = new Replies(exe);
            using (var profile = new Profile(Path.Combine(root, "inspect-drop-ui")))
            using (var service = new Service(auto)) {
                var account = Connect(profile);
                using (var window = new Window(profile, service)) {
                    Open(window);
                    window.AddReferences(new[] { exe });
                    string folder = Path.Combine(profile.DirectoryPath, "Workspace", "이 PC 점검");
                    Checks.Assert(account.Folder == folder && Directory.Exists(folder) &&
                        Inside(window).OfType<PromptBox>().Single().Text.Contains(exe) &&
                        Inside(window).OfType<Button>().Single(b => b.AccessibleName == "보내기").Enabled &&
                        auto.Round == 0 && !new History(profile.DirectoryPath, account.ClientId).Ids().Any(),
                        "a direct exe drop without a project prepares inspection automatically and waits for Send");
                    window.Close();
                }
            }
        }
    }
}
