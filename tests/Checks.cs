using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Windows.Forms;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class Checks
    {
        private static int count;
        private static readonly CancellationToken None = CancellationToken.None;
        internal static void Assert(bool ok, string what)
        {
            if (!ok) throw new Exception("FAIL " + what);
            Console.WriteLine("PASS " + what);
            count++;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            if (args.Length == 2 && args[0] == "--desktop-fixture") return LiveDesktopCheck.Fixture(args[1]);
            if (args.Contains("--live-desktop")) return LiveDesktopCheck.Run();
            if (args.Contains("--live-steering")) return LiveSteeringCheck.Run();
            if (args.Contains("--desktop-native")) return DesktopNativeChecks.Run();
            if (args.Contains("--clipboard-ui") || args.Contains("--clipboard-ui-child")) return ImageClipboardCheck.Run();
            if (args.Contains("--check-saved-login")) return CheckSavedLogin();
            if (args.Contains("--model-capabilities")) return ModelCapabilities();
            if (args.Contains("--live-progress")) return LiveProgress();
            if (args.Contains("--live-image")) return LiveImageCheck.Run();
            if (args.Contains("--live-login") || args.Contains("--live-login-new")) return LiveLogin(args.Contains("--live-login-new"));
            string root = Path.Combine(Path.GetTempPath(), "MaruTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                if (args.Contains("--project-images")) {
                    Assert(IntPtr.Size == 4, "32-bit process");
                    Task.Run(() => ProjectImageChecks.Run(root)).GetAwaiter().GetResult();
                    Console.WriteLine("Passed " + count + " checks");
                    return 0;
                }
                Assert(IntPtr.Size == 4, "32-bit process");
                Assert(AdminStartup.RequestsFull(new string[0]) && AdminStartup.RequestsFull(new[] {"--admin-full"}) &&
                    AdminStartup.RequestsFull(new[] {"--elevated-full"}) && !AdminStartup.RequestsFull(new[] {"--review"}),
                    "normal startup requests elevated full access; review is explicit");
                var elevate = AdminStartup.Elevate(System.Reflection.Assembly.GetExecutingAssembly().Location);
                Assert(elevate.UseShellExecute && elevate.Verb == "runas" && elevate.Arguments == "--elevated-full",
                    "elevation uses the standard Windows UAC verb and a fixed argument");
                Task.Run(() => Exercise(root)).GetAwaiter().GetResult();
                Task.Run(() => ShellHealthChecks.Run()).GetAwaiter().GetResult();
                Task.Run(() => ConnectionChecks.Run()).GetAwaiter().GetResult();
                Task.Run(() => CmdChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => ShellRoutingChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => ShellStartupChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => LaunchChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => LaunchExtendedChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => PcInspectionChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => DesktopExtendedChecks.Run()).GetAwaiter().GetResult();
                HistoryProgressChecks.Run(root);
                HistoryLookupChecks.Run(root);
                LogoutStorageChecks.Run(root);
                GuestBrowserChecks.Run();
                Task.Run(() => ContextPlannerChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => ContextRetentionChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => RepairFileChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => BatchChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => TerminalChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => AdvancedInspectionChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => DelegateChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => LongRunChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => InteractionChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => WebChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => DownloadChecks.Run(root)).GetAwaiter().GetResult();
                Assert(true, "download range, space, queue, pause, integrity and restart scenarios completed");
                Task.Run(() => OfficeChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => PatchChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => LibraryChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => LearnChecks.Run(root)).GetAwaiter().GetResult();
                Assert(true, "Microsoft Learn MCP transport and privacy fixtures completed");
                Task.Run(() => SkillImportChecks.Run(root)).GetAwaiter().GetResult();
                Assert(true, "GitHub import and rejection fixtures completed");
                Task.Run(() => JournalChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => RepairFlowChecks.Run(root)).GetAwaiter().GetResult();
                ChatImageChecks.Run(root);
                Task.Run(() => ImageWireChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => ProjectImageChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => DesktopWireChecks.Run(root)).GetAwaiter().GetResult();
                Task.Run(() => SteeringChecks.Run(root)).GetAwaiter().GetResult();
                Assert(Model.From(new Obj { { "slug","legacy" } }).SupportsImageInput &&
                    Model.From(Json.Parse("{\"slug\":\"v\",\"input_modalities\":[\"text\",\"image\"]}")).SupportsImageInput &&
                    !Model.From(Json.Parse("{\"slug\":\"t\",\"input_modalities\":[\"text\"]}")).SupportsImageInput,
                    "only explicitly incompatible model metadata blocks sending images");
                if (args.Contains("--network")) {
                    using (var service = new Service()) Console.WriteLine(service.CheckNetwork(None).GetAwaiter().GetResult());
                    ProbeAuthorization(root).GetAwaiter().GetResult();
                }
                if (args.Contains("--render")) Render(root);
                Console.WriteLine("Passed " + count + " checks");
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { Directory.Delete(root, true); }
        }

        private static async Task ProbeAuthorization(string root)
        {
            using (var profile = new Profile(Path.Combine(root, "public-probe")))
            using (var service = new Service())
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(35)))
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })) {
                string address = null;
                Task<Account> pending = new Login(service, profile).SignIn(null, url => address = url, cancel.Token);
                try {
                    using (var response = await http.GetAsync(address, cancel.Token)) {
                        Uri redirect = response.Headers.Location;
                        if (redirect != null && !redirect.IsAbsoluteUri) redirect = new Uri(new Uri(address), redirect);
                        Assert((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && redirect != null &&
                            redirect.GetLeftPart(UriPartial.Authority) == Service.Issuer && redirect.AbsolutePath.StartsWith("/log-in", StringComparison.Ordinal),
                            "real OpenAI endpoint redirects this app's unauthenticated OAuth request to sign-in");
                    }
                } finally { cancel.Cancel(); }
                await Reject<OperationCanceledException>(() => pending, "cancel closes pending browser callback");
            }
        }

        // Explicit opt-in only. Uses real plan allowance. Limit writes to a newly created
        // workspace, deny every shell command and keep the conversation available for replay.
        private static int LiveProgress()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
            try {
                using (var profile = new Profile(dir))
                using (var service = new Service())
                using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8))) {
                    var account = profile.Data.SelectedAccount();
                    if (account == null || !account.Enabled) throw new InvalidOperationException();
                    var login = new Login(service, profile);
                    var models = login.Models(account, limit.Token).GetAwaiter().GetResult();
                    var model = models.Single(m => m.Id == account.Model);
                    string effort = null;
                    if (account.Efforts != null) account.Efforts.TryGetValue(model.Id, out effort);
                    string root = Path.Combine(Environment.CurrentDirectory, "memo-progress-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    if (Directory.Exists(root)) throw new IOException();
                    Directory.CreateDirectory(root);
                    if (Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException();
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.WriteLine("Empty folder " + Path.GetFileName(root) + ", model " + model.Id + ", effort " + effort);
                    var work = new Workspace(root, Path.Combine(profile.DirectoryPath, "Backups"), r => !r.IsCommand, s => { });
                    var history = new History(profile.DirectoryPath, account.ClientId);
                    const string prompt = "간단한 메모 앱을 만들어봐. 이 빈 폴더에 index.html 한 파일로 만들어줘. 한글 입력과 저장, 다시 열기만 있으면 돼. 파일 도구만 사용하고 작업 진행을 짧게 알려줘.";
                    var record = ChatRecord.New(account.ClientId, root, prompt);
                    record.Model = model.Id;
                    record.Effort = effort;
                    record.Pending = true;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    string previous = "";
                    long last = -5, maxChars = 0;
                    int summaries = 0;
                    service.ResponseStatus += (stage, status) => Console.WriteLine("HTTP " + status);
                    var agent = new Agent(service, work, (kind, value) => {
                        if (kind == "summary") summaries++;
                        if (kind == "tool" || kind == "result" || kind == "summary" || kind == "assistant" || kind == "status")
                            Console.WriteLine(watch.Elapsed.TotalSeconds.ToString("F1") + " " + kind);
                    }, record, () => history.Save(record), (stage, chars, network) => {
                        maxChars = Math.Max(maxChars, chars);
                        long now = watch.ElapsedMilliseconds / 1000;
                        if (stage != previous || now - last >= 5) {
                            Console.WriteLine(now + "s " + stage + " " + chars);
                            previous = stage;
                            last = now;
                        }
                    });
                    agent.Ask(prompt, model.Id, ct => login.Access(account, ct), limit.Token, effort).GetAwaiter().GetResult();
                    record.Pending = false;
                    history.Save(record);
                    int replayed = 0;
                    Agent.Replay(history.Read(record.Id), (kind, value) => { if (kind == "summary") replayed++; });
                    Console.WriteLine("Public summaries live=" + summaries + " replay=" + replayed + " max received chars=" + maxChars);
                    Assert(File.Exists(Path.Combine(root, "index.html")), "real agent produced a file");
                    return 0;
                }
            } catch (Exception e) {
                var error = e as ServiceError;
                Console.Error.WriteLine("Live progress check failed: " + e.GetType().Name + (error == null ? "" : " HTTP " + error.Status + " " + error.Code));
                return 1;
            }
        }

        private static int ModelCapabilities()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
            try {
                using (var profile = new Profile(dir))
                using (var service = new Service()) {
                    var login = new Login(service, profile);
                    string access = login.Access(profile.Data.SelectedAccount(), None).GetAwaiter().GetResult();
                    var data = service.Get(Service.Resource + "/models", access, None).GetAwaiter().GetResult();
                    var models = data.Items("models").Where(x => x.Text("visibility") == "list").ToArray();
                    Console.WriteLine(String.Join(", ", models.SelectMany(m => m.Keys).Distinct()));
                    foreach (var m in models) {
                        Console.WriteLine(m.Text("slug") + " " + String.Join(" ", m.Where(x => x.Key.Contains("tier") ||
                            x.Key.Contains("speed") || x.Key.Contains("fast") || x.Key.Contains("summar")).Select(x => x.Key + "=" + Json.Encode(x.Value))));
                    }
                    return 0;
                }
            } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name); return 1; }
        }

        // Reopen the normal profile in a new process, using the app's regular model discovery.
        private static int CheckSavedLogin()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
            try {
                using (var profile = new Profile(dir))
                using (var service = new Service())
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45))) {
                    Account account = profile.Data.SelectedAccount();
                    if (account == null || !account.Enabled || account.ClientId != profile.Data.Active || String.IsNullOrEmpty(account.Subject)) {
                        Console.Error.WriteLine("No verified active account with plan access.");
                        return 2;
                    }
                    int models = new Login(service, profile).Models(account, limit.Token).GetAwaiter().GetResult().Count;
                    Console.WriteLine("PASS saved login, plan permission, authenticated models=" + models + ", process bits=" + (IntPtr.Size * 8));
                    return 0;
                }
            } catch (Exception e) { Console.Error.WriteLine("Saved login check failed: " + e.GetType().Name); return 1; }
        }

        // Explicit, interactive opt-in. Run the release login UI with the normal local profile.
        // Record only the stage, HTTP status and model count. Never record URLs, codes or identities.
        private static int LiveLogin(bool fresh)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
            int countSeen = 0;
            try {
                using (var profile = new Profile(dir))
                using (var service = new Service())
                using (var window = new Window(profile, service, url => {
                    var query = HttpUtility.ParseQueryString(new Uri(url).Query);
                    bool registration = query["client_id"] == "dynamic_agent_client";
                    Console.WriteLine(registration ? "Browser: new registration" : "Browser: existing registration");
                    Console.Out.Flush();
                    Ui.Open(url);
                }, fresh))
                using (var timer = new System.Windows.Forms.Timer { Interval = 300 }) {
                    window.Text = "Maru  ·  실제 로그인 검사";
                    service.ResponseStatus += (stage, status) => {
                        Console.WriteLine(stage + " HTTP " + status);
                        Console.Out.Flush();
                    };
                    var field = typeof(Window).GetField("choices", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    timer.Tick += delegate {
                        var choices = (List<Model>)field.GetValue(window);
                        if (choices.Count == 0) return;
                        timer.Stop();
                        countSeen = choices.Count;
                        Console.WriteLine("PASS authenticated model list, count=" + countSeen);
                        Console.Out.Flush();
                        MessageBox.Show(window, "로그인과 플랜 모델 " + countSeen + "개를 확인했습니다. 모델은 호출하지 않았습니다.\r\n" +
                            "확인을 누르면 검사 창이 닫힙니다. Maru.exe를 열면 연결한 계정을 사용할 수 있습니다.",
                            "Maru 로그인 확인", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        window.Close();
                    };
                    window.Shown += delegate {
                        timer.Start();
                        if (fresh) return;
                        var signIn = Descendants(window).OfType<Button>().FirstOrDefault(b => b.Visible && b.Enabled && b.Text == "Continue with ChatGPT");
                        if (signIn != null) signIn.PerformClick();
                    };
                    Console.WriteLine("Waiting for interactive sign-in or authenticated model discovery.");
                    Console.Out.Flush();
                    Application.Run(window);
                }
            } catch (Exception e) { Console.Error.WriteLine("Login check failed: " + e.GetType().Name); return 1; }
            return countSeen > 0 ? 0 : 2;
        }

        private static async Task CheckProgress(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "progress")).FullName;
            var work = new Workspace(folder, null, r => false, s => { });
            var lines = new List<string>();
            var phases = new List<string>();
            using (var service = new Service(new Provider())) {
                var agent = new Agent(service, work, (kind, text) => lines.Add(text), null, null,
                    (stage, chars, network) => phases.Add(stage + "/" + chars));
                Func<object, string> evt = value => "data: " + Json.Encode(value) + "\n\n";
                var summary = new { type = "summary_text", text = "공개 요약" };
                var reasoning = new { type = "reasoning", encrypted_content = "private-cipher",
                    content = new[] { new { type = "reasoning_text", text = "private-body" } },
                    summary = new[] { summary, new { type = "summary_text", text = "두 번째" } } };
                var answer = new { role = "assistant", type = "message", content = new[] { new { type = "output_text", text = "답변" } } };
                string data = evt(new { type = "response.output_item.added", item = new { type = "reasoning" } }) +
                    evt(new { type = "response.reasoning_text.delta", delta = "private-raw" }) +
                    evt(new { type = "response.reasoning_summary_text.delta", delta = "공개 " }) +
                    evt(new { type = "response.reasoning_summary_text.done", text = summary.text }) +
                    evt(new { type = "response.reasoning_summary_part.done", part = summary }) +
                    evt(new { type = "response.output_item.done", item = reasoning }) +
                    evt(new { type = "response.output_text.delta", output_index = 1, delta = "답" }) +
                    evt(new { type = "response.completed", response = new { status = "completed", output = new object[] { reasoning, answer } } });
                using (var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(data)))) {
                    var items = await agent.ReadEvents(reader, TimeSpan.FromSeconds(3), None);
                    Assert(String.Concat(lines) == "공개 요약두 번째답변" && phases.Any(x => x.Contains("추론하는 중")),
                        "multiple public summaries merge with partial deltas once, without private reasoning");
                    var record = ChatRecord.New("test", folder, "summary");
                    record.Turns.Add(items.Cast<object>().ToList());
                    lines.Clear();
                    Agent.Replay(record, (kind, text) => lines.Add(text));
                    Assert(String.Concat(lines) == "공개 요약두 번째답변" && items[0].Text("encrypted_content") == "private-cipher",
                        "replay shows public summaries and preserves opaque state only for the protocol");
                }
                var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (var reader = new StreamReader(new PausedStream(": keepalive\n\n", "", gate.Task)))
                    await Reject<TimeoutException>(() => agent.ReadEvents(reader, TimeSpan.FromMilliseconds(140), None),
                        "a stalled stream times out even with a pending Framework read");
                using (var cancel = new CancellationTokenSource(120))
                using (var reader = new StreamReader(new PausedStream("", "", gate.Task)))
                    await Reject<OperationCanceledException>(() => agent.ReadEvents(reader, TimeSpan.FromSeconds(4), cancel.Token),
                        "stop interrupts a pending stream read immediately");
                gate.SetResult(true);
                var unsupported = new Obj { { "error", new Obj { { "param", "reasoning.summary" }, { "message", "Unsupported parameter" } } } };
                Assert(ServiceError.From(400, unsupported, "", false).SummaryUnsupported &&
                    !ServiceError.From(0, unsupported, "", false).SummaryUnsupported &&
                    !ServiceError.From(429, unsupported, "", false).SummaryUnsupported &&
                    !ServiceError.From(400, new Obj(), "", false).SummaryUnsupported,
                    "only an explicit pre-stream summary rejection permits fallback");
            }
            Assert(Model.From(new Obj { { "slug","plain" } }).Speeds.Count == 0, "no invented speed tier when the server offers none");
            Assert(Model.From(new Obj { { "slug","one" }, { "additional_speed_tiers", new[] { "fast" } } }).Speeds.SequenceEqual(new[] { "priority" }),
                "a Fast-only model does not offer Ultrafast");
            var handler = new SpeedProvider();
            using (var service = new Service(handler)) {
                lines.Clear();
                var agent = new Agent(service, work, (kind, value) => lines.Add(value));
                await agent.Ask("test", "example", ct => Task.FromResult("mock"), None, "high", true, false, "ultrafast");
                Assert(handler.Requests.Count == 2 && handler.Requests.All(r => r.Text("service_tier") == "ultrafast" &&
                    (r.Value("reasoning") as Obj).Text("effort") == "high"), "Ultrafast and effort survive an explicit summary rejection");
                Assert((handler.Requests[0].Value("reasoning") as Obj).Text("summary") == "auto" &&
                    !(handler.Requests[1].Value("reasoning") as Obj).ContainsKey("summary") &&
                    lines.Any(s => s.Contains("Ultrafast 요청") && s.Contains("서버 응답 표시 default") &&
                        s.Contains("실제 가속 여부를 확인할 수 없습니다")),
                    "summary fallback preserves acceleration and does not equate default metadata with standard processing");
                await agent.Ask("next", "example", ct => Task.FromResult("mock"), None);
                Assert(handler.Requests.Count == 3 && !handler.Requests.Last().ContainsKey("service_tier") &&
                    !handler.Requests.Last().ContainsKey("reasoning"), "default request sends no acceleration and remembers rejected summary setting");
            }
            var previous = ChatRecord.New("test", root, "예전 대화");
            previous.Turns.Add(new List<object>());
            previous.SpeedNotes = new Dictionary<string, List<string>> {
                { "0", new List<string> { "Ultrafast 요청   ·   서버 적용 속도 기본" } }
            };
            lines.Clear();
            Agent.Replay(previous, (kind, value) => lines.Add(value));
            Assert(lines.Any(s => s.Contains("서버 응답 표시 기본") && s.Contains("실제 가속 여부를 확인할 수 없습니다")),
                "reopening a saved conversation corrects the old interpretation of default metadata");
        }

        private static async Task CheckGrantRecovery(string root)
        {
            string path = Path.Combine(root, "interrupted");
            var mock = new Provider { RejectCodes = 2 };
            using (var service = new Service(mock))
            using (var limit = new CancellationTokenSource(20000)) {
                var browsers = new List<Task>();
                var requests = new List<NameValueCollection>();
                Action<string> browse = url => {
                    requests.Add(HttpUtility.ParseQueryString(new Uri(url).Query));
                    browsers.Add(mock.Callback(url, requests.Count == 1 ? "new" : "returning"));
                };
                using (var profile = new Profile(path)) {
                    var login = new Login(service, profile);
                    await Reject<ServiceError>(() => login.SignIn(null, browse, limit.Token), "rejected exchange returns control to the user");
                    Assert(requests.Count == 1 && mock.Codes.Count == 1 && profile.Data.Active == null,
                        "no automatic workspace-bound browser, no unverified active account");
                    await Reject<ServiceError>(() => login.SignIn(profile.Data.SelectedAccount(), browse, limit.Token),
                        "explicit same-account retry stops on rejection");
                    await Task.WhenAll(browsers);
                    Assert(requests.Count == 2 && mock.Codes.Count == 2 && mock.Codes.Distinct().Count() == 2,
                        "one fresh browser retry, no code replay");
                    Assert(requests[0]["agent_name_hint"] != null && requests[1]["agent_name_hint"] == null &&
                        requests[0]["ext_agent_host_id"] == requests[1]["ext_agent_host_id"] &&
                        requests[1]["client_id"] == profile.Data.Pending && profile.Data.Accounts.Count == 1,
                        "retry keeps issued client and host without another registration");
                    Assert(new[] { "state", "nonce", "code_challenge" }.All(k => !String.IsNullOrEmpty(requests[0][k]) &&
                        requests[0][k] != requests[1][k]), "retry renews state, nonce and PKCE");
                    Assert(!profile.Data.SelectedAccount().Enabled, "rejected login never enables plan access");
                    profile.Data.Active = null; // 1.0.1 left this blank after the first rejection.
                    profile.Data.Pending = null;
                    profile.Save();
                }
                using (var profile = new Profile(path)) {
                    Account pending = profile.Data.SelectedAccount();
                    Assert(pending != null && pending.ClientId == "oaiapp_localtest", "resume an incomplete 1.0.1 registration after restart");
                    mock.RejectCodes = 1;
                    var login = new Login(service, profile);
                    await Reject<ServiceError>(() => login.SignIn(pending, browse, limit.Token), "resume does not repeat a failed exchange");
                    Account connected = await login.SignIn(pending, browse, limit.Token);
                    await Task.WhenAll(browsers);
                    Assert(connected == pending && connected.Enabled && requests.Count == 4 && profile.Data.Active == pending.ClientId,
                        "returning account connects after a rejected code and a fresh authorization");
                    Assert((await login.Models(connected, limit.Token)).Count == 1, "model discovery after recovered exchange");
                    mock.RejectCodes = 2;
                    await Reject<ServiceError>(() => login.SignIn(connected, browse, limit.Token), "failed reconnection stops");
                    await Task.WhenAll(browsers);
                    Assert(connected.Enabled && profile.Data.SelectedAccount() == connected, "failed reconnection preserves previous credentials");
                    int before = mock.Codes.Count;
                    try {
                        await login.SignIn(connected, url => mock.Browser = mock.Callback(url, "workspace"), limit.Token);
                        throw new Exception("Workspace refusal unexpectedly accepted");
                    } catch (InvalidOperationException e) {
                        Assert(e.Message.Contains("워크스페이스") && mock.Codes.Count == before, "workspace denial explains the next step without exchange");
                    }
                    await mock.Browser;
                    profile.Data.Accounts.Add(new Account { ClientId = "another" });
                    profile.Data.Pending = "another";
                    Assert(profile.Data.SelectedAccount() == connected, "working account keeps priority over another registration");
                    profile.Data.Active = null;
                    profile.Data.Pending = null;
                    Assert(profile.Data.SelectedAccount() == null, "do not guess among multiple registrations");
                }
                var body = new Obj { { "error", "invalid_grant" }, { "error_description", "PKCE failed secret-value" } };
                var exchange = ServiceError.From(400, body, "bad value/secret-value", true, "authorization_code");
                var refresh = ServiceError.From(400, body, "safe-request-id", true, "refresh_token");
                Assert(exchange.Message.Contains("검증값") && !exchange.Message.Contains("secret-value") &&
                    refresh.Message.Contains("갱신") && refresh.Message.Contains("safe-request-id"),
                    "stage-specific diagnostics do not echo raw provider text or unsafe request IDs");
            }
        }

        private static async Task CheckSignOut(string root)
        {
            string folder = Path.Combine(root, "sign-out");
            string path = Path.Combine(folder, "account.dat");
            var mock = new Provider();
            string retainedHost = null;
            using (var service = new Service(mock)) {
                using (var profile = new Profile(folder)) {
                    var login = new Login(service, profile);
                    var selected = new Account {
                        ClientId = "oaiapp_localtest", Email = "demo@example.invalid", Subject = "demo",
                        Access = "old-access", IdToken = "old-id", Refresh = "old-refresh", Scopes = "chatgpt.tokens.use.direct",
                        PendingRefresh = new Obj { { "refresh_token", "mock-refresh-2" } }, ReceivedAt = 123, Expires = 234,
                        Folder = root, Model = "sample", Efforts = new Dictionary<string, string> { { "sample", "high" } }
                    };
                    var other = new Account { ClientId = "other", Access = "keep", Subject = "other-sub", Folder = "other-folder" };
                    string host = retainedHost = profile.Data.Host;
                    profile.Data.Accounts.AddRange(new[] { selected, other });
                    profile.Data.Active = selected.ClientId;
                    profile.Data.Pending = selected.ClientId;
                    profile.Data.ProjectFolders = new List<string> { root };
                    profile.Data.Welcomed = true;
                    profile.Save();
                    bool storedBeforeRequest = false;
                    mock.OnRevoke = () => {
                        Settings disk = Profile.ReadProtected<Settings>(path);
                        storedBeforeRequest = disk.Active == null && disk.Pending == null && disk.ProjectFolders == null &&
                            disk.Host == host && Json.Encode(disk.Accounts.Single()) == Json.Encode(other);
                    };
                    Assert(await login.SignOut(selected, None) && storedBeforeRequest && mock.Revoked,
                        "logout persists only the other account before revoking the latest pending refresh");
                    Assert(profile.Data.Accounts.Single() == other && Json.Encode(selected) == Json.Encode(new Account()),
                        "explicit logout scrubs even retained account references");
                    int requests = 0;
                    mock.OnRevoke = () => requests++;
                    Assert(!await login.SignOut(other, None) && requests == 0 && !File.Exists(path) &&
                        profile.Data.Accounts.Count == 0 && !profile.Data.Welcomed && profile.Data.Host == host,
                        "last account logout removes account.dat without reporting revocation of a missing token");
                }
                using (var profile = new Profile(folder)) {
                    var login = new Login(service, profile);
                    Assert(profile.Data.SelectedAccount() == null && profile.Data.Accounts.Count == 0 && profile.Data.Host == retainedHost,
                        "restart after logout retains the anonymous host with an empty profile");
                    int requests = 0;
                    mock.OnRevoke = () => { requests++; throw new HttpRequestException("offline"); };
                    var canceled = new Account { ClientId = "cancel", Refresh = "cancel-token" };
                    profile.Data.Accounts.Add(canceled);
                    profile.Save();
                    Assert(!await login.SignOut(canceled, new CancellationToken(true)) && requests == 0 &&
                        canceled.Refresh == null && !File.Exists(path), "pre-canceled logout still purges local credentials");
                    var offline = new Account { ClientId = "offline", Refresh = "offline-token" };
                    profile.Data.Accounts.Add(offline);
                    profile.Save();
                    Assert(!await login.SignOut(offline, None) && requests == 2 && offline.Refresh == null && !File.Exists(path),
                        "offline logout retries revocation without restoring local credentials");
                    mock.OnRevoke = null;
                    mock.Revoked = false;
                    var locked = new Account { ClientId = "oaiapp_localtest", Refresh = "mock-refresh-2" };
                    profile.Data.Accounts.Add(locked);
                    profile.Save();
                    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                        await Reject<IOException>(() => login.SignOut(locked, None), "locked account.dat reports incomplete local logout");
                    Assert(mock.Revoked && locked.Refresh == null && profile.Data.Accounts.Count == 0,
                        "local profile failure still revokes the token and clears memory");
                }
            }
        }

        private static void Render(string root)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Control.CheckForIllegalCrossThreadCalls = true;
            Exception failure = null;
            using (var loop = new ApplicationContext())
            using (var start = new System.Windows.Forms.Timer { Interval = 1 }) {
                start.Tick += delegate {
                    start.Stop();
                    try { RenderWindows(root); }
                    catch (Exception e) { failure = e; }
                    finally { loop.ExitThread(); }
                };
                start.Start();
                Application.Run(loop);
            }
            if (failure != null) throw new Exception("UI checks failed", failure);
        }

        private static void RenderWindows(string root)
        {
            using (var library = new LibraryDialog(new MaruLibrary())) SaveView(library, "library");
            SkillTopicChecks.Render(root, Capture, Pump);
            ViewPerfChecks.Run();
            InspectionUiChecks.Run(root);
            ContextUiChecks.Run(root);
            using (var profile = new Profile(Path.Combine(root, "ui")))
            using (var service = new Service())
            using (var window = new Window(profile, service))
            using (var review = new ApprovalDialog(new Review { Title = "3행부터", Path = @"C:\작업\안내문.txt",
                Reason = "안내문 첫 문장의 오타를 ‘안녕하세요’로 고칠게요.", Before = "안녕하새요.", After = "안녕하세요." })) {
                SaveView(window, "main");
                using (var small = new Window(profile, service)) {
                    small.Size = small.MinimumSize;
                    SaveView(small, "small");
                }
                SaveView(review, "review", false);
                int collapsed = review.Height;
                Descendants(review).OfType<Button>().Single(b => b.Text == "내용 미리 보기").PerformClick();
                Pump();
                Assert(review.Height > collapsed && Descendants(review).OfType<TextBox>().Count(t => t.Visible && t.ReadOnly && t.Width > 200) == 2,
                    "optional file preview expands read-only before and after");
                Capture(review, "review-expanded");
                review.Hide();
                using (var shell = new ApprovalDialog(new Review { IsCommand = true, Path = @"C:\작업",
                    Reason = "이 PC에 설치된 PowerShell 버전을 확인할게요.", After = "$PSVersionTable.PSVersion" }))
                    SaveView(shell, "command");
                using (var cmd = new ApprovalDialog(new Review { IsCommand = true, Title = "CMD 실행", Path = @"C:\작업",
                    Reason = "실행 파일의 목록을 확인합니다.", After = "dir /b *.exe" })) {
                    SaveView(cmd, "command-cmd");
                    Assert(Descendants(cmd).OfType<Label>().Any(l => l.Text.Contains("CMD")), "CMD approval identifies the interpreter");
                }
            }
            CheckLoginWindow(root);
            CheckLogoutWindow(root);
            RenderMemo(root);
            RenderPicker(root);
            DesktopConsentChecks.Run(root);
            SteerUiChecks.Run(root);
            ParallelUiChecks.Run(root);
            InteractionChecks.Ui(root);
        }

        private static void RenderMemo(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "메모 앱")).FullName;
            string file = Path.Combine(folder,"index.html");
            File.WriteAllText(file, "<title>작은 메모</title>");
            var workspace = new Workspace(folder, null, r => false, s => { });
            Assert(workspace.SavedFile("index.html") == file, "file card resolves an existing workspace file");
            try { workspace.SavedFile("..\\index.html"); throw new Exception("Unexpected parent path"); }
            catch (IOException) { Assert(true, "file card rejects paths outside the selected folder"); }
            using (var profile = new Profile(Path.Combine(root,"memo-ui")))
            using (var service = new Service(new Provider { Interactive = true })) {
                var account = new Account { ClientId = "preview", Access = "mock-rotated", Scopes = "chatgpt.tokens.use.direct",
                    Model = "test-model", Folder = folder, Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600 };
                profile.Data.Accounts.Add(account);
                profile.Data.Active = account.ClientId;
                var record = ChatRecord.New(account.ClientId, folder, "간단한 메모 앱을 만들어봐");
                record.Model = account.Model;
                record.Effort = "high";
                record.Turns.Add(new List<object> {
                    new { role = "user", content = record.Title },
                    new { type = "reasoning", summary = new[] { new { type = "summary_text", text = "브라우저에서 바로 열 수 있도록 한 파일에 담겠습니다." } } },
                    new { type = "function_call", name = "list", arguments = Json.Encode(new { path = ".", offset = 0 }) },
                    new { type = "function_call_output", output = "항목이 없어요." },
                    new { type = "function_call", name = "create", arguments = Json.Encode(new { path = "index.html", reason = "메모 작성과 저장 기능을 추가합니다.", content = File.ReadAllText(file) }) },
                    new { type = "function_call_output", output = "저장 완료. index.html" },
                    new { role = "assistant", type = "message", content = new[] { new { type = "output_text",
                        text = "메모 앱을 만들었어요. **" + "\u0060index.html\u0060" + "을 브라우저에서 열면** 바로 쓸 수 있습니다.\n\n- 제목과 본문으로 메모 검색\n- Ctrl+Enter로 저장\n\n메모는 같은 브라우저에 저장됩니다." } } }
                });
                new History(profile.DirectoryPath,account.ClientId).Save(record);
                using (var window = new Window(profile,service)) {
                    window.ClientSize = new Size(980,860);
                    SaveView(window,"memo-home",false);
                    var projects = Descendants(window).OfType<TreeView>().Single();
                    for (int n = 0; n < 20 && projects.Nodes[folder].Nodes.Count == 0; n++) Pump();
                    ActivateProjectNode(projects, projects.Nodes[folder].Nodes[0]);
                    Pump();
                    var view = Descendants(window).OfType<ConversationView>().Single();
                    var answer = Descendants(view).OfType<MessageText>().Single(b => b.AccessibleName == "마루 답변");
                    Assert(answer.Text.Contains("index.html") && !answer.Text.Contains("**") && !answer.Text.Contains("\u0060") &&
                        answer.Text.Contains("•") && answer.Height > 85, "formatted answer has readable emphasis, code and list layout");
                    string revealed = null;
                    view.Reveal = path => revealed = workspace.SavedFile(path);
                    Descendants(view).OfType<Button>().Single(b => b.AccessibleName.StartsWith("index.html")).PerformClick();
                    Assert(revealed == file, "saved file card selects the exact workspace result");
                    Capture(window,"memo-chat");
                    Descendants(view).OfType<Button>().Single(b => b.AccessibleName.StartsWith("작업 과정")).PerformClick();
                    Pump();
                    Capture(window,"memo-steps");
                    Descendants(view).OfType<Button>().Single(b => b.AccessibleName.StartsWith("파일 만들기")).PerformClick();
                    Pump();
                    Assert(Descendants(view).OfType<MessageText>().Any(b => b.Text.Contains("<title>작은 메모</title>")),
                        "opening a write shows the proposed content and result");
                    window.Close();
                }
            }
        }

        private static void CheckLoginWindow(string root)
        {
            var opened = new List<NameValueCollection>();
            using (var profile = new Profile(Path.Combine(root, "switch-workspace")))
            using (var service = new Service(new Provider())) {
                profile.Data.Accounts.Add(new Account { ClientId = "oaiapp_first" });
                profile.Data.Accounts.Add(new Account { ClientId = "oaiapp_second" });
                profile.Data.Pending = "oaiapp_second";
                using (var window = new Window(profile, service, url => opened.Add(HttpUtility.ParseQueryString(new Uri(url).Query)))) {
                    window.Size = window.MinimumSize;
                    SaveView(window, "resume-login", false);
                    var buttons = Descendants(window).OfType<Button>().ToList();
                    var same = buttons.Single(b => b.Text == "Continue with ChatGPT");
                    var fresh = buttons.Single(b => b.Text == "새 계정 또는 워크스페이스 연결");
                    var stop = buttons.Single(b => b.AccessibleName == "중지");
                    Assert(fresh.Visible && fresh.Enabled && same.Bottom <= fresh.Top && fresh.Bottom <= fresh.Parent.ClientSize.Height,
                        "same and new registration controls fit the minimum window");
                    buttons.Single(b => b.AccessibleName == "계정과 설정").PerformClick();
                    Pump();
                    var menu = (ContextMenuStrip)typeof(Window).GetField("menu",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(window);
                    var pending = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "완료하지 않은 연결");
                    Assert(pending.DropDownItems.Count == 2 && menu.Items.OfType<ToolStripMenuItem>().Any(i => i.Text == fresh.Text),
                        "account menu separates unfinished registrations from the new account action");
                    menu.Close();
                    same.PerformClick();
                    Pump();
                    Assert(opened.Count == 1 && opened[0]["client_id"] == "oaiapp_second" && fresh.Visible && fresh.Enabled,
                        "same-account button resumes the pending registration");
                    Capture(window, "waiting-login");
                    fresh.PerformClick();
                    Pump();
                    Assert(opened.Count == 2 && opened[1]["client_id"] == "dynamic_agent_client" && opened[1]["agent_name_hint"] == "Maru Local"
                        && opened[1]["state"] != opened[0]["state"] && opened[1]["ext_agent_host_id"] == opened[0]["ext_agent_host_id"],
                        "workspace switch cancels the pending browser and uses a new dynamic registration on the same host");
                    Capture(window, "fresh-login");
                    stop.PerformClick();
                    Pump();
                    Assert(profile.Data.Accounts.Count == 2 && profile.Data.Active == null && fresh.Enabled && fresh.Visible,
                        "cancel keeps both registrations and makes no unverified account active");
                    fresh.PerformClick();
                    Pump();
                    Assert(opened.Count == 3 && opened[2]["client_id"] == "dynamic_agent_client",
                        "fresh registration from the home page also ignores pending IDs");
                    stop.PerformClick();
                    Pump();
                    window.Close();
                }
                var saved = new Account { ClientId = "oaiapp_saved", Subject = "verified", Access = "sample", Scopes = "chatgpt.tokens.use.direct" };
                profile.Data.Accounts.Add(saved);
                profile.Data.Active = saved.ClientId;
                using (var window = new Window(profile, service, url => opened.Add(HttpUtility.ParseQueryString(new Uri(url).Query)), true)) {
                    SaveView(window, "new-with-existing-account", false);
                    Assert(opened.Count == 4 && opened[3]["client_id"] == "dynamic_agent_client",
                        "explicit new registration skips automatic use of a previous working login");
                    Descendants(window).OfType<Button>().Single(b => b.AccessibleName == "중지").PerformClick();
                    Pump();
                    Assert(profile.Data.SelectedAccount() == saved && saved.Enabled, "canceling a new account preserves the existing active login");
                    window.Close();
                }
            }
        }

        private static void CheckLogoutWindow(string root)
        {
            string guestDir = Path.Combine(root, "guest-ui");
            using (var profile = new Profile(guestDir))
            using (var service = new Service(new Provider())) {
                string guestUrl = null;
                using (var window = new Window(profile, service, url => { throw new Exception("used the wrong browser"); },
                    false, false, url => guestUrl = url)) {
                    window.Size = window.MinimumSize;
                    SaveView(window, "guest-login", false);
                    var buttons = Descendants(window).OfType<Button>().ToArray();
                    var quick = buttons.Single(b => b.Text == "공용 PC 로그인 · Chrome 게스트");
                    Assert(quick.Visible && quick.Enabled && quick.Bottom <= quick.Parent.ClientSize.Height,
                        "guest login fits the smallest window");
                    quick.PerformClick();
                    Pump();
                    Assert(guestUrl != null && guestUrl.Contains("dynamic_agent_client") &&
                        GuestBrowser.Arguments(guestUrl).StartsWith("--guest --new-window "), "guest login uses only the guest browser");
                    buttons.Single(b => b.AccessibleName == "중지").PerformClick();
                    Pump();
                    Assert(profile.Guest == null && profile.Data.Accounts.Count == 0, "cancelled guest login stores nothing");
                    window.Close();
                }
                var guest = new Account { ClientId = "oaiapp_localtest", Subject = "guest", Refresh = "mock-refresh-2" };
                profile.BeginGuest(guest);
                using (var window = new Window(profile, service)) {
                    window.StartPosition = FormStartPosition.Manual;
                    window.Location = new Point(-4000, -4000);
                    window.ShowInTaskbar = false;
                    window.Show();
                    Pump();
                    window.Close();
                    for (int i = 0; i < 40 && window.Visible; i++) Pump();
                    Assert(profile.Guest == null && guest.Refresh == null && !window.Visible && !File.Exists(Path.Combine(guestDir, "account.dat")),
                        "closing the last window clears the guest and completes sign-out");
                }
            }
            string dir = Path.Combine(root, "logout-ui");
            using (var profile = new Profile(dir))
            using (var service = new Service(new Provider())) {
                var old = new Account { ClientId = "expired", Email = "expired@example.invalid", Subject = "expired", Folder = dir };
                var pending = new Account { ClientId = "unconfirmed" };
                profile.Data.Accounts.AddRange(new[] { old, pending });
                profile.Data.Active = old.ClientId;
                profile.Data.Pending = pending.ClientId;
                profile.Data.ProjectFolders = new List<string> { dir };
                profile.Save();
                var store = new History(dir, old.ClientId);
                for (int i = 0; i < 12; i++) store.Save(ChatRecord.New(old.ClientId, dir, "old-" + i));
                using (var window = new Window(profile, service, url => { throw new Exception("unexpected login"); })) {
                    window.StartPosition = FormStartPosition.Manual;
                    window.Location = new Point(-4000, -4000);
                    window.ShowInTaskbar = false;
                    window.Show();
                    var fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    Func<string, object> read = name => typeof(Window).GetField(name, fields).GetValue(window);
                    var button = (Button)read("account");
                    var prompt = (TextBox)read("prompt");
                    var menu = (ContextMenuStrip)read("menu");
                    var tree = Descendants(window).OfType<TreeView>().Single();
                    prompt.Text = "private unsent draft";
                    button.PerformClick();
                    Assert(menu.Items.OfType<ToolStripMenuItem>().Any(m => m.Text.StartsWith("이 계정 로그아웃")) &&
                        menu.Items.OfType<ToolStripMenuItem>().Any(m => m.Text.Contains("다른 저장된 연결")),
                        "expired and pending registrations support cleanup without another browser login");
                    menu.Close();
                    Task<bool> done = window.ForgetLogin(old, None);
                    for (int i = 0; !done.IsCompleted && i < 60; i++) Pump();
                    Assert(done.IsCompleted && !done.GetAwaiter().GetResult(), "offline cleanup completes while sidebar loads");
                    Pump();
                    Assert(read("selected") == null && read("conversation") == null && read("folder") == null &&
                        ((System.Collections.IDictionary)read("drafts")).Count == 0 && prompt.TextLength == 0 &&
                        !prompt.CanUndo && prompt.Enabled && menu.Items.Count == 0 && !button.AccessibleDescription.Contains("@"),
                        "logout forgets account label, editor undo, drafts, folder and stale menu");
                    Assert(tree.Nodes.Count == 0 && Directory.GetFiles(Path.Combine(dir, "Chats"), "*.dat", SearchOption.AllDirectories).Length == 12,
                        "logout hides the sidebar without removing any saved threads");
                    var action = (Button)read("action");
                    action.PerformClick();
                    Assert(menu.Visible && menu.Items.OfType<ToolStripMenuItem>().Any(m => m.Text == "완료하지 않은 연결"),
                        "remaining registrations prompt selection instead of automatically creating duplicates");
                    menu.Close();
                    Task<bool> last = window.ForgetLogin(pending, None);
                    for (int i = 0; !last.IsCompleted && i < 60; i++) Pump();
                    Assert(last.IsCompleted && !last.GetAwaiter().GetResult() && !File.Exists(Path.Combine(dir, "account.dat")) &&
                        action.Text == "이전 대화로 로그인", "last pending registration can be forgotten from the logged-out screen");
                    window.Close();
                }
            }
        }

        private static void Pump()
        {
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(13); }
        }

        private static void SaveView(Form form, string name, bool hide = true)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.ShowInTaskbar = false;
            form.Show();
            Pump();
            form.Refresh();
            Pump();
            Capture(form, name);
            if (hide) form.Hide();
        }

        private static void Capture(Control form, string name)
        {
            form.Refresh();
            Pump();
            using (var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height)) {
                using (var graphics = Graphics.FromImage(bitmap)) {
                    IntPtr dc = graphics.GetHdc();
                    try {
                        if (!PrintWindow(form.Handle, dc, 1)) throw new IOException("PrintWindow failed");
                        GdiFlush();
                    }
                    finally { graphics.ReleaseHdc(dc); }
                }
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png"));
            }
        }

        private static void RenderPicker(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "문서 작업")).FullName;
            string file = Path.Combine(work, "안내 문구.txt");
            File.WriteAllText(file, "안녕하세요. 마루 사용 안내입니다.");
            var mock = new Provider { Interactive = true };
            using (var profile = new Profile(Path.Combine(root, "ui-test")))
            using (var service = new Service(mock)) {
                var account = new Account { ClientId = "oaiapp_preview", Access = "mock-rotated", Folder = work,
                    Scopes = "chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
                profile.Data.Active = account.ClientId;
                profile.Data.Accounts.Add(account);
                using (var window = new Window(profile, service)) {
                    SaveView(window, "connected", false);
                    var buttons = Descendants(window).OfType<Button>().ToList();
                    var projects = Descendants(window).OfType<TreeView>().Single();
                    Assert(projects.Nodes[work] != null && !buttons.Any(b => b.Text == "대화 기록"),
                        "existing workspace is shown in the projects sidebar");
                    var model = buttons.Single(b => b.AccessibleName == "모델 선택");
                    var effort = buttons.Single(b => b.AccessibleName == "추론 강도");
                    var menu = (ContextMenuStrip)typeof(Window).GetField("menu",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(window);
                    Assert(model.Enabled && model.Text == "예시 모델 A" && !effort.Visible, "no reasoning control for unsupported model");
                    model.PerformClick();
                    Application.DoEvents();
                    Assert(menu.Visible && menu.Items.OfType<ModelItem>().Count() == 2 && menu.Items.OfType<ModelItem>().First().Checked,
                        "picker displays account models and marks current model");
                    menu.Items[1].PerformClick();
                    menu.Close();
                    Assert(model.Text == "예시 모델 B" && effort.Visible && account.Model == "test-model", "model selection enables supported effort");
                    effort.PerformClick();
                    Assert(menu.Items.Count == 3 && menu.Items[0].Text.Contains("낮음"), "provider default and supported effort choices");
                    menu.Items.Cast<ToolStripItem>().Single(i => i.Text == "높음").PerformClick();
                    menu.Close();
                    Assert(account.Efforts["test-model"] == "high" && effort.Text.Contains("높음"), "effort saved from UI");
                    model.PerformClick();
                    Application.DoEvents();
                    Capture(menu, "picker");
                    menu.Items[0].PerformClick();
                    menu.Close();
                    model.PerformClick();
                    menu.Items[1].PerformClick();
                    menu.Close();
                    Assert(effort.Text.Contains("높음"), "switching back restores per-model effort");
                    var speed = buttons.Single(b => b.AccessibleName == "응답 속도");
                    Assert(speed.Visible && speed.Text == "속도", "speed defaults to standard");
                    speed.PerformClick();
                    Pump();
                    Assert(menu.Items[1].Text == "Fast" && menu.Items[2].Text == "Ultrafast", "advertised speed choices in the composer");
                    Capture(menu, "speed");
                    menu.Items[2].PerformClick();
                    menu.Close();
                    Assert(speed.Text == "Ultrafast", "explicit Ultrafast choice");
                    model.PerformClick();
                    var speeds = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text.StartsWith("응답 속도"));
                    Assert(speeds.Text.Contains("Ultrafast"), "model picker shows the active speed");
                    speeds.DropDownItems[1].PerformClick();
                    menu.Close();
                    Assert(speed.Text == "Fast", "model picker selects Fast independently of effort");
                    string screenshot = Path.Combine(root, "오류 화면.png");
                    using (var bmp = new Bitmap(430, 170))
                    using (var g = Graphics.FromImage(bmp)) {
                        g.Clear(Color.White);
                        g.FillRectangle(Brushes.Navy, 0, 0, 430, 40);
                        g.DrawString("예제 프로그램", SystemFonts.CaptionFont, Brushes.White, 10, 10);
                        g.DrawString("설정 파일을 찾을 수 없습니다.  오류 73", SystemFonts.MessageBoxFont, Brushes.Black, 20, 65);
                        bmp.Save(screenshot, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    window.AddReferences(new[]{ screenshot });
                    var sendButton = buttons.Single(b => b.AccessibleName == "보내기");
                    for (int n = 0; n < 25 && (window.PendingImageCount != 1 || !sendButton.Enabled); n++) Pump();
                    Assert(window.PendingImageCount == 1 && sendButton.Enabled, "picking an external image creates a sendable draft");
                    Capture(window, "image-attachment");
                    window.AddReferences(new[]{ screenshot, screenshot, screenshot });
                    Assert(window.PendingImageCount == 1, "oversized batch preserves previous attachments without adding a partial batch");
                    var currentModel = (Model)typeof(Window).GetField("chosen", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic).GetValue(window);
                    currentModel.SupportsImageInput = false;
                    sendButton.PerformClick();
                    Pump();
                    Assert(mock.Round == 0 && window.PendingImageCount == 1 &&
                        Descendants(window).OfType<Label>().Any(l => l.Text.Contains("이미지를 볼 수 없습니다")),
                        "explicit text-only model keeps the image and blocks the request with an actionable message");
                    currentModel.SupportsImageInput = true;
                    var removeImage = Descendants(window).OfType<Button>().Single(b => b.Visible && b.AccessibleName == "이미지 첨부 제거");
                    removeImage.PerformClick();
                    Assert(window.PendingImageCount == 0, "clicking the attachment removes it before sending");
                    window.AddReferences(new[] { file });
                    var prompt = Descendants(window).OfType<TextBox>().Single();
                    Assert(prompt.Text == "@\"안내 문구.txt\" ", "reference inserts quoted relative path");
                    prompt.AppendText("이 파일의 첫 문장을 읽어 줘.");
                    var onKey = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var newline = new KeyEventArgs(Keys.Shift | Keys.Enter);
                    onKey.Invoke(prompt, new object[] { newline });
                    Assert(!newline.SuppressKeyPress && mock.Round == 0, "Shift+Enter leaves the draft unsent");
                    mock.HoldProgress = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var submit = new KeyEventArgs(Keys.Enter);
                    onKey.Invoke(prompt, new object[] { submit });
                    Assert(submit.SuppressKeyPress, "Enter submits a ready prompt");
                    Pump();
                    var chat = Descendants(window).OfType<ConversationView>().Single();
                    var stage = Descendants(window).OfType<Label>().Single(l => l.AccessibleName == "현재 작업");
                    var elapsed = Descendants(window).OfType<Label>().Single(l => l.AccessibleName == "작업 시간");
                    for (int n = 0; n < 18 && !stage.Text.Contains("자 수신"); n++) Pump();
                    Assert(stage.Visible && stage.Text.Contains("파일 읽기") && stage.Text.Contains("자 수신") &&
                        elapsed.Visible && elapsed.Text.Contains("경과") && chat.Transcript.Contains("추론 요약") &&
                        chat.Transcript.Contains("파일의 첫 문장을 확인합니다.") && !chat.Transcript.Contains("private-placeholder"),
                        "live summary, argument progress and clock appear before a tool can execute");
                    Capture(window, "progress");
                    var normalSize = window.Size;
                    window.Size = window.MinimumSize;
                    Pump();
                    Assert(stage.Right <= elapsed.Left && elapsed.Right <= window.ClientSize.Width && chat.Bottom <= stage.Top,
                        "progress remains visible in small windows");
                    Capture(window, "progress-small");
                    window.Size = normalSize;
                    mock.HoldProgress.SetResult(true);
                    for (int n = 0; n < 16 && !buttons.Single(b => b.AccessibleName == "보내기").Visible; n++) Pump();
                    Assert(!stage.Visible && !elapsed.Visible && chat.Transcript.Split(new[] { "추론 요약" }, StringSplitOptions.None).Length == 2,
                        "completed work clears progress and does not duplicate summary text");
                    Assert(chat.Transcript.Contains("Fast 요청") && chat.Transcript.Contains("서버 응답 표시"), "show speed metadata separately from the request");
                    Assert(chat.Visible && chat.Transcript.Contains("마루 사용 안내입니다.") && chat.Transcript.Contains("첫 문장은") &&
                        !chat.Transcript.Contains("\"encoding\"") && mock.Round == 2, "send, real file read, clean result and streamed answer");
                    Capture(window, "chat");
                    var steps = Descendants(chat).OfType<Button>().Single(b => b.AccessibleName.StartsWith("작업 과정"));
                    Assert(!Descendants(chat).OfType<MessageText>().Any(b => b.AccessibleName == "작업 상세"), "completed work folds technical output");
                    steps.PerformClick();
                    Pump();
                    var tool = Descendants(chat).OfType<Button>().Single(b => b.AccessibleName.StartsWith("파일 읽기"));
                    tool.PerformClick();
                    Pump();
                    Assert(Descendants(chat).OfType<MessageText>().Any(b => b.AccessibleName == "작업 상세" && b.Text.Contains("마루 사용 안내입니다.")),
                        "one tool expands to selectable output");
                    Capture(window, "tool-expanded");
                    steps.PerformClick();
                    Pump();
                    Assert(!Descendants(chat).OfType<MessageText>().Any(b => b.AccessibleName == "작업 상세"), "collapse releases detail controls");
                    buttons.Single(b => b.Text == "변경 전 확인").PerformClick();
                    menu.Items[2].PerformClick();
                    menu.Close();
                    Assert(buttons.Any(b => b.Text == "파일 자동 수정"), "select session file approval mode");
                    buttons.Single(b => b.Text == "파일 자동 수정").PerformClick();
                    Capture(menu, "permissions");
                    menu.Items.Cast<ToolStripItem>().Single(i => i.Text.StartsWith("전체 권한")).PerformClick();
                    menu.Close();
                    Assert(buttons.Any(b => b.Text == "전체 권한"), "explicitly select full access");
                    mock.Repair = true;
                    prompt.Text = "테스트 파일을 만들고 내용을 고친 뒤 PowerShell로 확인해 줘.";
                    buttons.Single(b => b.AccessibleName == "보내기").PerformClick();
                    for (int n = 0; n < 100 && !buttons.Single(b => b.AccessibleName == "보내기").Visible; n++) Pump();
                    Assert(File.ReadAllText(Path.Combine(work, "검사.txt")) == "복구 완료" &&
                        chat.Transcript.Contains("명령 검증 성공") && chat.Transcript.Contains("자동 실행 확인 완료"),
                        "full access creates, edits and runs native PowerShell without approval dialogs");
                    Capture(window, "full-access");
                    mock.Repair = false;
                    buttons.Single(b => b.Text == "새 대화").PerformClick();
                    Assert(chat.Empty && buttons.Any(b => b.Text == "변경 전 확인"), "new chat resets approval");
                    Assert(speed.Text == "속도", "new chat does not inherit accelerated usage");
                    Assert(projects.Nodes[work].Nodes.Count == 1, "a saved thread appears under its project");
                    ActivateProjectNode(projects, projects.Nodes[work].Nodes[0]);
                    Assert(chat.Transcript.Contains("첫 문장은") && effort.Text.Contains("높음"), "reopen conversation with output and effort");
                    Assert(speed.Text == "Fast" && chat.Transcript.Contains("Fast 요청"), "reopen the same conversation with its speed and report");
                    window.Size = window.MinimumSize;
                    Pump();
                    Assert(!projects.Visible, "the sidebar leaves the composer full width at minimum window size");
                    Assert(model.Width > 64 && effort.Right < buttons.Single(b => b.AccessibleName == "보내기").Left,
                        "model, effort and send fit minimum window");
                    Capture(window, "chat-small");
                    mock.RemoveSelected = true;
                    model.PerformClick();
                    menu.Items[menu.Items.Count - 1].PerformClick();
                    menu.Close();
                    Pump();
                    prompt.AppendText("새 요청");
                    Assert(model.Text == "모델 선택" && !buttons.Single(b => b.AccessibleName == "보내기").Enabled,
                        "refresh never silently switches away from a removed model");
                    window.Close();
                    Pump();
                    Assert(window.IsDisposed, "window closes with a focused draft");
                }
                mock.RemoveSelected = false;
                using (var reopened = new Window(profile, service)) {
                    reopened.Size = reopened.MinimumSize;
                    SaveView(reopened, "connected-small", false);
                    var buttons = Descendants(reopened).OfType<Button>().ToList();
                    Assert(buttons.Any(b => b.Visible && b.Text == "예시 모델 B") && buttons.Any(b => b.Visible && b.Text == "추론 높음"),
                        "reopening restores the model and effort");
                    var projects = Descendants(reopened).OfType<TreeView>().Single();
                    var toggle = buttons.Single(b => b.AccessibleName == "프로젝트 사이드바 열기/닫기");
                    toggle.PerformClick();
                    for (int n = 0; n < 20 && projects.Nodes[work].Nodes.Count == 0; n++) Pump();
                    Assert(projects.Visible && projects.Nodes[work].Nodes.Count == 1 &&
                        !buttons.Single(b => b.AccessibleName == "보내기").Visible,
                        "a narrow window switches to the project list with legacy history restored");
                    Capture(reopened, "projects-small");
                    ActivateProjectNode(projects, projects.Nodes[work].Nodes[0]);
                    Pump();
                    var send = buttons.Single(b => b.AccessibleName == "보내기");
                    var transcript = Descendants(reopened).OfType<ConversationView>().Single();
                    Assert(transcript.Visible && send.Visible && send.Parent.ClientRectangle.Contains(send.Bounds) &&
                        transcript.Bottom <= send.Parent.Top && buttons.Where(b => b.Visible).All(b => b.Parent.ClientRectangle.Contains(b.Bounds)),
                        "small window keeps transcript and buttons in bounds");
                    Capture(reopened, "chat-small-restored");
                    string additional = Directory.CreateDirectory(Path.Combine(root, "다른 작업")).FullName;
                    Assert(reopened.SetProject(additional, true) && projects.Nodes[additional] != null && transcript.Empty,
                        "adding a project opens a new thread in the selected folder");
                    Assert(reopened.SetProject(additional, true) && projects.Nodes.Cast<TreeNode>().Count(n => n.Name == additional) == 1,
                        "adding the same project does not duplicate it");
                    toggle.PerformClick();
                    projects.SelectedNode = projects.Nodes[work];
                    buttons.Single(b => b.AccessibleName == "선택한 항목 관리").PerformClick();
                    var menu = (ContextMenuStrip)typeof(Window).GetField("menu",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(reopened);
                    menu.Items.Cast<ToolStripItem>().Single(i => i.Text == "프로젝트 목록에서 제거").PerformClick();
                    menu.Close();
                    Assert(projects.Nodes[work] == null && projects.Nodes["other"].Nodes.Count == 1 && File.Exists(file),
                        "removing a project keeps its files and saved chat");
                    reopened.Close();
                }
                var settings = Profile.ReadProtected<Settings>(Path.Combine(profile.DirectoryPath, "account.dat"));
                Assert(settings.ProjectFolders.Count == 1 && settings.ProjectFolders[0] == account.Folder,
                    "project shortcuts and the active account's work folder persist");
            }
        }

        private static void ActivateProjectNode(TreeView tree, TreeNode node)
        {
            tree.SelectedNode = node;
            var key = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.Enter) });
        }

        private static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (Control nested in Descendants(child)) yield return nested;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

        [DllImport("gdi32.dll")]
        private static extern bool GdiFlush();

        private static async Task Reject<T>(Func<Task> operation, string what) where T : Exception
        {
            try { await operation(); } catch (T) { Assert(true, what); return; }
            throw new Exception("Expected " + typeof(T).Name + " for " + what);
        }

        private static Obj Args(object value) { return Json.Parse(Json.Encode(value)); }

        private static async Task Exercise(string root)
        {
            var diagnostics = new List<string>();
            await Diagnostics.CheckTools(diagnostics.Add, None);
            Assert(diagnostics.Count == 2, "built-in local compatibility check");
            string work = Directory.CreateDirectory(Path.Combine(root, "한글 폴더")).FullName;
            string backups = Path.Combine(root, "backup");
            bool approve = true;
            bool race = false;
            int approvals = 0;
            var workspace = new Workspace(work, backups, r => {
                approvals++;
                if (race) File.WriteAllText(r.Path, "changed elsewhere");
                return approve;
            }, s => { });
            await Reject<IOException>(() => Task.FromResult(workspace.Reference(Path.Combine(root, "outside.txt"))), "references cannot leave workspace");
            string legacy = Path.Combine(work, "기존.ini");
            File.WriteAllText(legacy, "테스트\r\n설정=1\r\n끝", Encoding.GetEncoding(949));
            string result = await workspace.Run("read", Args(new { path = "기존.ini", offset = 0 }), None);
            Assert(Json.Parse(result).Text("text").Contains("설정=1"), "Korean CP949 read");
            using (File.Open(legacy, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                string live = await workspace.Run("read", Args(new { path = "기존.ini", offset = 0 }), None);
                Assert(Json.Parse(live).Text("text").Contains("설정=1"), "read a log while another process holds a writer");
            }
            var edit = Args(new { path = "기존.ini", old_text = "테스트\n설정=1", new_text = "테스트\n설정=2" });
            approve = false;
            await workspace.Run("replace", edit, None);
            Assert(File.ReadAllText(legacy, Encoding.GetEncoding(949)).Contains("설정=1"), "declined change leaves file intact");
            string denied = await workspace.Run("powershell", Args(new { command = "Set-Content denied.txt nope" }), None);
            Assert(denied.Contains("거절") && !File.Exists(Path.Combine(work, "denied.txt")), "declined command");
            approve = true;
            await workspace.Run("replace", edit, None);
            Assert(File.ReadAllBytes(legacy).SequenceEqual(Encoding.GetEncoding(949).GetBytes("테스트\r\n설정=2\r\n끝")), "CP949 and CRLF preserved");
            Assert(File.ReadAllText(Directory.GetFiles(backups).Single(), Encoding.GetEncoding(949)).Contains("설정=1"), "original backup");
            string found = await workspace.Run("search", Args(new { path = ".", text = "설정" }), None);
            Assert(found.Contains("기존.ini:2"), "text search with line number");
            await Reject<IOException>(() => workspace.Run("read", Args(new { path = "../outside" }), None), "traversal blocked");
            await Reject<IOException>(() => workspace.Run("read", Args(new { path = "x:stream" }), None), "alternate stream blocked");
            await Reject<IOException>(() => workspace.Run("create", Args(new { path = "CON.txt", content = "" }), None), "reserved name blocked");
            File.WriteAllText(legacy, "same\nsame", Encoding.Unicode);
            var duplicate = Args(new { path = "기존.ini", old_text = "same", new_text = "next" });
            Assert((await workspace.Run("replace", duplicate, None)).Contains("여러"), "ambiguous replacement rejected");
            race = true;
            await Reject<IOException>(() => workspace.Run("replace", Args(new { path = "기존.ini", old_text = "same\nsame", new_text = "new" }), None), "change during review detected");
            Assert(File.ReadAllText(legacy) == "changed elsewhere", "concurrent edit preserved");
            race = false;
            string commandResult = await Shell.Run(work, "Write-Output '한글 확인'\r\nexit 7", None);
            Assert(commandResult.Contains("한글 확인") && commandResult.Contains("코드 7"), "native PowerShell Unicode and exit code");
            string native = await Shell.Run(work, "& \"$env:SystemRoot\\System32\\cmd.exe\" /d /c exit 37", None);
            Assert(native.Contains("코드 37"), "native program exit code survives PowerShell");
            // cmd is a console program even when the test host is built as a GUI executable.
            // PowerShell need not wait for a GUI child, so that child cannot stand in for a console tool.
            File.WriteAllBytes(Path.Combine(work, "stdout.bin"), Encoding.GetEncoding(949).GetBytes("파일 확인 성공\r\n")
                .Concat(Encoding.UTF8.GetBytes("UTF-8 출력 확인\r\n")).ToArray());
            File.WriteAllText(Path.Combine(work, "stderr.bin"), "알림 메시지\r\n", Encoding.GetEncoding(949));
            string helper = "& \"$env:SystemRoot\\System32\\cmd.exe\" /d /c 'type stdout.bin & type stderr.bin 1>&2 & exit /b ";
            string legacyOutput = await Shell.Run(work, helper + "0'", None);
            Assert(legacyOutput.Contains("파일 확인 성공") && legacyOutput.Contains("UTF-8 출력 확인"),
                "native CP949 and UTF-8 lines share a pipe without losing Korean text");
            Assert(legacyOutput.Contains("표준 오류") && legacyOutput.Contains("알림 메시지") && legacyOutput.StartsWith("종료 코드 0"),
                "Korean stderr is readable and does not turn success into failure");
            string legacyFailure = await Shell.Run(work, helper + "37'", None);
            Assert(legacyFailure.Contains("알림 메시지") && legacyFailure.StartsWith("종료 코드 37"),
                "native failure preserves both CP949 diagnostics and exit code");
            string longOutput = await Shell.Run(work, "Write-Output ('한글' * 18000)", None);
            Assert(longOutput.Contains("출력 일부 생략") && longOutput.Contains("한글한글") && !longOutput.Contains("\uFFFD"),
                "long multibyte output stays bounded and readable");
            using (var cancel = new CancellationTokenSource(350))
                await Reject<OperationCanceledException>(() => Shell.Run(work, "Start-Sleep -Seconds 12", cancel.Token), "running command cancellation");

            await CheckProgress(root);
            await CheckGrantRecovery(root);
            await CheckSignOut(root);
            await ResumeLoginChecks.Run(root);
            await GuestSessionChecks.Run(root);
            string profilePath = Path.Combine(root, "profile");
            string host;
            var mock = new Provider();
            using (var service = new Service(mock)) {
                using (var profile = new Profile(profilePath)) {
                    host = profile.Data.Host;
                    Assert(host.StartsWith("urn:uuid:"), "stable identifier initialized");
                    var login = new Login(service, profile);
                    using (var limit = new CancellationTokenSource(12000)) {
                        Task<Account> auth = login.SignIn(null, url => mock.Browser = mock.Callback(url), limit.Token);
                        Account account = await auth;
                        await mock.Browser;
                        Assert(account.Enabled && account.Subject == "local-test", "verified loopback OAuth and plan permission");
                        await Reject<InvalidOperationException>(() => login.SignIn(account, url => mock.Browser = mock.Callback(url, "denied"), limit.Token),
                            "consent refusal stops before exchanging a code");
                        await mock.Browser;
                        await Reject<InvalidDataException>(() => login.SignIn(account, url => mock.Browser = mock.Callback(url, "mismatch"), limit.Token),
                            "changed client registration rejected");
                        await mock.Browser;
                        Account again = await login.SignIn(account, url => mock.Browser = mock.Callback(url, "returning"), limit.Token);
                        await mock.Browser;
                        Assert(account == again && profile.Data.Accounts.Count == 1, "returning login accepts omitted callback client ID");
                        Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(profilePath, "account.dat"))).Contains(account.Refresh), "no plaintext refresh token");
                        await Reject<InvalidDataException>(() => login.Verify(account.IdToken, account.ClientId, "wrong", None), "wrong nonce rejected");
                        await Reject<InvalidDataException>(() => login.Verify(account.IdToken, "different", null, None), "wrong audience rejected");
                        string[] pieces = account.IdToken.Split('.');
                        pieces[1] = Login.Base64Url(Encoding.UTF8.GetBytes("{}"));
                        await Reject<InvalidDataException>(() => login.Verify(String.Join(".", pieces), account.ClientId, null, None), "forged identity rejected");
                        var models = await service.Models(await login.Access(account, None), None);
                        Assert(models.Single().Id == "test-model", "account model visibility filter");
                        mock.RejectFirstModelRequest = true;
                        Assert((await login.Models(account, None)).Count == 1, "model list recovers a premature 401 once");
                        Assert(await login.Access(account, None) == "mock-rotated" && account.Refresh == "mock-refresh-2", "rotating refresh saved");
                        var logs = new List<string>();
                        var history = new History(profilePath, account.ClientId);
                        var record = ChatRecord.New(account.ClientId, work, "파일 생성과 확인");
                        var agent = new Agent(service, workspace, (kind, text) => logs.Add(text), record, () => history.Save(record));
                        approvals = 0;
                        await agent.Ask("파일 생성과 확인", models[0].Id, ct => login.Access(account, ct), None, "high");
                        Assert(approvals == 3 && File.ReadAllText(Path.Combine(work, "하위", "예제.txt")) == "완료", "agent creates, reads, edits and verifies through shell");
                        Assert(logs.Contains("마무리") && mock.Round == 4, "four streamed model turns complete");
                        var restored = history.Read(history.Ids().Single());
                        var replay = new List<string>();
                        Agent.Replay(restored, (kind, text) => replay.Add(text));
                        Assert(replay.Contains("마무리") && replay.Contains("파일 생성과 확인"), "encrypted chat restored");
                        Assert(!new History(profilePath, "different").Ids().Any(), "history separated by account");
                        ChatSummary summary = history.Summaries(None).Single();
                        Assert(summary.Id == record.Id && summary.Folder == work && summary.Title == record.Title,
                            "legacy chat builds a compact sidebar summary");
                        string historyFile = Directory.GetFiles(profilePath, record.Id + ".dat", SearchOption.AllDirectories).Single();
                        File.WriteAllText(historyFile, "unreadable conversation body");
                        File.SetLastWriteTimeUtc(historyFile, new DateTime(summary.Revision, DateTimeKind.Utc));
                        Assert(history.Summaries(None).Single().Id == record.Id,
                            "the warm sidebar reads cached metadata without decrypting transcript contents");
                        restored.Title = "제목 바꾸기";
                        history.Save(restored);
                        File.SetLastWriteTimeUtc(historyFile, new DateTime(summary.Revision, DateTimeKind.Utc).AddSeconds(2));
                        Assert(history.Summaries(None).Single().Title == restored.Title,
                            "changed conversation revision refreshes the cached title");
                        agent = new Agent(service, workspace, (kind, text) => logs.Add(text), restored);
                        await Reject<IOException>(() => agent.Ask("중단 확인", models[0].Id, ct => login.Access(account, ct), None), "interrupted stream reported");
                        Assert(!File.Exists(Path.Combine(work, "partial.txt")), "partial tool calls never executed");
                        await Reject<InvalidDataException>(() => agent.Ask("중복 확인", models[0].Id, ct => login.Access(account, ct), None), "duplicate call ID blocked");
                        await Reject<ServiceError>(() => agent.Ask("한도 확인", models[0].Id, ct => login.Access(account, ct), None), "streamed usage limit detected");
                        await agent.Ask("읽기만", models[0].Id, ct => login.Access(account, ct), None, null, true);
                        Assert(!File.Exists(Path.Combine(work, "blocked.txt")), "read-only rejects unsolicited write");
                        history.Delete(restored.Id);
                        Assert(!history.Ids().Any(), "remove one saved chat");
                    }
                }
                using (var profile = new Profile(profilePath)) {
                    Account saved = profile.Data.Accounts.Single();
                    var login = new Login(service, profile);
                    Assert(profile.Data.Host == host && saved.Refresh == "mock-refresh-2", "DPAPI profile survives restart");
                    saved.Scopes = "openid email";
                    await Reject<InvalidOperationException>(() => login.Access(saved, None), "identity alone cannot authorize model access");
                    saved.Access = "expired";
                    saved.Expires = 0;
                    saved.Refresh = "revoked";
                    saved.Scopes = "chatgpt.tokens.use.direct";
                    await Reject<ServiceError>(() => login.Access(saved, None), "terminal refresh rejection reported");
                    Assert(!saved.Enabled && saved.Refresh == null && saved.ClientId == "oaiapp_localtest", "clear invalid credentials and retain registration for login");
                    saved.Access = "expired";
                    saved.Refresh = "mock-refresh-1";
                    saved.Scopes = "chatgpt.tokens.use.direct";
                    int before = mock.Rotations;
                    var both = await Task.WhenAll(login.Access(saved, None), login.Access(saved, None));
                    Assert(mock.Rotations == before + 1 && both.All(t => t == "mock-rotated"), "overlapping refresh requests rotate only once");
                    mock.RefreshIdentity = true;
                    mock.FailKeys = true;
                    saved.Expires = 0;
                    saved.Access = "expired";
                    saved.Refresh = "mock-refresh-1";
                    await Reject<ServiceError>(() => new Login(service, profile).Access(saved, None), "signing key outage blocks unverified replacement");
                    Assert(saved.Access == "expired" && saved.PendingRefresh != null, "rotated credentials held for verification");
                }
                using (var profile = new Profile(profilePath)) {
                    var saved = profile.Data.Accounts.Single();
                    int before = mock.Rotations;
                    mock.FailKeys = false;
                    Assert(await new Login(service, profile).Access(saved, None) == "mock-rotated" &&
                        saved.PendingRefresh == null && saved.Enabled && saved.Refresh == "mock-refresh-2" && mock.Rotations == before,
                        "restart verifies pending rotation without reusing the old token or losing scope");
                    Assert(await new Login(service, profile).SignOut(saved, None) && saved.Access == null &&
                        saved.Refresh == null && saved.IdToken == null && mock.Revoked, "revoke and clear credentials");
                }
            }
        }
    }

    internal sealed class SpeedProvider : HttpMessageHandler
    {
        internal readonly List<Obj> Requests = new List<Obj>();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests.Add(Json.Parse(await request.Content.ReadAsStringAsync()));
            if (Requests.Count == 1) return new HttpResponseMessage(HttpStatusCode.BadRequest) {
                Content = new StringContent(Json.Encode(new { error = new { param = "reasoning.summary", message = "Unsupported parameter" } }))
            };
            var output = new[] { new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "ok" } } } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                Json.Encode(new { type = "response.completed", response = new { status = "completed", service_tier = "default", output } }) + "\n\n") };
        }
    }

    internal sealed class PausedStream : MemoryStream
    {
        private readonly long split;
        private readonly Task gate;

        internal PausedStream(string first, string last, Task gate) : base(Encoding.UTF8.GetBytes(first + last))
        {
            split = Encoding.UTF8.GetByteCount(first);
            this.gate = gate;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel)
        {
            if (Position >= split) await gate.ConfigureAwait(false);
            else count = (int)Math.Min(count, split - Position);
            return await base.ReadAsync(buffer, offset, count, cancel).ConfigureAwait(false);
        }
    }

    internal sealed class Provider : HttpMessageHandler
    {
        private readonly RSACryptoServiceProvider rsa = new RSACryptoServiceProvider(2048, new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey });
        private NameValueCollection auth;
        internal Task Browser;
        internal int Round;
        internal bool Revoked;
        internal Action OnRevoke;
        internal string IdentitySubject = "local-test";
        internal bool Interactive;
        internal bool RemoveSelected;
        internal bool RejectFirstModelRequest;
        internal int Rotations;
        internal bool RefreshIdentity, FailKeys;
        internal bool Repair;
        internal TaskCompletionSource<bool> HoldProgress;
        internal int RejectCodes;
        internal readonly List<string> Codes = new List<string>();
        private string browserCode;

        internal async Task Callback(string url, string flow = "new")
        {
            auth = HttpUtility.ParseQueryString(new Uri(url).Query);
            Checks.Assert(url.StartsWith(Service.Issuer + "/api/accounts/authorize?") && auth["client_id"] == (flow == "new" ? "dynamic_agent_client" : "oaiapp_localtest")
                && auth["scope"].Contains("chatgpt.tokens.use.direct") && auth["resource"] == Service.Resource, "documented plan OAuth request");
            using (var http = new HttpClient(new HttpClientHandler { UseProxy = false })) {
                string redirect = auth["redirect_uri"];
                var wrong = await http.GetAsync(redirect + "?state=wrong&code=invalid");
                Checks.Assert(wrong.StatusCode == HttpStatusCode.BadRequest, "wrong callback state rejected");
                browserCode = "sample+/%=" + Guid.NewGuid().ToString("N");
                string result = flow == "workspace" ? "&error=access_denied&error_code=3p_login_workspace_scope_denied" :
                    flow == "denied" ? "&error=access_denied" : flow == "mismatch" ? "&code=sample&client_id=wrong" :
                    "&code=" + Uri.EscapeDataString(browserCode) + (flow == "returning" ? "" : "&client_id=oaiapp_localtest");
                var right = await http.GetAsync(redirect + "?state=" + auth["state"] + result);
                right.EnsureSuccessStatusCode();
            }
        }

        private static string B64(object o) { return Login.Base64Url(Encoding.UTF8.GetBytes(Json.Encode(o))); }
        private string Identity()
        {
            string input = B64(new { alg = "RS256", kid = "test" }) + "." + B64(new {
                iss = Service.Issuer, aud = "oaiapp_localtest", sub = IdentitySubject, email = "example@example.invalid",
                exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600, nonce = auth["nonce"]
            });
            return input + "." + Login.Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(input), CryptoConfig.MapNameToOID("SHA256")));
        }
        private static HttpResponseMessage Reply(object obj)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json.Encode(obj), Encoding.UTF8, "application/json") };
        }
        private static object Call(string id, string name, object args)
        {
            return new { type = "function_call", @namespace = "local", call_id = id, name, arguments = Json.Encode(args) };
        }
        private static string Event(object obj) { return "data: " + Json.Encode(obj) + "\n\n"; }
        private static string Completed(params object[] output)
        {
            return Event(new { type = "response.completed", response = new { status = "completed", output } });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
            switch (request.RequestUri.AbsoluteUri) {
                case Service.Issuer + "/.well-known/jwks.json":
                    if (FailKeys) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") };
                    var pub = rsa.ExportParameters(false);
                    return Reply(new { keys = new[] { new { kty = "RSA", kid = "test", alg = "RS256", n = Login.Base64Url(pub.Modulus), e = Login.Base64Url(pub.Exponent) } } });
                case Service.Issuer + "/api/accounts/oauth/token":
                    var form = HttpUtility.ParseQueryString(body);
                    if (form["grant_type"] == "refresh_token") {
                        if (form["refresh_token"] == "revoked") {
                            var expired = Reply(new { error = "invalid_grant" });
                            expired.StatusCode = HttpStatusCode.BadRequest;
                            return expired;
                        }
                        Checks.Assert(form["refresh_token"] == "mock-refresh-1", "correct refresh token");
                        Interlocked.Increment(ref Rotations);
                        await Task.Delay(60, cancel);
                        if (RefreshIdentity) return Reply(new { token_type = "Bearer", expires_in = 3600, access_token = "mock-rotated",
                            refresh_token = "mock-refresh-2", id_token = Identity(), scope = (string)null });
                        return Reply(new { token_type = "Bearer", expires_in = 3600, access_token = "mock-rotated", refresh_token = "mock-refresh-2" });
                    }
                    using (var sha = SHA256.Create())
                        Checks.Assert(Login.Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(form["code_verifier"]))) == auth["code_challenge"]
                            && form["redirect_uri"] == auth["redirect_uri"] && form["client_id"] == "oaiapp_localtest"
                            && form["resource"] == auth["resource"] && form["code"] == browserCode && form["grant_type"] == "authorization_code",
                            "PKCE, issued client ID, redirect, resource and exact code");
                    Codes.Add(form["code"]);
                    if (RejectCodes > 0) {
                        RejectCodes--;
                        var rejected = Reply(new { error = "invalid_grant" });
                        rejected.StatusCode = HttpStatusCode.BadRequest;
                        return rejected;
                    }
                    return Reply(new { id_token = Identity(), access_token = "mock-first", refresh_token = "mock-refresh-1", expires_in = 3600,
                        token_type = "Bearer", scope = "openid offline_access resource.invoke chatgpt.tokens.use.direct" });
                case Service.Issuer + "/api/accounts/oauth/revoke":
                    if (OnRevoke != null) OnRevoke();
                    var revoke = HttpUtility.ParseQueryString(body);
                    Revoked = revoke["token"] == "mock-refresh-2" && revoke["client_id"] == "oaiapp_localtest" &&
                        revoke["token_type_hint"] == "refresh_token";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                case Service.Resource + "/models":
                    if (RejectFirstModelRequest) {
                        RejectFirstModelRequest = false;
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };
                    }
                    return Reply(new { models = new object[] {
                        new { slug = "sample-basic", display_name = "예시 모델 A", visibility = Interactive ? "list" : "hide", description = "기본 작업을 위한 테스트 모델" },
                        new { slug = "test-model", display_name = "예시 모델 B", visibility = RemoveSelected ? "hide" : "list", description = "추론 강도를 고를 수 있는 테스트 모델",
                            service_tiers = new[] { new { id = "priority" }, new { id = "ultrafast" } },
                            default_reasoning_level = "low", supported_reasoning_levels = new[] { new { effort = "low" }, new { effort = "high" } } },
                        new { slug = "hidden", display_name = "Hidden", visibility = "hide" }
                    } });
                case Service.Resource + "/responses":
                    Checks.Assert(request.Headers.Authorization.Parameter == "mock-rotated", "current access credential");
                    if (Interactive && Round == 0 && HoldProgress != null) {
                        var summary = new { type = "summary_text", text = "파일의 첫 문장을 확인합니다." };
                        string first = Event(new { type = "response.reasoning_summary_text.delta", output_index = 0, summary_index = 0, delta = summary.text }) +
                            Event(new { type = "response.output_item.added", output_index = 1, item = new { type = "function_call", name = "read" } }) +
                            Event(new { type = "response.function_call_arguments.delta", output_index = 1, delta = "private-placeholder" });
                        var payload = Json.Parse(body);
                        Checks.Assert(payload.Text("service_tier") == "priority", "Fast sends priority on the initial request");
                        Checks.Assert((payload.Value("reasoning") as Obj).Text("summary") == "auto", "request the most detailed supported public summary");
                        Round++;
                        string end = Completed(new { type = "reasoning", summary = new[] { summary }, encrypted_content = "private-placeholder" },
                            Call("ui", "read", new { path = "안내 문구.txt", offset = 0 }));
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PausedStream(first, end, HoldProgress.Task)) };
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Respond(Json.Parse(body)), Encoding.UTF8, "text/event-stream") };
                default: throw new InvalidOperationException("Unexpected request");
            }
        }

        private string Respond(Obj request)
        {
            Round++;
            var items = request.Items("input").ToList();
            if (Interactive) {
                Checks.Assert(request.Text("service_tier") == "priority", "keep selected speed through tool rounds");
                Checks.Assert(request.Text("model") == "test-model" && (request.Value("reasoning") as Obj).Text("effort") == "high",
                    "picker selection sent in request");
                if (Repair) {
                    Checks.Assert(request.Text("instructions").Contains("Full access is enabled"), "agent receives the active full access policy");
                    if (Round == 3) return Completed(
                        Call("make", "create", new { path = "검사.txt", content = "초안", reason = "확인용 파일을 만듭니다." }),
                        Call("fix", "replace", new { path = "검사.txt", old_text = "초안", new_text = "복구 완료", reason = "테스트 문구를 수정합니다." }),
                        Call("probe", "powershell", new { command = "if ((Get-Content -Encoding UTF8 '.\\검사.txt') -eq '복구 완료') { '명령 검증 성공' } else { exit 1 }", reason = "수정 결과를 확인합니다." }));
                    Checks.Assert(items.Last().Text("output").Contains("명령 검증 성공"), "verified command output reaches model");
                    return Completed(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "자동 실행 확인 완료" } } });
                }
                if (Round == 1) return Completed(Call("ui", "read", new { path = "안내 문구.txt", offset = 0 }));
                var answer = "첫 문장은 “" + Json.Parse(items.Last().Text("output")).Text("text") + "”입니다.";
                return Event(new { type = "response.output_text.delta", delta = answer }) +
                    Completed(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = answer } } });
            }
            if (Round <= 4) Checks.Assert((request.Value("reasoning") as Obj).Text("effort") == "high", "selected reasoning effort");
            if (Round == 5) Checks.Assert(items.Any(i => i.Text("call_id") == "e"), "resumed chat sends prior tool results");
            Checks.Assert((bool)request["stream"] && !(bool)request["store"] && request.Items("tools").Single().Text("type") == "namespace",
                "stateless streaming and namespaced tools");
            switch (Round) {
                case 1: return Completed(new { type = "reasoning", encrypted_content = "opaque" },
                    Call("a", "create", new { path = "하위/예제.txt", content = "초안" }));
                case 2:
                    Checks.Assert(items.Last().Text("call_id") == "a" && items.Any(i => i.Text("encrypted_content") == "opaque"), "reasoning replay and correlated output");
                    return Completed(Call("b", "read", new { path = "하위/예제.txt", offset = 0 }), Call("c", "list", new { path = ".", offset = 0 }));
                case 3:
                    Checks.Assert(items.Any(i => i.Text("call_id") == "b" && i.Text("output").Contains("초안")) && items.Last().Text("call_id") == "c", "multiple tool results in order");
                    return Completed(Call("d", "replace", new { path = "하위/예제.txt", old_text = "초안", new_text = "완료" }),
                        Call("e", "powershell", new { command = "Get-Content -Encoding UTF8 -LiteralPath '.\\하위\\예제.txt'" }));
                case 4:
                    Checks.Assert(items.Last().Text("output").Contains("완료"), "shell result returned to model");
                    return Event(new { type = "response.output_text.delta", delta = "마무리" }) +
                        Completed(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "마무리" } } });
                case 5: return Event(new { type = "response.output_item.done", item = Call("f", "create", new { path = "partial.txt", content = "no" }) });
                case 6: return Completed(Call("a", "list", new { path = ".", offset = 0 }));
                case 7: return Event(new { type = "response.failed", response = new { error = new { code = "subscription_sharing_usage_limit_exceeded" } } });
                case 8:
                    Checks.Assert(new HashSet<string>(request.Items("tools").Single().Items("tools").Select(t => t.Text("name")))
                        .SetEquals(new[] { "list", "read", "search", "diagnose_launch", "repair_history", "history_read", "pc_inspect", "file_info", "read_log", "windows_query", "file_locks", "pe_imports", "config_compare",
                            "office_inspect", "office_compare", "patch_inventory", "patch_status" }), "only inspection tools offered in read-only mode");
                    return Completed(Call("g", "create", new { path = "blocked.txt", content = "no" }));
                default:
                    Checks.Assert(items.Last().Text("output").Contains("읽기 전용"), "denial returned to model");
                    return Completed(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "확인" } } });
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) rsa.Dispose(); base.Dispose(disposing); }
    }
}
