using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class LaunchDiagnostics
    {
        internal sealed class Target
        {
            internal string Entry, Executable, Arguments = "", Directory, LinkHash;
            internal bool IsLink;
            internal readonly List<string> Issues = new List<string>();

            internal string ReviewText {
                get { return Entry + "\r\n실행 파일  " + Executable + "\r\n작업 폴더  " + Directory +
                    (String.IsNullOrEmpty(Arguments) ? "" : "\r\n인수  " + Arguments); }
            }
        }

        // Read a shell link as stored. Calling Resolve would search for a moved executable
        // and could change the shortcut that the user asked us to diagnose.
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity, IntPtr findData, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int capacity);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int capacity);
        }

        private static string LocalPath(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new InvalidDataException("실행 대상 경로가 비어 있습니다.");
            path = Environment.ExpandEnvironmentVariables(path);
            if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") || path.IndexOf(':', 2) >= 0)
                throw new InvalidDataException("이 도구는 로컬 드라이브의 실행 파일과 바로가기를 확인합니다.");
            string full = Path.GetFullPath(path);
            if (new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network)
                throw new InvalidDataException("네트워크 드라이브의 프로그램은 이 진단 도구에서 지원하지 않습니다.");
            return full;
        }

        private static string LinkHash(Stream file)
        {
            if (file.Length > 1024 * 1024) throw new InvalidDataException("바로가기 파일이 1 MB를 초과합니다.");
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(file));
        }

        internal static Target Prepare(string path)
        {
            var target = new Target { Entry = LocalPath(path) };
            string extension = Path.GetExtension(target.Entry);
            target.IsLink = String.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase);
            if (!target.IsLink && !String.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("실행할 .exe 또는 .lnk 파일을 지정하세요.");
            if (target.IsLink) {
                if (!File.Exists(target.Entry)) {
                    target.Issues.Add("바로가기 파일을 찾을 수 없습니다.");
                    return target;
                }
                using (var file = File.Open(target.Entry, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    target.LinkHash = LinkHash(file);
                    var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true));
                    try {
                        ((IPersistFile)link).Load(target.Entry, 0);
                        var value = new StringBuilder(32768);
                        link.GetPath(value, value.Capacity, IntPtr.Zero, 4);
                        target.Executable = LocalPath(value.ToString());
                        value.Length = 0;
                        link.GetWorkingDirectory(value, value.Capacity);
                        if (value.Length > 0) target.Directory = LocalPath(value.ToString());
                        value.Length = 0;
                        link.GetArguments(value, value.Capacity);
                        target.Arguments = value.ToString();
                    } finally { Marshal.FinalReleaseComObject(link); }
                }
            } else target.Executable = target.Entry;
            if (target.Directory == null) target.Directory = Path.GetDirectoryName(target.Executable);
            if (!String.Equals(Path.GetExtension(target.Executable), ".exe", StringComparison.OrdinalIgnoreCase))
                target.Issues.Add("바로가기 대상이 .exe 실행 파일이 아닙니다.");
            if (!File.Exists(target.Executable)) target.Issues.Add("실행 파일을 찾을 수 없습니다.");
            if (!Directory.Exists(target.Directory)) target.Issues.Add("작업 폴더를 찾을 수 없습니다.");
            return target;
        }

        private static string ImageMachine(string path)
        {
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new BinaryReader(file)) {
                if (file.Length < 64 || reader.ReadUInt16() != 0x5a4d) return "unknown";
                file.Position = 60;
                int offset = reader.ReadInt32();
                if (offset < 64 || offset > file.Length - 24) return "unknown";
                file.Position = offset;
                if (reader.ReadUInt32() != 0x4550) return "unknown";
                ushort machine = reader.ReadUInt16();
                if (machine == 0x14c) return "i386";
                if (machine == 0x8664) return "amd64";
                if (machine == 0xaa64) return "arm64";
                return "0x" + machine.ToString("x4");
            }
        }

        internal static Task<string> Inspect(string path, CancellationToken cancel)
        {
            return Task.Run(() => {
                cancel.ThrowIfCancellationRequested();
                Target target = Prepare(path);
                bool exists = File.Exists(target.Executable);
                string machine = null;
                if (exists) {
                    try { machine = ImageMachine(target.Executable); }
                    catch (IOException e) { target.Issues.Add(e.Message); }
                    catch (UnauthorizedAccessException e) { target.Issues.Add(e.Message); }
                    if (!Environment.Is64BitOperatingSystem && (machine == "amd64" || machine == "arm64"))
                        target.Issues.Add("32비트 Windows에서 이 64비트 실행 파일을 시작할 수 없습니다.");
                }
                return Json.Encode(new { entry = target.Entry, executable = target.Executable, workingDirectory = target.Directory,
                    executableExists = exists, workingDirectoryExists = Directory.Exists(target.Directory),
                    hasArguments = target.Arguments.Length != 0, imageMachine = machine, os64 = Environment.Is64BitOperatingSystem,
                    adjacentConfig = exists && File.Exists(target.Executable + ".config") ? target.Executable + ".config" : null,
                    issues = target.Issues, applicationLog = RelatedEvents(target.Executable, DateTime.UtcNow.AddHours(-24), cancel) });
            }, cancel);
        }

        private static object RelatedEvents(string executable, DateTime fromUtc, CancellationToken cancel,
            IEnumerable<string> children = null)
        {
            var matches = new List<Obj>();
            string error = null;
            int scanned = 0;
            bool limited = false;
            var elapsed = Stopwatch.StartNew();
            if (!String.IsNullOrEmpty(executable)) {
                string fileName = Path.GetFileName(executable);
                var nameMatch = new Regex(@"(?<![\w.\-])" + Regex.Escape(fileName) + @"(?![\w.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var childNames = new List<string>();
                if (children != null) foreach (string name in children) {
                    if (name.Length == 0 || String.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    childNames.Add(Regex.Escape(name));
                    if (childNames.Count >= 6) break;
                }
                var childMatch = childNames.Count == 0 ? null : new Regex(@"(?<![\w.\-])(?:" + String.Join("|", childNames) +
                    @")(?![\w.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                string timestamp = fromUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                string filter = "*[System[TimeCreated[@SystemTime >= '" + timestamp + "'] and " +
                    "(Provider[@Name='Application Error'] or Provider[@Name='Application Hang'] or Provider[@Name='.NET Runtime'] or Provider[@Name='SideBySide'] or Provider[@Name='Windows Error Reporting'])]]";
                try {
                    var query = new EventLogQuery("Application", PathType.LogName, filter) { ReverseDirection = true };
                    using (var reader = new EventLogReader(query) { BatchSize = 8 }) {
                        while (scanned < 64 && matches.Count < 6 && elapsed.ElapsedMilliseconds < 1600) {
                            cancel.ThrowIfCancellationRequested();
                            using (EventRecord record = reader.ReadEvent(TimeSpan.FromMilliseconds(200))) {
                                if (record == null) break;
                                scanned++;
                                bool byName = false, byPath = false;
                                string child = null;
                                var values = record.Properties;
                                foreach (var prop in values) {
                                    string value = prop.Value as string;
                                    if (String.IsNullOrEmpty(value) || value.Length > 32768) continue;
                                    if (value.IndexOf(executable, StringComparison.OrdinalIgnoreCase) >= 0) byPath = true;
                                    if (nameMatch.IsMatch(value)) byName = true;
                                    if (childMatch != null && child == null) {
                                        Match match = childMatch.Match(value);
                                        if (match.Success) child = match.Value;
                                    }
                                }
                                if (!byName && !byPath && child == null) continue;
                                var item = new Obj { { "timeUtc", record.TimeCreated.HasValue ? record.TimeCreated.Value.ToUniversalTime().ToString("o") : null },
                                    { "source", record.ProviderName }, { "id", record.Id },
                                    { "match", byPath ? "path" : byName ? "file_name" : "child_file_name" } };
                                if (!byName && !byPath) item["childName"] = child;
                                if (record.Id == 1000 && record.ProviderName == "Application Error" && values.Count > 6) {
                                    string module = values[3].Value as string;
                                    string code = Convert.ToString(values[6].Value, CultureInfo.InvariantCulture);
                                    if (module != null && Regex.IsMatch(module, @"^[\w. -]{1,120}\.(dll|exe)$", RegexOptions.IgnoreCase)) item["faultModule"] = module;
                                    if (Regex.IsMatch(code, @"^(?:0x)?[0-9A-Fa-f]{8}$")) item["exceptionCode"] = code;
                                }
                                matches.Add(item);
                            }
                        }
                        limited = scanned >= 64 || matches.Count >= 6 || elapsed.ElapsedMilliseconds >= 1600;
                    }
                } catch (EventLogException e) { error = e.Message; }
                catch (UnauthorizedAccessException e) { error = e.Message; }
                catch (System.Security.SecurityException e) { error = e.Message; }
            }
            return new { sinceUtc = fromUtc.ToString("o"), scanned, matches, limited, error };
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam,
            uint flags, uint milliseconds, out UIntPtr result);

        internal static int ObservationSeconds(Obj args)
        {
            if (!args.ContainsKey("observe_seconds")) return 5;
            object value = args.Value("observe_seconds");
            long seconds = args.Number("observe_seconds", -1);
            if (!(value is int || value is long) || seconds < 1 || seconds > 60)
                throw new ArgumentException("관찰 시간은 1~60초 사이의 정수로 지정하세요.");
            return (int)seconds;
        }

        internal static Task<string> Verify(Target target, CancellationToken cancel, Action beforeEffect = null, int seconds = 5)
        {
            if (seconds < 1 || seconds > 60) throw new ArgumentOutOfRangeException("seconds");
            return Task.Run(() => {
                cancel.ThrowIfCancellationRequested();
                var result = new Obj { { "entry", target.Entry }, { "state", "blocked" }, { "windowVisible", false },
                    { "processId", null }, { "exitCode", null }, { "responding", null } };
                if (target.Issues.Count > 0) { result["issues"] = target.Issues; return Json.Encode(result); }
                var observation = new LaunchObservation(target.Executable);
                observation.Before(cancel);
                DateTime started = DateTime.UtcNow;
                Process process = null;
                try {
                    // Keep the approved shortcut bytes stable until the shell has opened it, preserving its launch options.
                    using (var link = target.IsLink ? File.Open(target.Entry, FileMode.Open, FileAccess.Read, FileShare.Read) : null) {
                        if (link != null && LinkHash(link) != target.LinkHash) {
                            result["detail"] = "검토 후 바로가기가 변경됐습니다. 다시 진단하세요.";
                            return Json.Encode(result);
                        }
                        cancel.ThrowIfCancellationRequested();
                        if (beforeEffect != null) beforeEffect();
                        process = Process.Start(new ProcessStartInfo { FileName = target.Entry, WorkingDirectory = target.Directory, UseShellExecute = true });
                    }
                    observation.Watch(process, result, started, seconds, cancel);
                    if (cancel.IsCancellationRequested) result["state"] = "observation_stopped";
                    else if (process == null) result["state"] = "unobserved";
                    else DescribeInitialProcess(process, result);
                } catch (Win32Exception e) {
                    result["state"] = process == null ? "start_failed" : "unobserved";
                    result["win32Error"] = e.NativeErrorCode;
                    result["detail"] = e.Message;
                } catch (InvalidOperationException e) {
                    result["state"] = "unobserved";
                    result["detail"] = e.Message;
                } finally { if (process != null) process.Dispose(); }
                if (!cancel.IsCancellationRequested)
                    result["applicationLog"] = RelatedEvents(target.Executable, started, cancel, observation.ChildNames);
                return Json.Encode(result);
            }, cancel);
        }

        private static void DescribeInitialProcess(Process process, Obj result)
        {
            process.Refresh();
            if (process.HasExited) {
                result["state"] = "exited";
                result["exitCode"] = process.ExitCode;
                return;
            }
            IntPtr main = process.MainWindowHandle;
            bool visible = main != IntPtr.Zero && IsWindowVisible(main);
            result["windowVisible"] = visible;
            result["state"] = visible ? "window_observed" : "running_without_window";
            if (visible) {
                UIntPtr ignored;
                result["responding"] = SendMessageTimeout(main, 0, UIntPtr.Zero, IntPtr.Zero, 2, 400, out ignored) != IntPtr.Zero;
                string title = process.MainWindowTitle;
                result["windowTitle"] = title.Length > 80 ? title.Substring(0, Char.IsHighSurrogate(title[79]) ? 79 : 80) : title;
            }
        }
    }
}
