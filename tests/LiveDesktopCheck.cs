using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Maru
{
    // Opt-in. The only shareable window belongs to this synthetic child. Never use real user windows.
    internal static class LiveDesktopCheck
    {
        private const string Prefix = "MaruWindowCheck-";
        internal static int Fixture(string id)
        {
            Guid value;
            if (!Guid.TryParseExact(id, "N", out value)) return 2;
            string dir = Path.Combine(Path.GetTempPath(), Prefix + id);
            if (!Directory.Exists(dir)) return 2;
            Application.EnableVisualStyles();
            using (var form = new Form { Text = "Maru UI test " + id.Substring(0,6), ClientSize = new Size(660,360),
                StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, BackColor = Color.White, Font = new Font("Segoe UI", 15) })
            using (var timer = new System.Windows.Forms.Timer { Interval = 800 }) {
                var header = new Label { Text = "Windows diagnostic test", Left = 25, Top = 15, Width = 600, Height = 40 };
                var start = new Button { Text = "Start", Left = 140, Top = 70, Width = 380, Height = 82 };
                var field = new TextBox { Left = 70, Top = 190, Width = 520, Enabled = false };
                var state = new Label { Left = 30, Top = 258, Width = 610, Height = 75, Text = "Click Start to enable the input field." };
                form.Controls.AddRange(new Control[] {header, start, field, state});
                start.Click += delegate { field.Enabled = true; start.Enabled = false; state.Text = "Ready. Type MARU and press Enter."; field.Focus(); };
                field.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.KeyCode == Keys.Enter && field.Text == "MARU") {
                        e.SuppressKeyPress = true;
                        string receipt = "OK-" + new Random().Next(100000,1000000);
                        state.Text = "Success!  " + receipt;
                        field.ReadOnly = true;
                        File.WriteAllText(Path.Combine(dir, "observed.txt"), receipt);
                    }
                };
                DateTime deadline = DateTime.UtcNow.AddMinutes(4);
                timer.Tick += delegate { if (DateTime.UtcNow > deadline) form.Close(); };
                timer.Start();
                Application.Run(form);
            }
            return 0;
        }
        internal static int Run()
        {
            string dir = null, empty = null;
            Process fixture = null;
            try {
                string profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
                if (!File.Exists(Path.Combine(profilePath,"account.dat"))) throw new IOException("No Maru login");
                string id = Guid.NewGuid().ToString("N");
                dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Prefix+id)).FullName;
                empty = Directory.CreateDirectory(Path.Combine(dir, "workspace")).FullName;
                using (var profile = new Profile(profilePath))
                using (var service = new Service())
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(155))) {
                    var account = profile.Data.SelectedAccount();
                    if (account == null || !account.Enabled) throw new InvalidOperationException("Maru is not signed in");
                    var login = new Login(service,profile);
                    var models = login.Models(account,limit.Token).GetAwaiter().GetResult();
                    var model = models.FirstOrDefault(m => m.Id == account.Model && m.SupportsImageInput) ?? models.First(m=>m.SupportsImageInput);
                    fixture = Process.Start(new ProcessStartInfo { FileName = Assembly.GetExecutingAssembly().Location,
                        Arguments = "--desktop-fixture " + id, UseShellExecute = false, CreateNoWindow = true });
                    var ready = Stopwatch.StartNew();
                    while (!fixture.HasExited && ready.ElapsedMilliseconds < 12000) {
                        fixture.Refresh();
                        if (fixture.MainWindowHandle != IntPtr.Zero && fixture.MainWindowTitle == "Maru UI test " + id.Substring(0,6)) break;
                        Thread.Sleep(60);
                    }
                    if (fixture.HasExited || fixture.MainWindowHandle == IntPtr.Zero) throw new TimeoutException("Fixture did not show its window");
                    int pid = fixture.Id;
                    var record = ChatRecord.New("diagnostic-test",empty,"synthetic window");
                    var agent = new Agent(service, new Workspace(empty, null, r=>false, s=>{}), (k,v)=> {
                        if (k == "tool" && v.StartsWith("화면")) Console.WriteLine("Desktop action requested");
                    }, record);
                    string title = "Maru UI test " + id.Substring(0,6);
                    int picks=0, actions=0;
                    var desktop = new DesktopSession(reason => {
                        picks++;
                        var target = new DesktopControl().ListWindows().Single(w=>w.Pid==pid && w.Title==title);
                        DesktopNativeChecks.ActivateFixture(target, fixture);
                        return target;
                    }, (tool, detail, reason) => ++actions <= 10);
                    const string prompt = "선택된 시험 창에서만 작업하세요. 화면을 보고 Start 버튼을 클릭한 다음, 활성화된 입력칸에 MARU를 입력하고 Enter 키를 누르세요. " +
                        "결과 화면을 다시 캡처해 표시된 OK-로 시작하는 확인 코드를 정확히 답하세요. 화면 조작 도구만 사용하세요. 파일이나 명령은 사용하지 마세요.";
                    agent.Ask(prompt,model.Id,ct=>login.Access(account,ct),limit.Token,summaries:false,desktop:desktop).GetAwaiter().GetResult();
                    string observedPath = Path.Combine(dir, "observed.txt");
                    string response = String.Concat(record.Turns.SelectMany(t=>t).OfType<System.Collections.Generic.Dictionary<string,object>>()
                        .Where(i=>i.Text("role")=="assistant").SelectMany(i=>i.Items("content")).Select(i=>i.Text("text")));
                    if (!File.Exists(observedPath) || !response.Contains(File.ReadAllText(observedPath)) || picks != 1 || actions < 3) {
                        foreach (var obj in record.Turns.SelectMany(t=>t).OfType<System.Collections.Generic.Dictionary<string,object>>())
                            if (obj.Text("type") == "function_call") Console.WriteLine("Requested tool: " + obj.Text("name"));
                            else if (obj.Text("type") == "function_call_output") Console.WriteLine("Tool result: " + obj.Text("output").Substring(0,Math.Min(400,obj.Text("output").Length)));
                        throw new IOException("The fixture events and visual confirmation code did not verify the whole flow");
                    }
                    Console.WriteLine("PASS " + model.Id + " captured only the test window, clicked Start, entered text, pressed Enter and read the random confirmation shown afterwards.");
                    return 0;
                }
            } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name+" "+e.Message); return 1; }
            finally {
                if (fixture != null) {
                    if (!fixture.HasExited) { fixture.CloseMainWindow(); if (!fixture.WaitForExit(3000)) {fixture.Kill(); fixture.WaitForExit(3000);} }
                    fixture.Dispose();
                }
                if (dir != null) {
                    string marker=Path.Combine(dir,"observed.txt");
                    if (File.Exists(marker)) File.Delete(marker);
                    if (empty != null && !Directory.EnumerateFileSystemEntries(empty).Any()) Directory.Delete(empty);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
            }
        }
    }
}
