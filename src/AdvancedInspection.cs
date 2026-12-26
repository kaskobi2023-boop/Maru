using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Local diagnostics only. Files must first pass Workspace's project/attachment checks.
    internal static partial class AdvancedInspection
    {
        private const int PageSize = 24;

        internal static bool IsTool(string name)
        {
            return name == "windows_query" || name == "pe_imports" || name == "file_locks" || name == "config_compare";
        }

        internal static string Read(string name, Obj args, string validatedPath, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            object raw = args.Value("offset");
            long offset = args.Number("offset", args.ContainsKey("offset") ? -1 : 0);
            if ((args.ContainsKey("offset") && !(raw is int || raw is long)) || offset < 0 || offset > 100000)
                throw new ArgumentException("offset은 0부터 100000까지의 정수로 지정하세요.");
            object result;
            if (name == "pe_imports" || name == "file_locks") {
                CheckLocalFile(validatedPath, false);
                result = name == "pe_imports" ? Imports(validatedPath, (int)offset, cancel) : Locks(validatedPath, cancel);
            } else {
                string section = args.Require("section").ToLowerInvariant();
                string query = args.Text("query");
                if (!(args.Value("query") is string) || query.Length > 480 || query.Any(Char.IsControl))
                    throw new ArgumentException("조회할 이름 또는 경로를 확인하세요.");
                if (name == "config_compare")
                    result = Compare(section, query, validatedPath, args, (int)offset, cancel);
                else if (name == "windows_query")
                    result = Query(section, query.Trim(), (int)offset, cancel);
                else throw new ArgumentException("알 수 없는 진단 도구입니다.");
            }
            cancel.ThrowIfCancellationRequested();
            return Json.Encode(result);
        }

        private static void CheckLocalFile(string path, bool allowMissing)
        {
            if (String.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[A-Za-z]:\\") || path.IndexOf(':', 2) >= 0 ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
                throw new IOException("로컬 드라이브의 파일만 확인할 수 있습니다.");
            try {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("연결된 경로나 폴더는 확인할 수 없습니다.");
            } catch (FileNotFoundException) { if (!allowMissing) throw; }
            catch (DirectoryNotFoundException) { if (!allowMissing) throw; }
        }

        private static string Clip(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return value.Length <= 240 ? value : value.Substring(0, Char.IsHighSurrogate(value[239]) ? 239 : 240) + "…";
        }

        private static bool Matches(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static object Query(string section, string query, int offset, CancellationToken cancel)
        {
            switch (section) {
                case "com": return Com(query, offset, cancel);
                case "events_application": case "events_system":
                    return Events(section, query, offset, cancel);
                case "modules": return Modules(query, offset, cancel);
                case "connections": return Connections(query, offset, cancel);
                default: throw new ArgumentException("com, events_application, events_system, modules, connections 중 하나를 선택하세요.");
            }
        }

        private static object Modules(string query, int offset, CancellationToken cancel)
        {
            int pid;
            if (!Int32.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0)
                throw new ArgumentException("조회할 프로세스의 PID를 숫자로 입력하세요.");
            var entries = new List<object>();
            bool limited = false;
            try {
                using (var process = Process.GetProcessById(pid)) {
                    var modules = process.Modules;
                    try {
                        for (int i = offset; i < modules.Count; i++) {
                            cancel.ThrowIfCancellationRequested();
                            if (entries.Count == PageSize) { limited = true; break; }
                            var m = modules[i];
                            entries.Add(new { name = Clip(m.ModuleName), path = Clip(m.FileName), bytes = m.ModuleMemorySize });
                        }
                    } finally { foreach (ProcessModule module in modules) module.Dispose(); }
                }
            } catch (Win32Exception e) {
                throw new IOException("모듈 목록을 확인하지 못했습니다. 권한이 부족하거나 32비트 마루에서 64비트 프로세스를 조회할 수 없습니다. Windows " +
                    e.NativeErrorCode, e);
            }
            return new { section = "modules", pid, entries, next = limited ? offset + entries.Count : -1 };
        }

        private static object Connections(string query, int offset, CancellationToken cancel)
        {
            const int maximum = 16384;
            var rows = new List<string>();
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var item in ip.GetActiveTcpConnections()) {
                cancel.ThrowIfCancellationRequested();
                if (rows.Count == maximum) break;
                rows.Add("TCP " + item.LocalEndPoint + " -> " + item.RemoteEndPoint + " " + item.State);
            }
            cancel.ThrowIfCancellationRequested();
            foreach (var endpoint in ip.GetActiveTcpListeners()) {
                if (rows.Count == maximum) break;
                rows.Add("TCP " + endpoint + " Listen");
            }
            cancel.ThrowIfCancellationRequested();
            foreach (var endpoint in ip.GetActiveUdpListeners()) {
                if (rows.Count == maximum) break;
                rows.Add("UDP " + endpoint + " Bound");
            }
            var entries = rows.Where(row => Matches(row, query)).OrderBy(row => row, StringComparer.OrdinalIgnoreCase)
                .Skip(offset).Take(PageSize + 1).ToList();
            return new { section = "connections", entries = entries.Take(PageSize).ToArray(), limited = rows.Count == maximum,
                next = entries.Count > PageSize ? offset + PageSize : -1 };
        }

        // Do not render publisher messages or return arbitrary event strings (command lines, credentials).
        private static string EventFile(IList<EventProperty> properties, int index)
        {
            var value = index < properties.Count ? properties[index].Value as string : null;
            return value != null && Regex.IsMatch(value, @"\A[\w. -]{1,120}\.(exe|dll|ocx)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? value : "";
        }

        private static object Events(string section, string query, int offset, CancellationToken cancel)
        {
            string channel = section == "events_application" ? "Application" : "System";
            var filter = new EventLogQuery(channel, PathType.LogName,
                "*[System[TimeCreated[timediff(@SystemTime) <= 604800000]]]") { ReverseDirection = true };
            var entries = new List<object>();
            int scanned = 0, matched = 0, next = -1;
            var timer = Stopwatch.StartNew();
            bool limited = true;
            using (var reader = new EventLogReader(filter) { BatchSize = 16 }) {
                while (scanned < 512 && timer.ElapsedMilliseconds < 2000) {
                    cancel.ThrowIfCancellationRequested();
                    using (var record = reader.ReadEvent(TimeSpan.FromMilliseconds(250))) {
                        if (record == null) { limited = false; break; }
                        scanned++;
                        string source = record.ProviderName;
                        int id = record.Id;
                        string app = "", module = "", code = "";
                        if (channel == "Application" && ((source == "Application Error" && id == 1000) ||
                            (source == "Application Hang" && id == 1002))) {
                            var values = record.Properties;
                            app = EventFile(values, 0);
                            if (id == 1000 && values.Count >= 7) {
                                module = EventFile(values, 3);
                                string value = Convert.ToString(values[6].Value, CultureInfo.InvariantCulture);
                                if (Regex.IsMatch(value, @"\A(?:0x)?[0-9a-fA-F]{8}\z")) code = value;
                            }
                        }
                        if (query.Length > 0 && id.ToString(CultureInfo.InvariantCulture) != query &&
                            !Matches(source, query) && !Matches(app, query) && !Matches(module, query)) continue;
                        if (matched++ < offset) continue;
                        if (entries.Count == PageSize) { next = offset + entries.Count; limited = false; break; }
                        var time = record.TimeCreated;
                        entries.Add(new { timeUtc = time.HasValue ? time.Value.ToUniversalTime().ToString("o") : "",
                            provider = Clip(source), id, level = record.Level, recordId = record.RecordId, app, module, code });
                    }
                }
            }
            return new { section, days = 7, scanned, entries, next, limited };
        }

        // Read the merged HKCR views without COM activation, command-line expansion or probing server paths.
        private static string DefaultString(RegistryKey parent, string sub)
        {
            using (var key = parent.OpenSubKey(sub, false)) {
                if (key == null) return "";
                var buffer = new byte[4096];
                int type, length = buffer.Length;
                int error = RegQueryValueEx(key.Handle, "", IntPtr.Zero, out type, buffer, ref length);
                if (error == 2) return "";
                if (error != 0) throw new Win32Exception(error);
                return type == 1 || type == 2 ? Encoding.Unicode.GetString(buffer, 0, length).TrimEnd('\0') : "";
            }
        }

        private static string Server(RegistryKey key, string sub, string extension)
        {
            string value = DefaultString(key, sub).Trim();
            if (value.Length == 0) return "";
            // Report just the executable or library, without server arguments.
            var match = Regex.Match(value, "^\"?([^\"\\r\\n\\x00]+?\\." + extension + ")(?:\"|\\s|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return match.Success ? Clip(match.Groups[1].Value) : "(등록됨, 경로 해석 불가)";
        }

        private static object Com(string query, int offset, CancellationToken cancel)
        {
            Guid id;
            bool byId = Guid.TryParseExact(query, "B", out id) || Guid.TryParseExact(query, "D", out id);
            if (!byId && !Regex.IsMatch(query, @"\A[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)*\z"))
                throw new ArgumentException("CLSID 또는 ProgID를 정확히 지정하세요.");
            var entries = new List<object>();
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 }) {
                if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
                cancel.ThrowIfCancellationRequested();
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view)) {
                    if (!byId && !Guid.TryParse(DefaultString(root, query + @"\CLSID"), out id)) {
                        entries.Add(new { view = view.ToString(), registered = false, clsid = "" });
                        continue;
                    }
                    string clsid = id.ToString("B");
                    using (var key = root.OpenSubKey(@"CLSID\" + clsid, false)) {
                        entries.Add(new { view = view.ToString(), registered = key != null, clsid,
                            progId = key == null ? "" : Clip(DefaultString(key, "ProgID")),
                            inprocServer = key == null ? "" : Server(key, "InprocServer32", "(?:dll|ocx|ax)"),
                            localServer = key == null ? "" : Server(key, "LocalServer32", "exe") });
                    }
                }
            }
            return new { section = "com", entries = entries.Skip(offset).ToArray(), next = -1 };
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RestartProcess
        {
            public uint Pid;
            public System.Runtime.InteropServices.ComTypes.FILETIME Started;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
            public uint Type, Status, Session;
            public int Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int RmStartSession(out uint handle, uint flags, StringBuilder key);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int RmRegisterResources(uint handle, uint count, string[] files, uint apps,
            IntPtr processes, uint services, IntPtr serviceNames);
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int RmGetList(uint handle, out uint needed, ref uint count, [Out] RestartProcess[] list, out uint reasons);
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int RmEndSession(uint handle);

        private static object Locks(string path, CancellationToken cancel)
        {
            uint handle;
            int error = RmStartSession(out handle, 0, new StringBuilder(33));
            if (error != 0) throw new Win32Exception(error);
            try {
                cancel.ThrowIfCancellationRequested();
                error = RmRegisterResources(handle, 1, new[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero);
                if (error != 0) throw new Win32Exception(error);
                uint needed, count = 128, reasons;
                var list = new RestartProcess[count];
                cancel.ThrowIfCancellationRequested();
                error = RmGetList(handle, out needed, ref count, list, out reasons);
                if (error != 0 && error != 234) throw new Win32Exception(error);
                var entries = list.Take(error == 0 ? Math.Min((int)count, 48) : 0)
                    .Select(p => new { pid = p.Pid, app = Clip(p.App), service = Clip(p.Service) }).ToArray();
                return new { entries, total = error == 0 ? count : needed, limited = error == 234 || count > entries.Length,
                    note = "Restart Manager에 표시된 사용 프로세스입니다. 목록이 비어 있어도 다른 파일 잠금이 있을 수 있습니다." };
            } finally { RmEndSession(handle); }
        }
    }
}
