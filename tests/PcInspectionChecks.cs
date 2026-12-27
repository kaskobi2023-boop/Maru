using System;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class PcInspectionChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;
        private static Obj Query(string section, string query = "", int offset = 0)
        {
            return new Obj { { "section", section }, { "query", query }, { "offset", offset } };
        }

        private static Obj PathArg(string path)
        {
            return new Obj { { "path", path }, { "reason", "fixture" }, { "observe_seconds", 12 } };
        }

        private static async Task Reject<T>(Func<Task<string>> work, string description) where T : Exception
        {
            bool refused = false;
            try { await work(); }
            catch (T) { refused = true; }
            Checks.Assert(refused, description);
        }

        private static string[] Entries(Obj row)
        {
            return ((IEnumerable)row.Value("entries")).Cast<string>().ToArray();
        }

        internal static async Task Run(string root)
        {
            // Keep the computer's service names, registry contents, addresses and process names out of test logs.
            var folder = Directory.CreateDirectory(Path.Combine(root, "PC 조회")).FullName;
            Review last = null;
            int reviews = 0;
            var work = new Workspace(folder, Path.Combine(root, "pc-backup"), r => { reviews++; last = r; return false; }, delegate { });
            string log = Path.Combine(folder, "실행.log");
            foreach (var enc in new Encoding[] { new UTF8Encoding(false), Encoding.GetEncoding(949), Encoding.Unicode }) {
                string content = String.Concat(Enumerable.Repeat("새 로그가 열렸습니다. 123\r\n", 1950)) + "실행 실패 0x1234";
                File.WriteAllText(log, content, enc);
                string rebuilt = "";
                long before = 0;
                using (var writer = File.Open(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                    for (int page = 0; before >= 0 && page < 12; page++) {
                        var part = Json.Parse(await work.Run("read_log", new Obj { { "path", "실행.log" }, { "before", before } }, None));
                        rebuilt = part.Text("text") + rebuilt;
                        before = part.Number("next", -1);
                    }
                }
                Checks.Assert(rebuilt == content && before == -1, "paged live log preserves exact " + enc.WebName + " text");
            }
            File.WriteAllText(log, new string('x', 3 * 1024 * 1024) + "\r\n최신 항목", new UTF8Encoding(false));
            var latest = Json.Parse(await work.Run("read_log", new Obj { { "path", "실행.log" }, { "before", 0 } }, None));
            Checks.Assert(latest.Text("text").EndsWith("최신 항목") && latest.Number("next") > 0 &&
                latest.Number("end") - latest.Number("start") <= 16384, "bounded latest log page beyond the normal file size limit");
            await Reject<InvalidDataException>(() => work.Run("read_log", new Obj { { "path", "실행.log" }, { "before", -5 } }, None),
                "invalid log offset rejected");
            File.WriteAllBytes(log, new byte[] { 0, 1, 2, 0, 3, 4, 5 });
            await Reject<InvalidDataException>(() => work.Run("read_log", new Obj { { "path", "실행.log" }, { "before", 0 } }, None),
                "binary data rejected by log reader");
            Checks.Assert(RepairJournal.ReadOnlyTool("pc_inspect") && RepairJournal.ReadOnlyTool("file_info") && RepairJournal.ReadOnlyTool("read_log") &&
                !RepairJournal.ReadOnlyTool("verify_launch"), "inspection is read-only while launch still requires permission");
            using (var host = Process.GetCurrentProcess()) {
                var match = Json.Parse(await work.Run("pc_inspect", Query("processes", "pid " + host.Id), None));
                Checks.Assert(Entries(match).Any(s => s.EndsWith("PID " + host.Id, StringComparison.Ordinal)) &&
                    Entries(match).All(s => s.IndexOf("PID " + host.Id, StringComparison.OrdinalIgnoreCase) >= 0),
                    "native process lookup filters case-insensitively and finds this test process");
            }
            foreach (string section in new[] { "services", "apps", "network" }) {
                var page = Json.Parse(await work.Run("pc_inspect", Query(section), None));
                Checks.Assert(page.Text("section") == section && Entries(page).Length <= 60 &&
                    Entries(page).All(s => s.Length <= 241) && (page.Number("next") == 60 || page.Number("next") == -1),
                    "bounded native " + section + " results");
            }
            foreach (var error in new Exception[] { new Win32Exception(5), new InvalidOperationException("fixture", new Win32Exception(5)),
                new System.Security.SecurityException(), new UnauthorizedAccessException() }) {
                var denied = Json.Parse(PcInspection.Read(Query("services"), None, () => { throw error; }));
                Checks.Assert(denied.Text("section") == "services" && Object.Equals(denied.Value("available"), false) &&
                    denied.Text("error") == "access_denied" && denied.Text("message").Contains("권한") &&
                    Entries(denied).Length == 0 && denied.Number("next") == -1, "service access denial is explicit and final");
            }
            var noServices = Json.Parse(PcInspection.Read(Query("services"), None, () => new ServiceController[0]));
            Checks.Assert(!noServices.ContainsKey("error") && !noServices.ContainsKey("available") &&
                Entries(noServices).Length == 0 && noServices.Number("next") == -1, "empty service inventory remains a successful query");
            await Reject<InvalidOperationException>(() => Task.FromResult(PcInspection.Read(Query("services"), None,
                () => { throw new InvalidOperationException("fixture", new Win32Exception(1722)); })),
                "other service manager failures remain visible");
            var empty = Json.Parse(await work.Run("pc_inspect", Query("processes", Guid.NewGuid().ToString("N")), None));
            Checks.Assert(Entries(empty).Length == 0 && empty.Number("next") == -1, "unmatched native filter returns a final empty page");
            const string services = @"HKLM\SYSTEM\CurrentControlSet\Services";
            var first = Json.Parse(await work.Run("pc_inspect", Query("registry32", services), None));
            var second = Json.Parse(await work.Run("pc_inspect", Query("registry32", services, (int)first.Number("next")), None));
            Checks.Assert(Entries(first).Length == 60 && first.Number("next") == 60 && Entries(second).Length > 0 &&
                !Entries(first).Intersect(Entries(second)).Any(), "registry pages use the returned offset without overlapping");
            foreach (string view in new[] { "registry32", "registry64" }) {
                if (view == "registry64" && !Environment.Is64BitOperatingSystem) {
                    await Reject<InvalidOperationException>(() => work.Run("pc_inspect", Query(view, services), None),
                        "no registry64 inspection on 32-bit Windows");
                    continue;
                }
                var metadata = Json.Parse(await work.Run("pc_inspect", Query(view, @"HKLM\Software\Microsoft\Windows NT\CurrentVersion"), None));
                Checks.Assert(Entries(metadata).Length > 0 && Entries(metadata).All(s =>
                    !s.Contains("ProductId = ") && !s.Contains("RegisteredOwner = ") && !s.Contains("DigitalProductId = ")),
                    view + " omits contents of non-diagnostic registry values");
            }
            foreach (string key in new[] { @"HKLM\SAM", @"HKLM\SECURITY", @"HKCU\Environment", @"HKU\Software",
                @"HKLM\Software\..\Security", @"\\server\HKLM\Software", @"HKLM\SYSTEM\CurrentControlSet\ServicesExtra" })
                await Reject<ArgumentException>(() => work.Run("pc_inspect", Query("registry32", key), None),
                    "reject disallowed registry scope before opening a key");
            foreach (var invalid in new[] { Query("other"), Query("apps", "", -1), Query("network", "", 100001),
                Query("processes", new string('x', 481)), Query("registry32", "HKLM\\Software\0") })
                await Reject<ArgumentException>(() => work.Run("pc_inspect", invalid, None), "reject invalid PC inspection input");
            await Reject<OperationCanceledException>(() => work.Run("pc_inspect", Query("apps"), new CancellationToken(true)),
                "cancel PC inspection before enumeration");

            string local = Path.Combine(folder, "문서.txt");
            File.WriteAllText(local, "fixture-content");
            var info = Json.Parse(await work.Run("file_info", PathArg(Path.GetFileName(local)), None));
            Checks.Assert(info.Number("size") == new FileInfo(local).Length && info.Text("modifiedUtc").Length > 0 &&
                !Json.Encode(info).Contains("fixture-content"), "project file_info returns metadata without file content");
            string external = Path.Combine(root, "외부 실행 대상");
            string link = LaunchChecks.CreateFixture(external);
            string exe = Path.Combine(external, "MaruLaunchFixture.exe");
            var selected = new[] { Workspace.CheckProgram(link), Workspace.CheckProgram(exe) };
            foreach (string tool in new[] { "file_info", "diagnose_launch", "verify_launch" })
                await Reject<IOException>(() => work.Run(tool, PathArg(link), None), "refuse unselected external target for " + tool);
            work.SetLaunchTargets(new[] { selected[0] });
            var shortcutInfo = Json.Parse(await work.Run("file_info", PathArg(link), None));
            Checks.Assert(shortcutInfo.Number("size") == new FileInfo(link).Length && !shortcutInfo.ContainsKey("fileVersion"),
                "shortcut metadata describes the selected file itself");
            await Reject<IOException>(() => work.Run("file_info", PathArg(exe), None),
                "a selected shortcut does not grant separate file access to its target");
            var resolved = Json.Parse(await work.Run("diagnose_launch", PathArg(link), None));
            Checks.Assert(resolved.Text("executable") == exe && Object.Equals(resolved.Value("hasArguments"), true) &&
                !resolved.ContainsKey("arguments"), "inspect explicitly selected shortcut without returning arguments");
            work.SetLaunchTargets(selected);
            var version = Json.Parse(await work.Run("file_info", PathArg(exe), None));
            Checks.Assert(version.Number("size") == new FileInfo(exe).Length && version.ContainsKey("fileVersion") &&
                version.ContainsKey("company") && version.ContainsKey("product"), "selected program has native version metadata");
            foreach (string tool in new[] { "read", "list", "replace" })
                await Reject<IOException>(() => work.Run(tool, PathArg(exe), None), "program attachment never grants absolute " + tool);
            var wrong = Path.Combine(external, "app.settings");
            work.SetLaunchTargets(new[] { wrong });
            await Reject<IOException>(() => work.Run("file_info", PathArg(wrong), None), "reject non-program outside the project even with stale selection");
            work.SetLaunchTargets(selected);
            Checks.Assert(reviews == 0, "no launch or approvals during metadata inspection");
            string declined = await work.Run("verify_launch", PathArg(link), None);
            Checks.Assert(reviews == 1 && last.IsCommand && last.Path == link && last.After.Contains("12초") &&
                declined.Contains("거절"), "verify_launch displays the requested duration and accepts denial");
            work.SetLaunchTargets(null);
            await Reject<IOException>(() => work.Run("diagnose_launch", PathArg(link), None), "clearing attachments revokes external launch scope");
            await Reject<OperationCanceledException>(() => work.Run("file_info", PathArg(exe), new CancellationToken(true)),
                "cancel file inspection before touching the file");
        }
    }
}
