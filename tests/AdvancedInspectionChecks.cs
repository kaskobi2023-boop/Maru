using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class AdvancedInspectionChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;

        private static Obj Args(string section, string query, string baseline = "", int offset = 0)
        {
            return new Obj { { "section", section }, { "query", query }, { "baseline", baseline }, { "offset", offset } };
        }

        private static Obj FileArgs(string file)
        {
            return new Obj { { "path", file }, { "offset", 0 } };
        }

        private static async Task Reject<T>(Func<Task<string>> operation, string message) where T : Exception
        {
            bool rejected = false;
            try { await operation(); }
            catch (T) { rejected = true; }
            Checks.Assert(rejected, message);
        }

        // Handwritten PE data only. The fixtures have no entry point, executable section or valid code.
        private static void Image(string path, bool x64, bool invalidRva = false)
        {
            var bytes = new byte[2048];
            using (var stream = new MemoryStream(bytes))
            using (var writer = new BinaryWriter(stream)) {
                writer.Write((ushort)0x5a4d);
                stream.Position = 60;
                writer.Write(128);
                stream.Position = 128;
                writer.Write(0x4550);
                writer.Write((ushort)(x64 ? 0x8664 : 0x14c));
                writer.Write((ushort)1);
                stream.Position = 128 + 20;
                int length = x64 ? 240 : 224;
                writer.Write((ushort)length);
                writer.Write((ushort)2);
                const int optional = 152;
                writer.Write((ushort)(x64 ? 0x20b : 0x10b));
                stream.Position = optional + 60;
                writer.Write(512);
                int directories = optional + (x64 ? 112 : 96);
                stream.Position = directories - 4;
                writer.Write(16);
                stream.Position = directories + 8;
                writer.Write(0x1000);
                writer.Write(60);
                stream.Position = directories + 13 * 8;
                writer.Write(0x1060);
                writer.Write(64);
                stream.Position = optional + length + 12;
                writer.Write(0x1000);
                writer.Write(1536);
                writer.Write(512);
                stream.Position = 512 + 12;
                writer.Write(invalidRva ? -1 : 0x1100);
                stream.Position = 512 + 20 + 12;
                writer.Write(0x1140);
                stream.Position = 512 + 0x60;
                writer.Write(1);
                writer.Write(0x1180);
                stream.Position = 512 + 0x100;
                writer.Write(Encoding.ASCII.GetBytes("MaruFixture.dll\0"));
                stream.Position = 512 + 0x140;
                writer.Write(Encoding.ASCII.GetBytes("..\\outside.dll\0"));
                stream.Position = 512 + 0x180;
                writer.Write(Encoding.ASCII.GetBytes("MaruNotPresent.dll\0"));
            }
            File.WriteAllBytes(path, bytes);
        }

        internal static async Task Run(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "고급 진단")).FullName;
            var work = new Workspace(folder, null, r => { throw new Exception("unexpected approval"); }, delegate { });
            foreach (string tool in new[] { "windows_query", "pe_imports", "file_locks", "config_compare" }) {
                Checks.Assert(AdvancedInspection.IsTool(tool) && RepairJournal.ReadOnlyTool(tool), tool + " is read-only");
                await Reject<OperationCanceledException>(() => work.Run(tool, new Obj(), new CancellationToken(true)),
                    tool + " honors cancellation before reading");
            }
            string target = Path.Combine(folder, "test.exe");
            string dependency = Path.Combine(folder, "MaruFixture.dll");
            Image(target, false);
            Image(dependency, true);
            var image = Json.Parse(await work.Run("pe_imports", FileArgs("test.exe"), None));
            var imports = image.Items("entries").ToArray();
            Checks.Assert(image.Text("machine") == "x86" && imports.Length == 3 &&
                ((Obj)imports[0].Value("adjacent")).Text("status") == "machine_mismatch" &&
                imports[1].Text("status") == "unsupported_name" && !imports[1].ContainsKey("adjacent") &&
                Object.Equals(imports[2].Value("delay"), true) && ((Obj)imports[2].Value("adjacent")).Text("status") == "not_found",
                "PE imports detect mismatched architecture, reject embedded paths and include delay imports");
            var native = Json.Parse(await work.Run("pe_imports", FileArgs("MaruFixture.dll"), None));
            Checks.Assert(native.Text("machine") == "x64" && native.Items("entries").Count() == 3,
                "x86 parser reads PE32+ directories");
            Image(target, false, true);
            await Reject<InvalidDataException>(() => work.Run("pe_imports", FileArgs("test.exe"), None),
                "PE reader refuses an unmapped name RVA");
            File.WriteAllBytes(target, new byte[] { 77, 90 });
            await Reject<InvalidDataException>(() => work.Run("pe_imports", FileArgs("test.exe"), None),
                "PE reader refuses truncated headers");
            using (var host = Process.GetCurrentProcess()) {
                string self = host.MainModule.FileName;
                await Reject<IOException>(() => work.Run("pe_imports", FileArgs(self), None),
                    "unattached absolute program is out of scope");
                work.SetLaunchTargets(new[] { Workspace.CheckProgram(self) });
                var selfImage = Json.Parse(await work.Run("pe_imports", FileArgs(self), None));
                Checks.Assert(selfImage.Text("target") == "x86" && Object.Equals(selfImage.Value("managed"), true) &&
                    selfImage.Items("entries").Any(i => i.Text("name").ToLowerInvariant() == "mscoree.dll" &&
                        ((Obj)i.Value("system")).Text("status") == "found"), "attached managed PE has the expected x86 CLR bootstrap DLL");
                var modules = Json.Parse(await work.Run("windows_query", Args("modules", host.Id.ToString()), None));
                Checks.Assert(modules.Number("pid") == host.Id && modules.Items("entries").Count() > 0 &&
                    modules.Items("entries").Count() <= 24, "read this process's loaded modules without commands");
            }
            using (var host = Process.GetCurrentProcess())
            using (var held = File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                var users = Json.Parse(await work.Run("file_locks", FileArgs("test.exe"), None));
                Checks.Assert(users.Items("entries").Any(e => e.Number("pid") == host.Id) &&
                    users.Items("entries").Count() <= 48 && held.CanRead,
                    "Restart Manager reports the process holding this fixture and preserves the handle");
            }
            await Reject<IOException>(() => work.Run("file_locks", FileArgs(@"..\external"), None), "file usage check respects project scope");

            const string clsid = "{00021401-0000-0000-C000-000000000046}";
            var com = Json.Parse(await work.Run("windows_query", Args("com", clsid), None));
            Checks.Assert(com.Items("entries").Count() == (Environment.Is64BitOperatingSystem ? 2 : 1) &&
                com.Items("entries").All(e => Object.Equals(e.Value("registered"), true) && e.Text("inprocServer").Length > 0),
                "Shell Link COM registration is inspected in each available registry view");
            var missing = Json.Parse(await work.Run("windows_query", Args("com", "Maru.NoSuchComponent"), None));
            Checks.Assert(missing.Items("entries").All(e => Object.Equals(e.Value("registered"), false)),
                "missing ProgID reports absence without activation");
            foreach (string section in new[] { "events_application", "events_system", "connections" }) {
                var result = Json.Parse(await work.Run("windows_query", Args(section, Guid.NewGuid().ToString("N")), None));
                Checks.Assert(result.Text("section") == section && ((IEnumerable)result.Value("entries")).Cast<object>().Count() == 0 &&
                    result.Number("next") == -1 && result.Number("scanned") <= 512, "bounded local " + section + " search");
            }
            foreach (var bad in new[] { Args("modules", "-1"), Args("com", @"Software\Classes"), Args("events_security", ""),
                Args("connections", "", "", -1), Args("connections", "bad\0query") })
                await Reject<ArgumentException>(() => work.Run("windows_query", bad, None), "invalid local query refused");

            const string config = "fixture.ini";
            string file = Path.Combine(folder, config);
            string absent = Json.Parse(await work.Run("config_compare", Args("file", config), None)).Require("baseline");
            File.WriteAllText(file, "[test]\r\nkey=private-before");
            var created = Json.Parse(await work.Run("config_compare", Args("file", config, absent), None));
            Checks.Assert(Object.Equals(created.Value("existed"), false) && Object.Equals(created.Value("exists"), true) &&
                created.Number("differences") == 2, "comparison detects creation of a workspace config file");
            string captured = await work.Run("config_compare", Args("file", config), None);
            string baseline = Json.Parse(captured).Require("baseline");
            File.WriteAllText(file, "[test]\r\nkey=private-after\r\n" + String.Join("\r\n", Enumerable.Repeat("private-other", 26)));
            string compared = await work.Run("config_compare", Args("file", config, baseline), None);
            var page = Json.Parse(compared);
            var more = Json.Parse(await work.Run("config_compare", Args("file", config, baseline, (int)page.Number("next")), None));
            Checks.Assert(!captured.Contains("private-") && !compared.Contains("private-") && page.Number("differences") == 27 &&
                page.Items("entries").First().Number("line") == 2 && page.Items("entries").First().Text("change") == "changed" &&
                more.Items("entries").Count() == 3 && more.Number("next") == -1,
                "file snapshot comparison pages changed lines without contents");
            await Reject<ArgumentException>(() => work.Run("config_compare", Args("file", "other.ini", baseline), None),
                "comparison rejects baseline for a different file");
            await Reject<IOException>(() => work.Run("config_compare", Args("file", @"..\outside"), None),
                "comparison cannot escape workspace");
            const string key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            string original = await work.Run("config_compare", Args("registry32", key), None);
            string id = Json.Parse(original).Require("baseline");
            var unchanged = Json.Parse(await work.Run("config_compare", Args("registry32", key, id), None));
            Checks.Assert(Json.Parse(original).Number("count") > 0 && !original.Contains("ProductId") &&
                Object.Equals(unchanged.Value("changed"), false), "registry snapshot compares names and value hashes privately");
            await Reject<ArgumentException>(() => work.Run("config_compare", Args("registry64", key, id), None),
                "baseline cannot change registry view");
            await Reject<ArgumentException>(() => work.Run("config_compare", Args("registry32", @"HKLM\SAM"), None),
                "registry comparison enforces local scope");
        }
    }
}
