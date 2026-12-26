using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class LaunchExtendedChecks
    {
        private static string Build(string folder)
        {
            string exe = Path.Combine(folder, "MaruHandoff.exe");
            File.WriteAllText(Path.Combine(folder, "MaruHandoff.cs"), @"
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
class Fixture {
    [STAThread] static int Main(string[] args) {
        if (args.Length == 0) {
            using (var child = Process.Start(new ProcessStartInfo {
                FileName = Application.ExecutablePath, Arguments = ""--child"", UseShellExecute = false
            })) File.WriteAllText(""child.pid"", child.Id.ToString());
            return 0;
        }
        bool existing = args[0] == ""--existing"";
        using (var window = new Form { Text = ""fixture-private-caption"", ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Location = new Point(-5000,-5000) })
        using (var dialog = new Form { Text = ""Error fixture-private-dialog"", ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Location = new Point(-5000,-5000) })
        using (var timer = new Timer { Interval = 150 }) {
            DateTime end = DateTime.UtcNow.AddSeconds(22);
            timer.Tick += delegate {
                if (DateTime.UtcNow >= end || File.Exists(""done.flag"")) window.Close();
                else if (existing) File.WriteAllText(""ready.flag"", """");
                else if (!dialog.Visible) dialog.Show(window);
            };
            timer.Start();
            Application.Run(window);
        }
        return 0;
    }
}", Encoding.UTF8);
            using (var compiler = Process.Start(new ProcessStartInfo {
                FileName = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "csc.exe"), WorkingDirectory = folder,
                Arguments = "/nologo /target:winexe /platform:x86 /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:MaruHandoff.exe MaruHandoff.cs",
                UseShellExecute = false, CreateNoWindow = true
            })) {
                if (!compiler.WaitForExit(30000) || compiler.ExitCode != 0) throw new IOException("Could not build handoff fixture");
            }
            return exe;
        }

        internal static async Task Run(string root)
        {
            Checks.Assert(LaunchDiagnostics.ObservationSeconds(new Obj()) == 5 &&
                LaunchDiagnostics.ObservationSeconds(Json.Parse(@"{""observe_seconds"":60}")) == 60, "5-second legacy observation and explicit long startup");
            foreach (object bad in new object[] { 0, 61, 1.5, "2", null }) {
                bool rejected = false;
                try { LaunchDiagnostics.ObservationSeconds(new Obj { { "observe_seconds", bad } }); }
                catch (ArgumentException) { rejected = true; }
                Checks.Assert(rejected, "reject malformed or out-of-range launch observation");
            }
            string folder = Directory.CreateDirectory(Path.Combine(root, "실행기와 자식")).FullName;
            string exe = Build(folder);
            using (var existing = Process.Start(new ProcessStartInfo {
                FileName = exe, WorkingDirectory = folder, Arguments = "--existing", UseShellExecute = false
            })) {
                try {
                    for (int i = 0; i < 100 && !File.Exists(Path.Combine(folder, "ready.flag")); i++) await Task.Delay(80);
                    Checks.Assert(File.Exists(Path.Combine(folder, "ready.flag")), "existing instance ready");
                    string raw = await LaunchDiagnostics.Verify(LaunchDiagnostics.Prepare(exe), CancellationToken.None, null, 3);
                    var result = Json.Parse(raw);
                    int child = Int32.Parse(File.ReadAllText(Path.Combine(folder, "child.pid")));
                    Checks.Assert(result.Text("state") == "exited" && result.Number("exitCode") == 0 &&
                        result.Number("observedMs") >= 2950 && result.Number("childCount") >= 1 &&
                        result.Items("processes").Any(p => p.Text("role") == "child" && p.Number("pid") == child &&
                            p.Number("parentPid") == result.Number("processId") && Object.Equals(p.Value("runningAtEnd"), true)),
                        "observe the child beyond the short-lived launcher's exit");
                    Checks.Assert(result.Number("existingCount") == 1 &&
                        result.Items("windows").Any(w => w.Number("pid") == existing.Id && Object.Equals(w.Value("presentBefore"), true)),
                        "distinguish existing same-image windows from the new process");
                    Checks.Assert(result.Number("newWindowCount") >= 2 && result.Number("dialogCount") >= 1 &&
                        result.Number("errorDialogCount") >= 1 && !raw.Contains("fixture-private"),
                        "identify a new child error dialog without logging child or existing captions");
                    using (var stop = new CancellationTokenSource()) {
                        var observation = new LaunchObservation(exe);
                        observation.Before(stop.Token);
                        var report = new Obj();
                        stop.CancelAfter(150);
                        observation.Watch(null, report, DateTime.UtcNow, 60, stop.Token);
                        Checks.Assert(report.Number("observedMs") < 4000 && Object.Equals(report.Value("observationLimited"), true) &&
                            !existing.HasExited, "cancel observation promptly without closing the application");
                    }
                } finally {
                    File.WriteAllText(Path.Combine(folder, "done.flag"), "");
                    existing.WaitForExit(5000);
                    string pid = Path.Combine(folder, "child.pid");
                    if (File.Exists(pid)) try {
                        using (var proc = Process.GetProcessById(Int32.Parse(File.ReadAllText(pid)))) proc.WaitForExit(5000);
                    } catch (ArgumentException) { }
                }
            }
        }
    }
}
