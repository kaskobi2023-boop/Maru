using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class CmdShell
    {
        internal static string PathName {
            get { return Path.Combine(Shell.NativeSystemFolder, "cmd.exe"); }
        }

        internal static void Validate(string folder, string command)
        {
            // cmd.exe rejects a UNC current directory and can silently use the Windows folder.
            // Never run the user's relative command against a different directory.
            if (String.IsNullOrWhiteSpace(folder) || Path.GetFullPath(folder).StartsWith(@"\\", StringComparison.Ordinal))
                throw new IOException("CMD는 네트워크 공유 경로를 작업 폴더로 사용할 수 없습니다. 로컬 폴더를 선택하세요.");
            if (String.IsNullOrWhiteSpace(command) || command.Length > 8000)
                throw new ArgumentException("CMD 명령은 한 줄에 8,000자 이내로 작성하세요.");
            foreach (char c in command)
                if ((Char.IsControl(c) && c != '\t') || c == '\u2028' || c == '\u2029')
                    throw new ArgumentException("CMD 명령에 줄 바꿈이나 제어 문자를 넣을 수 없습니다.");
        }

        internal static Task<string> Run(string folder, string command, CancellationToken cancel,
            bool fullAccess = false, Action beforeEffect = null)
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
            Validate(folder, command);
            // /D disables AutoRun. /S /C strip just the outer pair so even a quoted executable
            // followed by quoted arguments reaches the CMD parser exactly as reviewed.
            string arguments = "/D /S /E:ON /V:OFF /C \"" + command + "\"";
            return await Shell.RunProcess("CMD", PathName, arguments, folder, cancel, fullAccess, beforeEffect,
                0, stream, job).ConfigureAwait(false);
        }
    }
}
