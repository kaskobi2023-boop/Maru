using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Maru
{
    internal static partial class PatchTools
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Sequence
        {
            internal string Data;
            internal uint Type, Order, Status;
        }
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDeterminePatchSequence(string product, string user, int context,
            uint count, [In, Out] Sequence[] sequence);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiOpenDatabase(string database, IntPtr persistence, out uint handle);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);
        [DllImport("msi.dll")]
        private static extern uint MsiViewExecute(uint view, uint record);
        [DllImport("msi.dll")]
        private static extern uint MsiViewFetch(uint view, out uint record);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);

        private static string PatchCode(string path)
        {
            string revision = SummaryValue(path, 9);
            Guid id;
            return revision.Length >= 38 && Guid.TryParseExact(revision.Substring(0, 38), "B", out id) ?
                id.ToString("B").ToUpperInvariant() : "";
        }

        private static bool Removable(string path)
        {
            uint database, view, record;
            // MSIDBOPEN_PATCHFILE | MSIDBOPEN_READONLY
            if (MsiOpenDatabase(path, new IntPtr(32), out database) != 0) return false;
            try {
                if (MsiDatabaseOpenView(database, "SELECT `Value` FROM `MsiPatchMetadata` WHERE " +
                    "`Property` = 'AllowRemoval' AND `Value` = '1' AND `Company` IS NULL", out view) != 0)
                    return false;
                try {
                    if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out record) != 0) return false;
                    MsiCloseHandle(record);
                    return true;
                } finally { MsiCloseHandle(view); }
            } finally { MsiCloseHandle(database); }
        }

        private static bool Applicable(string path, Verification check)
        {
            string id = check.target.productCode;
            if (check.target.version != ProductValue(id, "VersionString") ||
                check.target.language != ProductValue(id, "Language") || !Removable(path)) return false;
            uint size = 32;
            // Only ERROR_UNKNOWN_PATCH permits a new installation. Errors are not evidence of absence.
            if (MsiGetPatchInfoEx(check.patchCode, id, null, Machine, "State", new StringBuilder((int)size), ref size) != 1647)
                return false;
            var sequence = new[] { new Sequence { Data = path, Order = UInt32.MaxValue, Status = UInt32.MaxValue } };
            return MsiDeterminePatchSequence(id, null, Machine, 1, sequence) == 0 &&
                sequence[0].Order == 0 && sequence[0].Status == 0;
        }

        internal static bool Prerequisites(string required, string[] applied)
        {
            if (required == "none") return true;
            var installed = applied.SelectMany(ExtractKb).ToArray();
            return required.Split(',').Select(s => s.Trim().ToUpperInvariant()).All(k => installed.Contains(k));
        }

        private static string Folder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal", "PatchReceipts");
        }

        // Immutable start record plus a separate result. Missing or partial records never authorize a retry.
        private static void Reserve(string file, string json)
        {
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static string Status(string path, CancellationToken cancel)
        {
            string hash;
            using (var stream = File.OpenRead(path)) hash = Digest(stream, cancel);
            string marker = Path.Combine(Folder(), hash);
            if (!File.Exists(marker)) return Json.Encode(new { state = "no_record", sha256 = hash,
                note = "이 파일 해시로 시작한 자동 설치 기록이 없습니다. 설치 여부는 별도 확인하세요." });
            Workspace.CheckRoot(Folder());
            var item = Json.Parse(File.ReadAllText(marker));
            Guid product, patch;
            if (!Guid.TryParseExact(item.Text("product"), "B", out product) || !Guid.TryParseExact(item.Text("patch"), "B", out patch))
                throw new InvalidDataException("설치 기록을 확인할 수 없습니다. 재실행하지 마세요.");
            string id = product.ToString("B").ToUpperInvariant(), code = patch.ToString("B").ToUpperInvariant();
            return Json.Encode(new { sha256 = hash, product = id, patch = code, before = item.Text("before"),
                current = ProductValue(id, "VersionString"), patchState = PatchValue(code, id, "State"),
                result = File.Exists(marker + ".result") ? Json.Parse(File.ReadAllText(marker + ".result")) : null,
                note = "패치 상태 1은 현재 적용, 공란은 미확인입니다. 결과 누락 시 재실행하지 말고 설치 상태와 원래 증상을 재확인하세요." });
        }

        internal static string Outcome(int? exit, string before, string after, string patchState, string log)
        {
            bool reboot = exit == 3010 || exit == 1641;
            string state = exit == null ? "unknown" : reboot ? "reboot_required" : exit != 0 ? "failed" :
                patchState == "1" ? "completed" : "unconfirmed";
            return Json.Encode(new { state, exit_code = exit, before, after, versionChanged = after == "" ? (bool?)null : before != after,
                patchState, rebootRequired = reboot ? (bool?)true : exit == 0 ? (bool?)false : null, log,
                symptom = "미검증 · 최초 증상을 같은 조건에서 재시험해야 합니다. 자동 재실행·재부팅 금지" });
        }

        private static string LogSummary(string path)
        {
            try {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                    if (stream.Length > 32768) stream.Position = stream.Length - 32768;
                    using (var reader = new StreamReader(stream, Encoding.Default, true)) {
                        string text = reader.ReadToEnd().Replace("\0", "");
                        var results = Regex.Matches(text, @"(?i)Return value [0-9]+|MainEngineThread is returning [0-9]+|Error [0-9]{3,5}");
                        return results.Count == 0 ? "로그 끝 32KiB에서 결과 코드 미확인" :
                            String.Join(", ", results.Cast<Match>().Select(m => m.Value).Distinct().Take(8));
                    }
                }
            } catch (IOException) { return "로그 읽기 실패"; }
            catch (UnauthorizedAccessException) { return "로그 접근 실패"; }
        }

        internal static string InstallOnce(string marker, string product, string patch, string previous,
            Func<int?> launch, Func<string> version, Func<string> patchState)
        {
            if (File.Exists(marker) || File.Exists(marker + ".log") || File.Exists(marker + ".result"))
                return Json.Encode(new { state = "blocked", executed = false, note = "기존 설치 기록이 있습니다. patch_status로 조회하세요." });
            Reserve(marker, Json.Encode(new { product, patch, before = previous }));
            int? exit = launch();
            string result = Outcome(exit, previous, version(), patchState(), LogSummary(marker + ".log"));
            Reserve(marker + ".result", result);
            return result;
        }

        private static string Install(Workspace work, string relative, Verification check, string prerequisites,
            CancellationToken cancel, Action before)
        {
            string path = work.Resolve(relative);
            if (!Regex.IsMatch(path, @"^[a-zA-Z]:\\") || path.Contains(";") ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed)
                throw new IOException("설치 파일은 로컬 고정 디스크의 세미콜론 없는 경로에 있어야 합니다.");
            // Prevent the verified file or any parent directory from being renamed before msiexec opens it.
            var locks = new List<SafeFileHandle>();
            try {
                for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)); dir.Parent != null; dir = dir.Parent) {
                    var handle = CreateFile(dir.FullName, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
                    locks.Add(handle);
                    if (handle.IsInvalid) throw new IOException("설치 경로 잠금 실패");
                }
                using (WindowsChangeGuard.Enter("msiexec.exe"))
                using (var file = File.OpenRead(work.Resolve(relative))) {
                    string publisher;
                    if (Digest(file, cancel) != check.sha256 || WebTools.VerifySignature(path, out publisher) != 0 ||
                        publisher != check.publisher || !Applicable(path, check))
                        throw new IOException("파일, 서명 또는 적용 조건이 바뀌어 실행하지 않았습니다.");
                    var latest = new ApplicationInfo { productCode = check.target.productCode };
                    ReadMsi(latest, cancel);
                    if (!latest.updatesComplete || latest.bits != check.target.bits || latest.version != check.target.version ||
                        latest.language != check.target.language || !Prerequisites(prerequisites, latest.updates) ||
                        !latest.updates.SequenceEqual(check.target.updates))
                        throw new IOException("설치 대상 또는 선행 패치가 변경되었습니다. 다시 확인하세요.");
                    cancel.ThrowIfCancellationRequested();
                    if (before != null) before();
                    string dirPath = Folder();
                    Directory.CreateDirectory(dirPath);
                    Workspace.CheckRoot(dirPath);
                    string marker = Path.Combine(dirPath, check.sha256), log = marker + ".log";
                    string product = check.target.productCode, patch = check.patchCode;
                    var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                        "/i " + product + " PATCH=\"" + path + "\" REINSTALL=ALL REINSTALLMODE=omus /qn /norestart " +
                        "MSIRESTARTMANAGERCONTROL=Disable /L* \"" + log + "\"") {
                        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
                    };
                    if (before != null) before();
                    cancel.ThrowIfCancellationRequested();
                    return InstallOnce(marker, product, patch, check.target.version, () => {
                        using (var process = Process.Start(start)) {
                            var elapsed = Stopwatch.StartNew();
                            while (!process.WaitForExit(250) && !cancel.IsCancellationRequested && elapsed.Elapsed.TotalMinutes < 60) {
                                // After launch, steering stops observation. A pre-launch exception would
                                // incorrectly mark this installation as skipped.
                                try { if (before != null) before(); }
                                catch (Exception) { break; }
                            }
                            return process.HasExited ? (int?)process.ExitCode : null;
                        }
                    }, () => ProductValue(product, "VersionString"), () => PatchValue(patch, product, "State"));
                }
            } finally { foreach (var handle in locks) handle.Dispose(); }
        }
    }
}
