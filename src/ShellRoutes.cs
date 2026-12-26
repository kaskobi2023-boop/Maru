using System;
using System.Collections.Generic;
using System.IO;

namespace Maru
{
    // One request, including updates sent while it runs. Re-evaluate the executables
    // on the next request so a repaired shell can come back without restarting Maru.
    internal sealed class ShellRoutes
    {
        internal bool PowerShell { get; private set; }
        internal bool Cmd { get; private set; }
        private readonly string check;
        private readonly HashSet<string> declined = new HashSet<string>(StringComparer.Ordinal);

        internal ShellRoutes(string root, bool readOnly, ShellHealth health)
        {
            if (readOnly) return;
            if (health != null && !health.IsFresh) health = null;
            check = health == null ? "" : health.Hint;
            PowerShell = File.Exists(Shell.PowerShellPath) && (health == null || health.PowerShellOk);
            Cmd = !root.StartsWith(@"\\", StringComparison.Ordinal) && File.Exists(CmdShell.PathName)
                && (health == null || health.CommandPromptOk);
        }

        internal static bool IsShell(string tool) { return tool == "powershell" || tool == "cmd"; }

        internal string Hint {
            get {
                return check + (PowerShell ? "" : " PowerShell is unavailable for this request.") +
                    (Cmd ? "" : " CMD is unavailable for this request.") +
                    (PowerShell && Cmd ? "" : " Continue with available built-in tools. Do not invoke unavailable shells indirectly.");
            }
        }

        internal void Decline(string fingerprint) { declined.Add(fingerprint); }

        internal void Check(RepairStep step)
        {
            if (declined.Contains(step.Fingerprint))
                throw new InvalidOperationException("사용자가 거절한 명령입니다. 다른 셸로 다시 실행할 수 없습니다.");
            if ((step.Tool == "powershell" && !PowerShell) || (step.Tool == "cmd" && !Cmd))
                throw new InvalidOperationException("이번 요청에서는 " + Agent.ToolLabel(step.Tool) + "을 사용할 수 없습니다. 명령을 실행하지 않았습니다.");
        }

        internal string Disable(string tool, int error = 0)
        {
            if (error == 5 || error == 740 || error == 1260 || error == 577) {
                Cmd = PowerShell = false;
                return "실행 권한 또는 Windows 정책을 확인하세요. 다른 셸로 우회하지 않고 내장 조회 도구로 상태를 확인하세요.";
            }
            if (tool == "powershell") PowerShell = false;
            else Cmd = false;
            return "이번 요청에서는 " + Agent.ToolLabel(tool) + " 실행을 중단합니다. " +
                (Cmd ? "내장 도구와 CMD" : PowerShell ? "내장 도구와 PowerShell" : "내장 도구") + "로 계속할 수 있습니다.";
        }
    }
}
