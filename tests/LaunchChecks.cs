using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class LaunchChecks
    {
        internal static string CreateFixture(string folder)
        {
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, "MaruLaunchFixture.exe");
            string shortcut = Path.Combine(folder, "시작.lnk");
            File.WriteAllText(Path.Combine(folder, "app.settings"), "mode=broken", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(folder, "MaruLaunchFixture.cs"), @"
using System;
using System.IO;
using System.Windows.Forms;
class Demo {
    [STAThread] static int Main(string[] args) {
        if (args.Length != 1 || args[0] != ""--maru-test"") return 72;
        if (!File.Exists(""app.settings"") || File.ReadAllText(""app.settings"").Trim() != ""mode=ready"") return 73;
        using (var window = new Form { Text = ""Maru launch fixture"" })
        using (var timer = new Timer { Interval = 250 }) {
            DateTime deadline = DateTime.UtcNow.AddSeconds(45);
            timer.Tick += delegate { if (DateTime.UtcNow >= deadline || File.Exists(""close-fixture.flag"")) window.Close(); };
            timer.Start();
            Application.Run(window);
        }
        return 0;
    }
}");
            using (var compiler = Process.Start(new ProcessStartInfo {
                FileName = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "csc.exe"), WorkingDirectory = folder,
                Arguments = "/nologo /target:winexe /platform:x86 /r:System.Windows.Forms.dll /out:MaruLaunchFixture.exe MaruLaunchFixture.cs",
                UseShellExecute = false, CreateNoWindow = true
            })) {
                if (!compiler.WaitForExit(30000) || compiler.ExitCode != 0) throw new IOException("Could not build launch fixture");
            }
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object link = null;
            try {
                link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
                Type type = link.GetType();
                type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                type.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { "--maru-test" });
                type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { folder });
                type.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            } finally {
                if (link != null) Marshal.FinalReleaseComObject(link);
                Marshal.FinalReleaseComObject(shell);
            }
            return shortcut;
        }

        internal static void CloseFixture(string folder, int pid)
        {
            File.WriteAllText(Path.Combine(folder, "close-fixture.flag"), "");
            if (pid <= 0) return;
            try {
                using (var fixture = Process.GetProcessById(pid)) {
                    if (!String.Equals(fixture.MainModule.FileName, Path.Combine(folder, "MaruLaunchFixture.exe"), StringComparison.OrdinalIgnoreCase)) return;
                    if (!fixture.WaitForExit(5000)) throw new IOException("Fixture window did not close");
                }
            } catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        internal static async Task Run(string root)
        {
            var cancel = CancellationToken.None;
            string folder = Path.Combine(root, "시작 진단");
            string shortcut = CreateFixture(folder);
            var metadata = Json.Parse(await LaunchDiagnostics.Inspect(shortcut, cancel));
            Checks.Assert(metadata.Text("workingDirectory") == folder &&
                metadata.Text("executable") == Path.Combine(folder, "MaruLaunchFixture.exe") &&
                Object.Equals(metadata.Value("hasArguments"), true) && metadata.Text("imageMachine") == "i386" &&
                !metadata.ContainsKey("arguments"), "local shortcut diagnostics preserve target, arguments indicator and working directory");
            var broken = Json.Parse(await LaunchDiagnostics.Verify(LaunchDiagnostics.Prepare(shortcut), cancel));
            Checks.Assert(broken.Text("state") == "exited" && broken.Number("exitCode") == 73, "observe startup failure through the original shortcut");
            var workspace = new Workspace(folder, Path.Combine(root, "launch-backups"), review => true, delegate { });
            string changed = await workspace.Run("replace", Json.Parse(Json.Encode(new { path = "app.settings",
                old_text = "mode=broken", new_text = "mode=ready", reason = "Repair the fixture configuration." })), cancel);
            Checks.Assert(changed.Contains("저장 완료"), "repair the startup fixture with the normal file editing tool");
            var fixedApp = Json.Parse(await LaunchDiagnostics.Verify(LaunchDiagnostics.Prepare(shortcut), cancel));
            try {
                Checks.Assert(fixedApp.Text("state") == "window_observed" && Object.Equals(fixedApp.Value("responding"), true) &&
                    fixedApp.Text("windowTitle") == "Maru launch fixture", "verify a visible responsive window after repair using the same shortcut");
            } finally { CloseFixture(folder, (int)fixedApp.Number("processId")); }
            var plan = LaunchDiagnostics.Prepare(shortcut);
            using (FileStream append = File.Open(shortcut, FileMode.Append)) append.WriteByte(0);
            var replaced = Json.Parse(await LaunchDiagnostics.Verify(plan, cancel));
            Checks.Assert(replaced.Text("state") == "blocked" && replaced.Value("processId") == null, "a shortcut changed after approval is not executed");
            string missing = Path.Combine(folder, "missing.exe");
            var absent = Json.Parse(await LaunchDiagnostics.Inspect(missing, cancel));
            Checks.Assert(Object.Equals(absent.Value("executableExists"), false) &&
                Json.Parse(await LaunchDiagnostics.Verify(LaunchDiagnostics.Prepare(missing), cancel)).Text("state") == "blocked",
                "missing executable can be diagnosed without attempting to launch");
        }
    }
}
