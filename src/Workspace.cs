using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal sealed class Review
    {
        internal string Title, Path, Before, After, Reason;
        internal bool IsCommand;
    }

    internal sealed class FileChangeEvidence
    {
        public string Path { get; set; }
        public string BeforeHash { get; set; }
        public string AfterHash { get; set; }
        public string Backup { get; set; }
        public bool Workbook { get; set; }
        public List<FileChangeEvidence> Files { get; set; }
    }

    internal sealed class TextFile
    {
        private const int Limit = 2 * 1024 * 1024;
        internal byte[] Original;
        internal Encoding Encoding;
        internal string Content;
        internal static TextFile Load(string path, bool reading = false)
        {
            byte[] bytes;
            using (var input = File.Open(path, FileMode.Open, FileAccess.Read, reading ? FileShare.ReadWrite | FileShare.Delete : FileShare.Read)) {
                long length = input.Length;
                if (length > Limit) throw new InvalidDataException("2 MB를 넘는 파일입니다. 텍스트 로그는 read_log로 끝부분부터 확인하세요.");
                using (var reader = new BinaryReader(input)) bytes = reader.ReadBytes((int)length);
            }
            Encoding encoding = new UTF8Encoding(false, true);
            int skip = 0;
            foreach (Encoding candidate in new Encoding[] { new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
                    new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) }) {
                byte[] mark = candidate.GetPreamble();
                if (bytes.Take(mark.Length).SequenceEqual(mark)) { encoding = candidate; skip = mark.Length; break; }
            }
            string content;
            try { content = encoding.GetString(bytes, skip, bytes.Length - skip); }
            catch (DecoderFallbackException) {
                if (skip != 0) throw new InvalidDataException("파일의 문자 인코딩이 손상되었습니다.");
                encoding = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                try { content = encoding.GetString(bytes); }
                catch (DecoderFallbackException) { throw new InvalidDataException("지원하지 않는 텍스트 인코딩입니다."); }
            }
            if (content.IndexOf('\0') >= 0 || !encoding.GetBytes(content).SequenceEqual(bytes.Skip(skip)))
                throw new InvalidDataException("바이너리이거나 원래 인코딩을 보존할 수 없는 파일입니다.");
            return new TextFile { Original = bytes, Encoding = encoding, Content = content };
        }

        internal string WithLineEndings(string value)
        {
            string newline = Content.Contains("\r\n") ? "\r\n" : Content.Contains("\n") ? "\n" : Content.Contains("\r") ? "\r" : "\r\n";
            return value.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", newline);
        }
    }

    internal sealed partial class Workspace
    {
        internal readonly string Root;
        private readonly HashSet<string> launchTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal void SetDocuments(IEnumerable<string> paths)
        {
            documents.Clear();
            if (paths != null) foreach (string path in paths) documents.Add(Path.GetFullPath(path));
        }

        internal static string CheckDocument(string file)
        {
            if (!OfficeTools.IsDocument(file) || !Regex.IsMatch(file, @"^(?:[A-Za-z]:[\\/]|\\\\[^.?\s\\/][^\\/:]*\\[^\\/:]+\\)") ||
                file.IndexOf(':', 2) >= 0 || file.IndexOf('\0') >= 0)
                throw new IOException("실제 Office 문서 파일을 선택하세요.");
            string full = Path.GetFullPath(file);
            CheckRoot(Path.GetDirectoryName(full));
            CheckLink(full);
            if (!File.Exists(full)) throw new FileNotFoundException("문서를 찾을 수 없습니다.");
            return full;
        }

        internal string DocumentPath(string path)
        {
            if (!Path.IsPathRooted(path)) return SavedFile(path);
            if (!documents.Contains(Path.GetFullPath(path))) throw new IOException("이번 요청에서 + 버튼으로 지정한 문서만 열 수 있습니다.");
            return CheckDocument(path);
        }
        private readonly string backups;
        private readonly Func<Review, bool> approve;
        private readonly Action<string> report;
        internal ShellHealth.Runner PowerShellRunner = Shell.Run;
        internal Func<CancellationToken, Task> BeforeLaunchReview;
        internal Action<string> TerminalOutput { get; set; }
        internal bool ReviewTool(Review review) { return approve(review); }
        internal string InspectionPath(string path) { return ToolPath("file_info", path); }
        private const int Chunk = 24000;

        internal Workspace(string root, string backups, Func<Review, bool> approve, Action<string> report)
        {
            Root = Path.GetFullPath(root);
            CheckRoot(Root);
            this.backups = backups;
            this.approve = approve;
            this.report = report;
        }

        internal static void CheckRoot(string path)
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("작업 폴더가 없습니다.");
            for (DirectoryInfo dir = new DirectoryInfo(path); dir != null; dir = dir.Parent) CheckLink(dir.FullName);
        }

        private static void CheckLink(string path)
        {
            FileAttributes flags;
            try { flags = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((flags & FileAttributes.ReparsePoint) != 0) throw new IOException("연결된 경로는 열 수 없습니다. 실제 폴더를 선택하세요.");
        }

        internal string Reference(string file)
        {
            string prefix = Root.TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(file);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("작업 폴더 안의 파일을 선택하세요.");
            string relative = full.Substring(prefix.Length);
            if (!File.Exists(Resolve(relative))) throw new IOException("파일을 찾을 수 없습니다.");
            return "@\"" + relative.Replace('\\', '/') + "\"";
        }

        internal static bool ProgramFile(string path)
        {
            string extension = Path.GetExtension(path);
            return String.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase);
        }

        internal static string CheckProgram(string file)
        {
            if (!ProgramFile(file) || !Regex.IsMatch(file, @"^[A-Za-z]:[\\/]") || file.IndexOf(':', 2) >= 0)
                throw new IOException("로컬 드라이브의 .exe 또는 .lnk를 선택하세요.");
            string full = Path.GetFullPath(file);
            if (new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network)
                throw new IOException("네트워크 드라이브의 프로그램은 진단 대상에 추가할 수 없습니다.");
            CheckRoot(Path.GetDirectoryName(full));
            CheckLink(full);
            if (!File.Exists(full)) throw new FileNotFoundException("진단할 파일을 찾을 수 없습니다.");
            return full;
        }

        internal void SetLaunchTargets(IEnumerable<string> paths)
        {
            launchTargets.Clear();
            if (paths != null) foreach (string path in paths) launchTargets.Add(path);
        }

        private string ToolPath(string name, string path)
        {
            if ((name == "diagnose_launch" || name == "verify_launch" || name == "file_info") && Path.IsPathRooted(path)) {
                string full = Path.GetFullPath(path);
                if (!launchTargets.Contains(full)) throw new IOException("작업 폴더 밖의 프로그램은 사용자가 + 버튼으로 지정한 파일만 진단할 수 있습니다.");
                return CheckProgram(full);
            }
            return Resolve(path);
        }

        internal string SavedFile(string relative)
        {
            string path = Resolve(relative);
            if (!File.Exists(path)) throw new IOException("이 파일을 현재 작업 폴더에서 찾을 수 없습니다.");
            return path;
        }

        internal string Resolve(string relative)
        {
            if (Path.IsPathRooted(relative)) throw new IOException("작업 폴더 기준 상대 경로를 사용하세요.");
            string path = Root;
            CheckRoot(path);
            foreach (string part in relative.Replace('/', '\\').Split('\\')) {
                if (part == "." || part == "") continue;
                if (part == ".." || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)
                    || part.IndexOfAny(Path.GetInvalidFileNameChars()) != -1
                    || Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|$)", RegexOptions.IgnoreCase))
                    throw new IOException("허용되지 않는 경로입니다.");
                path = Path.Combine(path, part);
                CheckLink(path);
            }
            return path;
        }

        private static int Offset(Obj args)
        {
            long n = args.Number("offset", 0);
            if (n < 0 || n > Int32.MaxValue) throw new ArgumentException("offset 범위가 잘못되었습니다.");
            return (int)n;
        }

        internal async Task<string> Run(string name, Obj args, CancellationToken cancel, bool fullAccess = false,
            Action<FileChangeEvidence> prepared = null, FileChangeEvidence undo = null, Action beforeEffect = null)
        {
            cancel.ThrowIfCancellationRequested();
            Func<Review, bool> review = approve;
            if (beforeEffect != null) review = r => {
                beforeEffect();
                bool accepted = approve(r);
                beforeEffect();
                return accepted;
            };
            if (ShellRoutes.IsShell(name)) {
                string command = args.Require("command");
                if (name == "cmd") CmdShell.Validate(Root, command);
                else if (command.IndexOf('\0') >= 0 || command.Length > 10000) throw new ArgumentException("명령 길이 또는 문자를 확인하세요.");
                if (!review(new Review { Title = name == "cmd" ? "CMD 실행" : "PowerShell 실행",
                    Path = Root, After = command, Reason = args.Text("reason"), IsCommand = true })) return Declined;
                // Keep process creation off the UI thread even if Windows is slow to start a shell.
                // The runner rechecks Stop and steering immediately before Process.Start.
                using (WindowsChangeGuard.Enter(command)) {
                    var output = TerminalOutput;
                    if (output != null && (name == "cmd" || PowerShellRunner == (ShellHealth.Runner)Shell.Run))
                        return await Task.Run(() => name == "cmd"
                            ? CmdShell.RunStreaming(Root, command, cancel, fullAccess, beforeEffect, output)
                            : Shell.RunStreaming(Root, command, cancel, fullAccess, beforeEffect, output), cancel);
                    ShellHealth.Runner run = name == "cmd" ? (ShellHealth.Runner)CmdShell.Run : PowerShellRunner;
                    return await Task.Run(() => run(Root, command, cancel, fullAccess, beforeEffect), cancel);
                }
            }
            if (name == "pc_inspect") return await Task.Run(() => PcInspection.Read(args, cancel), cancel);
            if (AdvancedInspection.IsTool(name)) return await Task.Run(() => {
                string target = name == "pe_imports" || name == "file_locks" ? InspectionPath(args.Require("path")) :
                    name == "config_compare" && args.Text("section") == "file" ? Resolve(args.Require("query")) : null;
                return AdvancedInspection.Read(name, args, target, cancel);
            }, cancel);
            if (name == "create" || name == "replace" || name == "rollback_file" || name == "patch_files" || name == "rollback_patch")
                return await EditFiles(name, args, undo, prepared, cancel, review, beforeEffect);
            string relative = args.Require("path");
            string path = ToolPath(name, relative);
            switch (name) {
                case "file_info":
                    return await Task.Run(() => PcInspection.FileInfoFor(path), cancel);
                case "read_log":
                    return await Task.Run(() => PcInspection.LogPage(path, args.Number("before", -1)), cancel);
                case "diagnose_launch":
                    return await LaunchDiagnostics.Inspect(path, cancel);
                case "verify_launch":
                    int seconds = LaunchDiagnostics.ObservationSeconds(args);
                    var target = await Task.Run(() => LaunchDiagnostics.Prepare(path), cancel);
                    if (BeforeLaunchReview != null) await BeforeLaunchReview(cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (!review(new Review { Title = "프로그램 실행 확인", Path = path, After = target.ReviewText + "\r\n관찰 시간  " + seconds + "초",
                            Reason = args.Text("reason"), IsCommand = true })) return Declined;
                    cancel.ThrowIfCancellationRequested();
                    ToolPath(name, relative);
                    return await LaunchDiagnostics.Verify(target, cancel, beforeEffect, seconds);
                case "list":
                    int skip = Offset(args);
                    var names = Directory.EnumerateFileSystemEntries(path).Skip(skip).Take(201)
                        .Select(p => Path.GetFileName(p) + (Directory.Exists(p) ? "/" : "")).ToList();
                    return Json.Encode(new { entries = names.Take(200).ToArray(), next = names.Count > 200 ? skip + 200 : -1 });
                case "read":
                    return Read(path, Offset(args));
                case "search":
                    return await Task.Run(() => Search(path, args.Require("text"), cancel), cancel);
                default: throw new ArgumentException("알 수 없는 도구입니다.");
            }
        }

        private const string Declined = "사용자가 거절했습니다. 같은 작업을 다시 시도하거나 다른 방법으로 실행하지 마세요.";

        private string Read(string path, int offset)
        {
            TextFile file = TextFile.Load(path, true);
            if (offset > file.Content.Length) throw new ArgumentOutOfRangeException("offset");
            lock (readHashes) readHashes[path] = Hash(file.Original);
            int end = Math.Min(offset + Chunk, file.Content.Length);
            if (end < file.Content.Length && Char.IsHighSurrogate(file.Content[end - 1])) end--;
            return Json.Encode(new { encoding = file.Encoding.WebName, text = file.Content.Substring(offset, end - offset),
                next = end < file.Content.Length ? end : -1 });
        }

        private string Search(string directory, string needle, CancellationToken cancel)
        {
            var todo = new Stack<string>();
            todo.Push(directory);
            var matches = new List<string>();
            int scanned = 0, skipped = 0, visited = 0;
            long bytes = 0;
            bool capped = false;
            while (todo.Count != 0 && !capped) {
                cancel.ThrowIfCancellationRequested();
                string current = todo.Pop();
                try {
                    CheckLink(current);
                    foreach (string path in Directory.EnumerateFileSystemEntries(current)) {
                        cancel.ThrowIfCancellationRequested();
                        if (++visited > 3000 || bytes > 32 * 1024 * 1024 || matches.Count >= 60) { capped = true; break; }
                        try {
                            CheckLink(path);
                            if (Directory.Exists(path)) {
                                string name = Path.GetFileName(path).ToLowerInvariant();
                                if (name == ".git" || name == "node_modules" || name == ".vs") { skipped++; continue; }
                                todo.Push(path);
                                continue;
                            }
                            long size = new FileInfo(path).Length;
                            if (size > 2 * 1024 * 1024) { skipped++; continue; }
                            bytes += size;
                            string content = TextFile.Load(path, true).Content;
                            scanned++;
                            using (var reader = new StringReader(content)) {
                                int number = 0;
                                string line;
                                while ((line = reader.ReadLine()) != null && matches.Count < 60) {
                                    number++;
                                    int pos = line.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                                    if (pos < 0) continue;
                                    int start = Math.Max(0, pos - 80);
                                    matches.Add(path.Substring(Root.Length).TrimStart('\\') + ":" + number + " " +
                                        line.Substring(start, Math.Min(240, line.Length - start)));
                                }
                            }
                        } catch (InvalidDataException) { skipped++; }
                        catch (IOException) { skipped++; }
                        catch (UnauthorizedAccessException) { skipped++; }
                    }
                } catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }
            return Json.Encode(new { matches, scanned, skipped, truncated = capped || matches.Count >= 60 });
        }

        private static string Hash(byte[] bytes)
        {
            if (bytes == null) return "-";
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static string Hash(Stream stream)
        {
            if (stream.Length > 2 * 1024 * 1024) throw new IOException("파일이 2 MB를 초과해 변경 상태를 확인할 수 없습니다.");
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal string CurrentHash(string relative)
        {
            string path = Resolve(relative);
            try { using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) return Hash(file); }
            catch (FileNotFoundException) { return "-"; }
            catch (DirectoryNotFoundException) { return "-"; }
        }

        private string SaveBackup(string path, byte[] bytes)
        {
            if (String.IsNullOrEmpty(backups)) throw new IOException("수정 전 원본을 보관할 백업 폴더가 없습니다.");
            Directory.CreateDirectory(backups);
            CheckRoot(backups);
            string prefix = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-";
            string name = Path.GetFileName(path);
            int available = 254 - backups.Length - prefix.Length;
            if (available < 2) throw new IOException("백업 폴더 경로가 너무 깁니다.");
            if (name.Length > available) name = name.Substring(0, Char.IsHighSurrogate(name[available - 1]) ? available - 1 : available);
            string backup = Path.Combine(backups, prefix + name + ".bak");
            using (var copy = File.Open(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                copy.Write(bytes, 0, bytes.Length);
                copy.Flush(true);
            }
            return backup;
        }

    }
}
