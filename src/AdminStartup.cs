using System;
using System.Diagnostics;
using System.IO;

namespace Maru
{
    internal static class AdminStartup
    {
        internal static bool RequestsFull(string[] args)
        {
            if (args == null || args.Length == 0) return true;
            if (args.Length == 1 && args[0] == "--review") return false;
            if (args.Length == 1 && (args[0] == "--admin-full" || args[0] == "--elevated-full")) return true;
            throw new ArgumentException("지원하지 않는 실행 옵션입니다.");
        }
        internal static ProcessStartInfo Elevate(string executable)
        {
            string path = Path.GetFullPath(executable);
            return new ProcessStartInfo { FileName = path, Verb = "runas", UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path), Arguments = "--elevated-full" };
        }
    }
}
