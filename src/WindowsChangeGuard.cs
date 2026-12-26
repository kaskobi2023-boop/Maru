using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Maru
{
    // Advisory collision detection for common Windows maintenance commands. This cannot
    // infer arbitrary scripts, aliases, other processes or effects after a shell exits.
    internal sealed class WindowsChangeGuard : IDisposable
    {
        private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly object Gate = new object();
        private static int busy;
        private int groups;
        private WindowsChangeGuard(int groups) { this.groups = groups; }

        internal static WindowsChangeGuard Enter(string command)
        {
            int change = 0;
            if (Regex.IsMatch(command, @"\breg(?:\.exe)?\b[""']?\s+(add|delete|import|copy|restore|load|unload)\b|\bregedit(?:\.exe)?\b|\bregsvr32(?:\.exe)?\b", Flags)
                || Regex.IsMatch(command, @"\b(HKCU|HKLM|HKEY_[A-Z_]+|Registry):?[\\/]", Flags) &&
                   Regex.IsMatch(command, @"\b(Set|New|Remove|Rename|Move|Copy|Clear)-Item(?:Property)?\b", Flags)) change |= 1;
            if (Regex.IsMatch(command, @"\b(sc|net1?|sc\.exe|net1?\.exe)[""']?\s+(start|stop|pause|continue|create|delete|config|failure)\b|\b(Start|Stop|Restart|Set|New|Remove|Resume|Suspend)-Service\b", Flags)) change |= 2;
            if (Regex.IsMatch(command, @"\b(msiexec|wusa)(?:\.exe)?\b|\b(install|uninstall)-package\b", Flags)) change |= 4;
            if (change == 0) return null;
            lock (Gate) {
                if ((busy & change) != 0)
                    throw new IOException("다른 명령이 같은 종류의 Windows 설정을 변경 중입니다. 실행하지 않았습니다. 완료 후 현재 상태를 확인하세요.");
                busy |= change;
                return new WindowsChangeGuard(change);
            }
        }

        public void Dispose()
        {
            lock (Gate) { busy &= ~groups; groups = 0; }
        }
    }
}
