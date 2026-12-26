using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Maru
{
    internal static partial class PatchTools
    {
        internal sealed class ApplicationInfo
        {
            public string name { get; set; }
            public string version { get; set; }
            public string source { get; set; }
            public string bits { get; set; }
            public string installer { get; set; }
            public string language { get; set; }
            public string productCode { get; set; }
            public string[] updates { get; set; }
            public bool updatesComplete { get; set; }
        }

        private const int Machine = 4;
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetProductInfoEx(string product, string user, int context, string property,
            StringBuilder value, ref uint size);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiEnumPatchesEx(string product, string user, int context, int filter, uint index,
            StringBuilder patch, StringBuilder target, out int targetContext, IntPtr targetUser, IntPtr size);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetPatchInfoEx(string patch, string product, string user, int context,
            string property, StringBuilder value, ref uint size);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetSummaryInformation(uint database, string path, uint count, out uint summary);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiSummaryInfoGetProperty(uint summary, uint id, out uint type, out int number,
            out long time, StringBuilder value, ref uint size);
        [DllImport("msi.dll")]
        private static extern uint MsiCloseHandle(uint handle);

        private static string SummaryValue(string package, uint property)
        {
            uint handle;
            if (MsiGetSummaryInformation(0, package, 0, out handle) != 0) return "";
            try {
                var text = new StringBuilder(4096);
                uint size = (uint)text.Capacity, type;
                int number;
                long time;
                return MsiSummaryInfoGetProperty(handle, property, out type, out number, out time, text, ref size) == 0 ?
                    text.ToString() : "";
            } finally { MsiCloseHandle(handle); }
        }

        private static string ProductValue(string product, string key)
        {
            var value = new StringBuilder(1024);
            uint size = (uint)value.Capacity;
            return MsiGetProductInfoEx(product, null, Machine, key, value, ref size) == 0 ? value.ToString() : "";
        }

        private static string PatchValue(string patch, string product, string key)
        {
            var value = new StringBuilder(1024);
            uint size = (uint)value.Capacity;
            return MsiGetPatchInfoEx(patch, product, null, Machine, key, value, ref size) == 0 ? value.ToString() : "";
        }

        private static void ReadMsi(ApplicationInfo app, CancellationToken cancel)
        {
            string id = app.productCode, version = ProductValue(id, "VersionString");
            if (version == "") return;
            app.version = version;
            app.language = ProductValue(id, "Language");
            string package = ProductValue(id, "LocalPackage");
            string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
            if (package.StartsWith(cache + "\\", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(package.Substring(cache.Length + 1), @"(?i)^[a-f0-9]+\.msi$")) {
                string template = SummaryValue(package, 7).Split(';')[0];
                if (template == "Intel" || template == "x64") app.bits = template == "Intel" ? "x86" : "x64";
            }
            var patches = new List<string>();
            for (uint i = 0; i < 128; i++) {
                cancel.ThrowIfCancellationRequested();
                var code = new StringBuilder(39);
                int context;
                uint status = MsiEnumPatchesEx(id, null, Machine, 1, i, code, new StringBuilder(39), out context,
                    IntPtr.Zero, IntPtr.Zero);
                if (status != 0) { app.updatesComplete = status == 259; break; }
                string label = PatchValue(code.ToString(), id, "DisplayName");
                patches.Add(label == "" ? code.ToString() : label);
            }
            app.updates = patches.ToArray();
        }

        private static string ReadValue(RegistryKey key, string name)
        {
            return Convert.ToString(key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames));
        }

        private static List<ApplicationInfo> Applications(string query, List<string> gaps, CancellationToken cancel)
        {
            var list = new List<ApplicationInfo>();
            var views = Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry32, RegistryView.Registry64 }
                : new[] { RegistryView.Registry32 };
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in views) {
                cancel.ThrowIfCancellationRequested();
                string source = hive + "/" + view;
                try {
                    using (var root = RegistryKey.OpenBaseKey(hive, view)) {
                        if (hive == RegistryHive.LocalMachine)
                        using (var key = root.OpenSubKey(@"Software\Microsoft\Office\ClickToRun\Configuration")) {
                            if (key != null) {
                                string name = "Office " + ReadValue(key, "ProductReleaseIds");
                                if (name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                                    list.Add(new ApplicationInfo { source = source, name = name, installer = "Click-to-Run",
                                        version = ReadValue(key, "VersionToReport"), language = ReadValue(key, "ClientCulture"),
                                        bits = ReadValue(key, "Platform") });
                            }
                        }
                        using (var folder = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall")) {
                            if (folder == null) continue;
                            foreach (string item in folder.GetSubKeyNames()) {
                                cancel.ThrowIfCancellationRequested();
                                if (list.Count >= 36) { gaps.Add("상한 도달 · 더 좁은 제품명으로 조회"); return list; }
                                using (var key = folder.OpenSubKey(item)) {
                                    if (key == null) continue;
                                    string name = ReadValue(key, "DisplayName");
                                    if (name == "" || name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    Guid guid;
                                    bool msi = ReadValue(key, "WindowsInstaller") == "1" && Guid.TryParseExact(item, "B", out guid);
                                    var app = new ApplicationInfo { name = name, source = source, language = ReadValue(key, "Language"),
                                        version = ReadValue(key, "DisplayVersion"), bits = "", installer = msi ? "MSI" : "unknown" };
                                    if (msi && hive == RegistryHive.LocalMachine) {
                                        app.productCode = item;
                                        ReadMsi(app, cancel);
                                    }
                                    list.Add(app);
                                }
                            }
                        }
                    }
                } catch (Exception e) {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)) throw;
                    gaps.Add(source + " · " + e.GetType().Name);
                }
            }
            return list;
        }

        private static string OsName()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                return key == null ? "" : ReadValue(key, "ProductName");
        }

        private static string Inventory(string query, CancellationToken cancel)
        {
            if (String.IsNullOrWhiteSpace(query)) throw new InvalidDataException("제품명 일부를 지정하세요.");
            var gaps = new List<string>();
            var apps = Applications(query.Trim(), gaps, cancel);
            var os = Environment.OSVersion;
            return Json.Encode(new {
                os = OsName(), version = os.Version.ToString(), servicePack = os.ServicePack,
                osBits = Environment.Is64BitOperatingSystem ? "x64" : "x86",
                applications = apps.Select(a => new { a.name, a.version, a.source, a.bits, a.installer, a.language,
                    a.productCode, applied = a.updates == null ? null : a.updates.SelectMany(ExtractKb).Distinct().ToArray(),
                    count = a.updates == null ? -1 : a.updates.Length, a.updatesComplete }),
                gaps, note = "앱 비트 수는 MSI 템플릿 또는 간편 실행 설정 기준. 공란은 미확인. KB 목록은 시스템 MSI 적용 패치 표시 이름에서 추출한 일부입니다."
            });
        }
    }
}
