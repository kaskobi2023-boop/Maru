using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    // A failure at process creation is distinct from a command's nonzero exit code,
    // an approval failure or an I/O error after a command may already have run.
    internal sealed class ShellStartException : Exception
    {
        internal int NativeErrorCode { get; private set; }

        internal ShellStartException(int nativeErrorCode, string message) : base(message)
        {
            NativeErrorCode = nativeErrorCode;
        }
    }

    internal sealed class ShellStartupTimeoutException : TimeoutException
    {
        internal ShellStartupTimeoutException()
            : base("PowerShell 시작 응답이 없어 중지를 요청했습니다. 실행 결과가 불확실하므로 적용된 변경을 먼저 확인하세요.") { }
    }

    internal static class Shell
    {
        private const int OutputLimit = 22000;
        private const int StartupTimeoutMs = 20000;
        internal const string StartupMarker = "MARU_PS_READY_1";
        internal const string NoStartupMarker = "[PowerShell 시작 신호를 확인하지 못했습니다.]";
        private static readonly byte[] StartupLine = Encoding.ASCII.GetBytes(StartupMarker + "\r\n");

        internal static bool IsAdministrator {
            get {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal static string NativeSystemFolder {
            get {
                string system = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), system);
            }
        }

        internal static string PowerShellPath {
            get { return Path.Combine(NativeSystemFolder, @"WindowsPowerShell\v1.0\powershell.exe"); }
        }

        // The two pipes drain independently. Serialize callbacks and detach on return, even
        // if a foreground command left a child holding a copy of a pipe.
        private sealed class LiveOutput : IDisposable
        {
            private Action<string> send;
            internal LiveOutput(Action<string> send) { this.send = send; }
            internal void Write(string text)
            {
                lock (this) {
                    if (send == null || text.Length == 0) return;
                    try { send(text); }
                    catch (Exception) { send = null; } // A closed view must not block the child.
                }
            }
            public void Dispose() { lock (this) send = null; }
        }

        private sealed class Capture
        {
            private const int ByteLimit = OutputLimit * 4 + 4;
            private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
            private static readonly Encoding Korean = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            private readonly MemoryStream bytes = new MemoryStream();
            private bool clipped;
            private string warning = "";
            private readonly LiveOutput live;
            private readonly bool stderr;
            private bool checkMarker, checkBom = true;
            private Decoder wide;
            private int tail;

            internal Capture(LiveOutput live, bool stderr, bool checkMarker)
            {
                this.live = live;
                this.stderr = stderr;
                this.checkMarker = checkMarker;
            }

            internal bool HasData {
                get { lock (bytes) return bytes.Length != 0 || warning.Length != 0; }
            }

            internal async Task Read(StreamReader reader)
            {
                try {
                    // Native programs may write OEM bytes directly into the same pipe as the shell.
                    // Read raw bytes before StreamReader can replace undecodable characters.
                    byte[] buffer = new byte[4096 + StartupLine.Length];
                    int count;
                    while ((count = await reader.BaseStream.ReadAsync(buffer, tail, 4096).ConfigureAwait(false)) > 0) {
                        lock (bytes) {
                            int take = Math.Min(count, ByteLimit - (int)bytes.Length);
                            bytes.Write(buffer, tail, take);
                            if (take < count) clipped = true;
                        }
                        if (live != null) Emit(buffer, tail + count, false);
                    }
                    if (live != null) Emit(buffer, tail, true);
                } catch (Exception e) {
                    lock (bytes) warning = "\n[출력 읽기 중단] " + e.Message;
                    if (live != null) live.Write(warning);
                } finally { reader.Dispose(); }
            }

            // Keep only an incomplete marker, BOM or multibyte character across reads.
            // Streaming continues after the original bounded final transcript is full.
            private void Emit(byte[] data, int count, bool eof)
            {
                int start = 0;
                if (checkMarker) {
                    int i = 0;
                    while (i < count && i < StartupLine.Length && data[i] == StartupLine[i]) i++;
                    if (!eof && i == count && i < StartupLine.Length) { tail = count; return; }
                    if (i == StartupLine.Length) start = i;
                    checkMarker = false;
                }
                tail = 0;
                if (checkBom) {
                    if (start == count) return;
                    byte first = data[start];
                    if (!eof && ((first == 0xef && count - start < 3) ||
                        ((first == 0xff || first == 0xfe) && count - start < 2))) {
                        tail = count - start;
                        Buffer.BlockCopy(data, start, data, 0, tail);
                        return;
                    }
                    if (count - start >= 2 && first == 0xff && data[start + 1] == 0xfe)
                        wide = Encoding.Unicode.GetDecoder();
                    if (count - start >= 2 && first == 0xfe && data[start + 1] == 0xff)
                        wide = Encoding.BigEndianUnicode.GetDecoder();
                    if (wide != null) start += 2;
                    else if (count - start >= 3 && first == 0xef && data[start + 1] == 0xbb && data[start + 2] == 0xbf)
                        start += 3;
                    checkBom = false;
                }
                string value;
                if (wide != null) {
                    char[] chars = new char[count + 2];
                    value = new string(chars, 0, wide.GetChars(data, start, count - start, chars, 0, eof));
                } else {
                    value = DecodeLines(data, start, count, !eof, out tail);
                    if (tail > 0) Buffer.BlockCopy(data, count - tail, data, 0, tail);
                }
                if (value.Length > 0) live.Write(stderr ? "\n[표준 오류] " + value : value);
            }

            private static string Decode(byte[] data, bool partial, int start)
            {
                int count = data.Length - start;
                if (count >= 2 && data[start] == 0xff && data[start + 1] == 0xfe)
                    return Encoding.Unicode.GetString(data, start + 2, count - 2);
                if (count >= 2 && data[start] == 0xfe && data[start + 1] == 0xff)
                    return Encoding.BigEndianUnicode.GetString(data, start + 2, count - 2);
                if (count >= 3 && data[start] == 0xef && data[start + 1] == 0xbb && data[start + 2] == 0xbf)
                    start += 3;
                int ignored;
                return DecodeLines(data, start, data.Length, partial, out ignored);
            }

            private static string DecodeLines(byte[] data, int start, int count, bool partial, out int tail)
            {
                tail = 0;
                var text = new StringBuilder();
                var chars = new char[count - start];
                while (start < count && text.Length <= OutputLimit) {
                    int end = Array.IndexOf(data, (byte)10, start, count - start);
                    end = end < 0 ? count : end + 1;
                    int length = end - start;
                    bool flush = !partial || end < count || data[end - 1] == 10;
                    Encoding encoding = Utf8;
                    int n;
                    try {
                        n = encoding.GetDecoder().GetChars(data, start, length, chars, 0, flush);
                    } catch (DecoderFallbackException) {
                        try {
                            encoding = Korean;
                            n = encoding.GetDecoder().GetChars(data, start, length, chars, 0, flush);
                        } catch (DecoderFallbackException) {
                            n = Encoding.Default.GetChars(data, start, length, chars, 0);
                            flush = true;
                        }
                    }
                    text.Append(chars, 0, n);
                    if (!flush) tail = Math.Min(3, Math.Max(0, length - encoding.GetByteCount(chars, 0, n)));
                    start = end;
                }
                return text.ToString();
            }

            public override string ToString()
            {
                bool ignored;
                return GetText(false, out ignored);
            }

            internal string GetText(bool checkStartup, out bool matched)
            {
                lock (bytes) {
                    // Match once across pipe reads, before detecting a native command's BOM.
                    byte[] data = bytes.ToArray();
                    matched = checkStartup && data.Length >= StartupLine.Length;
                    for (int i = 0; matched && i < StartupLine.Length; i++)
                        matched = data[i] == StartupLine[i];
                    string text = Decode(data, clipped, matched ? StartupLine.Length : 0);
                    bool shortened = clipped || text.Length > OutputLimit;
                    if (text.Length > OutputLimit)
                        text = text.Substring(0, Char.IsHighSurrogate(text[OutputLimit - 1]) ? OutputLimit - 1 : OutputLimit);
                    return text + (shortened ? "\n[출력 일부 생략]" : "") + warning;
                }
            }
        }

        private static void Stop(Process process)
        {
            if (process.HasExited) return;
            try {
                using (var kill = Process.Start(new ProcessStartInfo {
                    FileName = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                    Arguments = "/PID " + process.Id + " /T /F",
                    UseShellExecute = false, CreateNoWindow = true
                })) kill.WaitForExit(3000);
            } catch (System.ComponentModel.Win32Exception) { }
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { if (!process.HasExited) throw; }
            catch (System.ComponentModel.Win32Exception) { if (!process.HasExited) throw; }
        }

        internal static Task<string> Run(string folder, string command, CancellationToken cancel, bool fullAccess = false, Action beforeEffect = null)
        {
            return RunStreaming(folder, command, cancel, fullAccess, beforeEffect, null);
        }

        internal static Task<string> RunStreaming(string folder, string command, CancellationToken cancel,
            bool fullAccess, Action beforeEffect, Action<string> stream)
        {
            return RunStreaming(folder, command, cancel, fullAccess, beforeEffect, stream, null);
        }

        internal static async Task<string> RunStreaming(string folder, string command, CancellationToken cancel,
            bool fullAccess, Action beforeEffect, Action<string> stream, TerminalJob job)
        {
            cancel.ThrowIfCancellationRequested();
            // Preserve the local console code page for legacy native pipelines. Only PowerShell's
            // managed writers use UTF-8. A missing console on older Windows must not prevent execution.
            string script = "$ProgressPreference = 'SilentlyContinue'\r\n$ErrorActionPreference = 'Stop'\r\n" +
                "try { $OutputEncoding = [Console]::OutputEncoding } catch { $OutputEncoding = [Text.Encoding]::Default }\r\n" +
                "try {\r\n" +
                "$maruUtf8 = New-Object System.Text.UTF8Encoding($false)\r\n" +
                "$maruOut = New-Object System.IO.StreamWriter([Console]::OpenStandardOutput(), $maruUtf8)\r\n" +
                "$maruOut.AutoFlush = $true\r\n[Console]::SetOut($maruOut)\r\n" +
                "$maruErr = New-Object System.IO.StreamWriter([Console]::OpenStandardError(), $maruUtf8)\r\n" +
                "$maruErr.AutoFlush = $true\r\n[Console]::SetError($maruErr)\r\n" +
                "} catch { $OutputEncoding = [Text.Encoding]::Default }\r\n" +
                "try { [Console]::Error.WriteLine('" + StartupMarker + "'); [Console]::Error.Flush() } catch {}\r\n" +
                "try {\r\n" + command + "\r\n$maruSucceeded = $?\r\n" +
                "if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\r\n" +
                "if (!$maruSucceeded) { exit 1 }\r\n" +
                "} catch {\r\n" +
                "if ($_.FullyQualifiedErrorId -like 'NativeCommandError*') {\r\n" +
                "[Console]::Error.WriteLine('PowerShell이 외부 명령의 오류 출력을 처리하다 중단됐습니다. 이미 적용된 변경을 확인하세요. 마루는 오류를 따로 수집하므로 2>&1을 생략할 수 있습니다.')\r\n}\r\n" +
                "[Console]::Error.WriteLine(($_ | Out-String)); exit 1 }";
            string arguments = "-NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return await RunProcess("PowerShell", PowerShellPath, arguments, folder, cancel, fullAccess, beforeEffect,
                StartupTimeoutMs, stream, job).ConfigureAwait(false);
        }

        // The caller chooses one interpreter and prepares its native command line. This shared
        // transport performs exactly one start, never a translation or a retry in the other shell.
        internal static async Task<string> RunProcess(string name, string executable, string arguments, string folder,
            CancellationToken cancel, bool fullAccess, Action beforeEffect, int startupTimeoutMs = 0,
            Action<string> stream = null, TerminalJob job = null)
        {
            cancel.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo {
                FileName = executable, WorkingDirectory = folder, Arguments = arguments,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var live = stream == null ? null : new LiveOutput(stream))
            using (var process = new Process { StartInfo = start, EnableRaisingEvents = true })
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.Exited += delegate { exited.TrySetResult(true); };
                if (beforeEffect != null) beforeEffect();
                cancel.ThrowIfCancellationRequested();
                try {
                    if (!process.Start()) throw new ShellStartException(0, name + " 프로세스를 시작하지 못했습니다.");
                } catch (System.ComponentModel.Win32Exception e) {
                    throw new ShellStartException(e.NativeErrorCode, e.Message);
                }
                if (job != null) job.Attach(process);
                process.StandardInput.Close();
                var output = new Capture(live, false, false);
                var error = new Capture(live, true, startupTimeoutMs > 0);
                Task drained = Task.WhenAll(output.Read(process.StandardOutput), error.Read(process.StandardError));
                int minutes = fullAccess ? 60 : 3;
                Task deadline = Task.Delay(TimeSpan.FromMinutes(minutes), timeout.Token);
                bool silentStartup = false;
                if (startupTimeoutMs > 0) {
                    // Only shorten the wait for a completely silent startup. Any output may be
                    // evidence that the script is already running, even on a legacy host.
                    Task startup = Task.Delay(startupTimeoutMs, timeout.Token);
                    silentStartup = await Task.WhenAny(exited.Task, deadline, startup).ConfigureAwait(false) == startup &&
                        !process.HasExited && !output.HasData && !error.HasData;
                }
                if (silentStartup || await Task.WhenAny(exited.Task, deadline).ConfigureAwait(false) != exited.Task) {
                    timeout.Cancel();
                    if (job != null) job.Dispose();
                    if (job == null || !process.WaitForExit(100))
                        await Task.Run(() => Stop(process)).ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    if (silentStartup) throw new ShellStartupTimeoutException();
                    throw new TimeoutException("명령이 " + minutes + "분을 초과했습니다. 일부 변경이 이미 적용됐을 수 있습니다.");
                }
                timeout.Cancel();
                if (job != null) job.Dispose();
                // Descendants may inherit the pipes. Do not keep the whole turn waiting for their lifetime.
                bool complete = await Task.WhenAny(drained, Task.Delay(1600, cancel)).ConfigureAwait(false) == drained;
                cancel.ThrowIfCancellationRequested();
                bool ready;
                string errors = error.GetText(startupTimeoutMs > 0, out ready);
                int code = process.ExitCode;
                if (job != null) job.ExitCode = code;
                string note = (complete ? "" : "\n[" + name + " 종료 뒤에도 출력이 열려 있어 일부만 표시합니다. 자식 프로세스가 실행 중일 수 있습니다.]") +
                    (startupTimeoutMs > 0 && !ready && code != 0 ? "\n" + NoStartupMarker : "");
                if (live != null) live.Write(note);
                return "종료 코드 " + code + "\n" + output +
                    (errors.Length > 0 ? "\n표준 오류\n" + errors : "") + note;
            }
        }
    }
}
