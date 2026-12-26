using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal sealed class RepairStep
    {
        public string Id { get; set; }
        public string Tool { get; set; }
        public string State { get; set; }
        public string Target { get; set; }
        public string Reason { get; set; }
        public string Summary { get; set; }
        public string Fingerprint { get; set; }
        public string UndoId { get; set; }
        public string TerminalId { get; set; }
        public FileChangeEvidence File { get; set; }
    }

    // Kept only until the complete call batch is committed to the encrypted transcript.
    internal sealed class PendingTool
    {
        public RepairStep Step { get; set; }
        public string Output { get; set; }
    }

    internal sealed class RepairBatch
    {
        public string Chat { get; set; }
        public int Turn { get; set; }
        public List<PendingTool> Calls { get; set; }
    }

    internal static class RepairJournal
    {
        internal static bool ReadOnlyTool(string name)
        {
            return name == "read" || name == "list" || name == "search" || name == "diagnose_launch" || name == "repair_history" || name == "history_read" ||
                name == "skill_read" || name == "skill_find" || name == "case_search" || name == "download_pending" ||
                name == "office_inspect" || name == "office_compare" || PatchTools.IsReader(name) ||
                ProjectImages.IsReader(name) ||
                DesktopSession.IsReader(name) || PcInspection.IsTool(name) || AdvancedInspection.IsTool(name) || name == "ask_user" || DelegateSession.IsTool(name);
        }

        private static string Brief(string value, int limit)
        {
            if (value == null || value.Length <= limit) return value;
            return value.Substring(0, Char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit) + "…";
        }

        internal static PendingTool Plan(Obj call)
        {
            string tool = call.Text("name");
            if (tool.StartsWith("local.", StringComparison.Ordinal)) tool = tool.Substring(6);
            Obj args;
            try { args = Json.Parse(call.Text("arguments")); }
            catch (InvalidDataException) { args = new Obj(); }
            var step = new RepairStep { Id = call.Text("call_id"), Tool = tool, State = "queued", Reason = Brief(args.Text("reason"), 280),
                Target = Brief(args.Text(ShellRoutes.IsShell(tool) || tool == "terminal_start" ? "command" : "path"), 320),
                UndoId = tool == "rollback_file" || tool == "rollback_patch" ? args.Text("change_id") : null };
            if (tool == "patch_files") step.Target = Brief(Workspace.PatchTargets(args), 320);
            if (tool == "rollback_patch") step.Target = Brief(step.UndoId, 320);
            if (DesktopSession.IsTool(tool)) {
                step.Reason = null;
                step.Target = null;
                // Every capture gets a new token. Require an explicit retry decision for any
                // further window input after an uncertain input, independent of those tokens.
                if (DesktopSession.IsInput(tool)) step.Fingerprint = "desktop-input-outcome-unknown";
            } else if (!ReadOnlyTool(tool)) {
                // The observation duration is not a new launch. Preserve IDs from 1.0.9 as well.
                var identity = args.Where(p => p.Key != "reason" && !(tool == "terminal_start" && p.Key == "shell") && !(tool == "verify_launch" && p.Key == "observe_seconds"))
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => new[] { p.Key, p.Key == "path" ? args.Text(p.Key).Replace('/', '\\').ToUpperInvariant() : args.Text(p.Key) });
                // Identical command text may have effects in either shell. Keep the legacy
                // PowerShell key so switching shells cannot clear an interrupted command.
                string key = tool == "cmd" || tool == "terminal_start" ? "powershell" : tool;
                using (var sha = SHA256.Create())
                    step.Fingerprint = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(key + Json.Encode(identity.ToArray()))));
            }
            return new PendingTool { Step = step };
        }

        internal static Obj Result(string id, string output)
        {
            return new Obj { { "type", "function_call_output" }, { "call_id", id }, { "output", output } };
        }

        internal static void Remember(ChatRecord record, RepairStep step, string result)
        {
            if ((step.Tool == "terminal_poll" || step.Tool == "terminal_stop") && result.StartsWith("{", StringComparison.Ordinal))
                TerminalResult(record, result);
            if (step.Tool == "skill_read" || step.Tool == "skill_find" || step.Tool == "case_search" || step.Tool == "download_pending" || LearnTools.IsTool(step.Tool) ||
                PatchTools.IsReader(step.Tool) || ProjectImages.IsReader(step.Tool) || step.Tool == "ask_user" || AdvancedInspection.IsTool(step.Tool) || DelegateSession.IsTool(step.Tool) ||
                step.Tool == "web_search" || step.Tool == "web_open" || step.Tool == "terminal_poll") return;
            if (record == null || step.Tool == "repair_history" || step.Tool == "history_read" || step.Tool == "list" || step.Tool == "search" || step.Tool == "read" || PcInspection.IsTool(step.Tool)) return;
            if (record.Repairs == null) record.Repairs = new List<RepairStep>();
            if (step.Fingerprint != null && (step.State == "unknown" || step.State == "unobserved" || step.State == "observation_stopped" ||
                step.Tool == "terminal_start" && (step.State == "stopped" || step.State == "failed"))) {
                if (record.UnconfirmedActions == null) record.UnconfirmedActions = new List<string>();
                if (!record.UnconfirmedActions.Contains(step.Fingerprint)) record.UnconfirmedActions.Add(step.Fingerprint);
            }
            if (step.UndoId != null && (step.State == "applied" || step.State == "matches_expected")) {
                RepairStep original = record.Repairs.LastOrDefault(s => s.Id == step.UndoId);
                if (original != null) original.State = "rolled_back";
            }
            step.Summary = Brief(result, 600);
            record.Repairs.RemoveAll(s => s.Id == step.Id);
            record.Repairs.Add(step);
            if (record.Repairs.Count > 64) record.Repairs.RemoveAt(0);
        }

        internal static string Outcome(RepairStep step, string result)
        {
            if (step.File != null) return "applied";
            if (result.StartsWith("사용자가 거절", StringComparison.Ordinal)) return "denied";
            if (step.Tool == "verify_launch" || step.Tool == "patch_install") return Json.Parse(result).Text("state");
            if (Agent.IsTerminal(step.Tool)) {
                var receipt = Json.Parse(result);
                step.TerminalId = receipt.Text("session_id");
                return receipt.Text("state");
            }
            if (ShellRoutes.IsShell(step.Tool)) {
                int end = result.IndexOf('\n');
                string line = end < 0 ? result : result.Substring(0, end);
                return line.TrimEnd() == "종료 코드 0" ? "exit_zero" : "exit_nonzero";
            }
            if (step.Tool == "replace") return result.StartsWith("이미 같은", StringComparison.Ordinal) ? "unchanged" : "not_applied";
            return "observed";
        }

        internal static void TerminalResult(ChatRecord record, string receipt)
        {
            if (record == null || record.Repairs == null) return;
            var value = Json.Parse(receipt);
            string id = value.Text("session_id");
            if (id == "" || value.Text("state") == "running") return;
            var step = record.Repairs.LastOrDefault(s => s.Tool == "terminal_start" && s.TerminalId == id && s.State == "running");
            if (step == null) return;
            step.State = value.Text("state");
            Remember(record, step, Json.Encode(new { session_id = id, state = step.State,
                exit_code = value.Value("exit_code"), error = value.Text("error") }));
        }

        internal static void InterruptedTerminals(ChatRecord record)
        {
            if (record.Repairs == null) return;
            foreach (var step in record.Repairs.Where(s => s.Tool == "terminal_start" && s.State == "running").ToArray()) {
                step.State = "unknown";
                Remember(record, step, "이전 작업의 백그라운드 명령 종료 상태를 확인하지 못했습니다.");
            }
        }

        internal static string Read(ChatRecord record)
        {
            var steps = record == null || record.Repairs == null ? Enumerable.Empty<RepairStep>() : record.Repairs;
            return Json.Encode(steps.Select(s => new { id = s.Id, tool = s.Tool, state = s.State, target = s.Target, reason = s.Reason, result = s.Summary,
                reversible = CanUndo(s) }));
        }

        internal static bool CanUndo(RepairStep s)
        {
            return s != null && s.File != null &&
                (s.Tool == "patch_files" ? s.File.Files != null && s.File.Files.Count > 0 :
                    (s.Tool == "replace" || s.Tool == "create" || s.Tool == "image_batch_export") && s.File.Files == null) &&
                (s.State == "applied" || s.State == "matches_expected");
        }

        internal static bool HasGap(ChatRecord record)
        {
            if (record == null || record.Turns == null || record.Turns.Count == 0) return false;
            var items = record.Turns.Last().OfType<Obj>().ToList();
            var results = new HashSet<string>(items.Where(i => i.Text("type") == "function_call_output").Select(i => i.Text("call_id")));
            return items.Any(i => i.Text("type") == "function_call" && i.Text("call_id") != "" && !results.Contains(i.Text("call_id")));
        }

        internal static void Recover(ChatRecord record, RepairBatch batch, Workspace workspace)
        {
            var turn = record.Turns.Last();
            var items = turn.OfType<Obj>().ToList();
            var results = new HashSet<string>(items.Where(i => i.Text("type") == "function_call_output").Select(i => i.Text("call_id")));
            var calls = batch != null && batch.Chat == record.Id && batch.Turn == record.Turns.Count - 1 && batch.Calls != null
                ? batch.Calls.ToDictionary(c => c.Step.Id) : new Dictionary<string, PendingTool>();
            foreach (var item in items.Where(i => i.Text("type") == "function_call")) {
                string id = item.Text("call_id");
                if (id.Length == 0 || results.Contains(id)) continue;
                PendingTool entry;
                if (!calls.TryGetValue(id, out entry)) {
                    entry = Plan(item);
                    entry.Step.State = "unknown";
                }
                var step = entry.Step;
                string result = entry.Output;
                if (result == null) {
                    if (step.State == "queued") result = "미실행 · 실행 순서가 오기 전에 중단됐습니다.";
                    else if (step.File != null) result = Reconcile(step, workspace);
                    else {
                        step.State = "unknown";
                        result = "확인 필요 · 실행 결과를 받기 전에 중단됐습니다. 이전 작업을 자동 재실행하지 않았습니다. 현재 상태를 확인하세요.";
                    }
                }
                Remember(record, step, result);
                turn.Add(Result(id, result));
            }
        }

        internal static string Reconcile(RepairStep step, Workspace workspace)
        {
            step.State = "unknown";
            try {
                if (step.File.Files != null) {
                    var files = step.File.Files;
                    if (files.Count == 0) throw new InvalidDataException("묶음 변경 기록이 비어 있습니다.");
                    int before = 0, after = 0;
                    var details = new List<string>();
                    foreach (var file in files) {
                        string state;
                        try {
                            string current = workspace.CurrentHash(file.Path);
                            if (current == file.AfterHash) { after++; state = "변경 후"; }
                            else if (current == file.BeforeHash) { before++; state = "변경 전"; }
                            else state = "불일치";
                        } catch (Exception) { state = "확인 불가"; }
                        details.Add(file.Path + " (" + state + ")");
                    }
                    if (after == files.Count) step.State = "matches_expected";
                    else if (before == files.Count) step.State = "matches_original";
                    return (step.State == "unknown" ? "확인 필요 · 묶음 변경의 일부 상태가 다릅니다. 현재 파일을 보존했습니다." :
                        "복구 확인 · 모든 파일이 변경 " + (after == files.Count ? "후" : "전") + " 상태와 일치합니다.") +
                        " (change_id=" + step.Id + ")\n" + String.Join("\n", details);
                }
                string hash = workspace.CurrentHash(step.File.Path);
                if (hash == step.File.AfterHash) {
                    step.State = "matches_expected";
                    return "복구 확인 · 현재 파일이 예정한 변경 후 상태와 일치합니다. " + step.File.Path + " (change_id=" + step.Id + ")";
                }
                if (hash == step.File.BeforeHash) {
                    step.State = "matches_original";
                    return "복구 확인 · 현재 파일이 변경 전 상태와 일치합니다. " + step.File.Path;
                }
                return "확인 필요 · 파일이 변경 전후 상태 모두와 다릅니다. 현재 파일을 보존했습니다. " + step.File.Path;
            } catch (Exception e) {
                return "확인 필요 · 파일 상태를 검사할 수 없습니다. " + e.Message;
            }
        }
    }
}
