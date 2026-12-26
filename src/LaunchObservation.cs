using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Sample only during an approved launch. No WMI subscription, hooks or resident worker.
    internal sealed class LaunchObservation
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            internal uint Size, Usage;
            internal int Pid;
            internal IntPtr Heap;
            internal uint Module, Threads;
            internal int Parent, Priority;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        }

        [DllImport("kernel32")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool Process32First(SafeFileHandle list, ref ProcessEntry item);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32Next(SafeFileHandle list, ref ProcessEntry item);
        [DllImport("kernel32")] private static extern SafeFileHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32")] private static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long end, out long kernel, out long user);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder path, ref int length);
        [DllImport("kernel32")] private static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("kernel32")] private static extern int GetCurrentProcessId();
        private delegate bool Visit(IntPtr window, IntPtr unused);
        [DllImport("user32")] private static extern bool EnumWindows(Visit visitor, IntPtr unused);
        [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder value, int length);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder value, int length);
        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32")] private static extern IntPtr GetForegroundWindow();

        private sealed class Instance
        {
            internal string Role, Name;
            internal int Pid, Parent;
            internal long Created;
            internal bool Running;
        }

        private sealed class Window
        {
            internal int Pid;
            internal long FirstSeen;
            internal bool Before, Visible, Dialog, PossibleError, Foreground;
        }

        private readonly string executable, fileName;
        private readonly Dictionary<int, Instance> tracked = new Dictionary<int, Instance>();
        private readonly Dictionary<IntPtr, Window> windows = new Dictionary<IntPtr, Window>();
        private readonly int self = GetCurrentProcessId();
        private int session;
        private long started;
        private bool limited;

        internal LaunchObservation(string path)
        {
            executable = path;
            fileName = Path.GetFileName(path);
            if (!ProcessIdToSessionId(self, out session)) { session = -1; limited = true; }
        }

        internal IEnumerable<string> ChildNames {
            get { return tracked.Values.Where(p => p.Role == "child").Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase); }
        }

        private Dictionary<int, ProcessEntry> Snapshot(CancellationToken cancel)
        {
            var rows = new Dictionary<int, ProcessEntry>();
            using (var list = CreateToolhelp32Snapshot(2, 0)) { // TH32CS_SNAPPROCESS
                var row = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (list.IsInvalid || !Process32First(list, ref row)) { limited = true; return rows; }
                do {
                    if (rows.Count >= 2048 || cancel.IsCancellationRequested) { limited = true; return rows; }
                    rows[row.Pid] = row;
                } while (Process32Next(list, ref row));
                if (Marshal.GetLastWin32Error() != 18) limited = true; // ERROR_NO_MORE_FILES
            }
            return rows;
        }

        // Baseline and delegated instances require the same full image path, not just the file name.
        // Verify process creation times to avoid attributing an old or recycled PID to the launch.
        private long Identity(int pid, bool checkPath)
        {
            int other;
            if (!ProcessIdToSessionId(pid, out other) || session != other) return 0;
            using (var handle = OpenProcess(0x1000, false, pid)) { // PROCESS_QUERY_LIMITED_INFORMATION
                long created, end, kernel, user;
                if (handle.IsInvalid || !GetProcessTimes(handle, out created, out end, out kernel, out user)) {
                    limited = true;
                    return 0;
                }
                if (checkPath) {
                    var image = new StringBuilder(1024);
                    int length = image.Capacity;
                    if (!QueryFullProcessImageName(handle, 0, image, ref length)) { limited = true; return 0; }
                    if (!String.Equals(executable, image.ToString(), StringComparison.OrdinalIgnoreCase)) return 0;
                }
                return created;
            }
        }

        private void Processes(bool before, CancellationToken cancel)
        {
            var rows = Snapshot(cancel);
            foreach (var p in tracked.Values) {
                p.Running = rows.ContainsKey(p.Pid) && Identity(p.Pid, false) == p.Created;
            }
            // A launcher may already be gone at the first sample. Windows still supplies its PID
            // in the child's snapshot entry. Resolve more than one generation in the same sample.
            if (!before) {
                bool added;
                do {
                    added = false;
                    foreach (var row in rows.Values) {
                        if (cancel.IsCancellationRequested) return;
                        Instance parent;
                        if (tracked.ContainsKey(row.Pid) || !tracked.TryGetValue(row.Parent, out parent) ||
                            parent.Role == "existing" || (!parent.Running && rows.ContainsKey(parent.Pid))) continue;
                        if (tracked.Count >= 24) { limited = true; return; }
                        long birth = Identity(row.Pid, false);
                        if (birth < started || birth < parent.Created) continue;
                        tracked.Add(row.Pid, new Instance { Role = "child", Pid = row.Pid, Parent = row.Parent,
                            Created = birth, Name = row.Name, Running = true });
                        added = true;
                    }
                } while (added);
            }
            foreach (var row in rows.Values) {
                if (cancel.IsCancellationRequested) return;
                if (tracked.ContainsKey(row.Pid) || !String.Equals(row.Name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (tracked.Count >= (before ? 8 : 24)) { limited = true; return; }
                long birth = Identity(row.Pid, true);
                if (birth == 0 || (!before && birth < started)) continue;
                tracked.Add(row.Pid, new Instance { Role = before ? "existing" : "same_image", Pid = row.Pid,
                    Created = birth, Name = row.Name, Running = true });
            }
        }

        private static bool ErrorHint(string title)
        {
            foreach (string word in new[] { "오류", "에러", "실패", "예외", "작동이 중지", "error", "fail", "exception", "stopped working" })
                if (title.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private void Windows(bool before, long elapsed, CancellationToken cancel)
        {
            foreach (var w in windows.Values) w.Visible = false;
            if (tracked.Count == 0) return;
            IntPtr foreground = GetForegroundWindow();
            int visited = 0;
            if (!EnumWindows(delegate(IntPtr handle, IntPtr unused) {
                if (cancel.IsCancellationRequested || ++visited > 4096) return false;
                int pid;
                Instance p;
                if (GetWindowThreadProcessId(handle, out pid) == 0 || pid == self ||
                    !tracked.TryGetValue(pid, out p) || !p.Running || !IsWindowVisible(handle)) return true;
                Window w;
                if (!windows.TryGetValue(handle, out w)) {
                    if (windows.Count >= 32) return false;
                    w = new Window { Pid = pid, FirstSeen = elapsed, Before = before };
                    windows.Add(handle, w);
                }
                if (w.Pid != pid) { limited = true; return true; }
                w.Visible = true;
                w.Foreground |= !before && handle == foreground;
                // Only local classification. No field text, controls, screenshots, or extra captions in the result.
                var text = new StringBuilder(128);
                GetClassName(handle, text, text.Capacity);
                w.Dialog |= text.ToString() == "#32770" || GetWindow(handle, 4) != IntPtr.Zero; // GW_OWNER
                if (!w.PossibleError && GetWindowText(handle, text, text.Capacity) > 0)
                    w.PossibleError = ErrorHint(text.ToString());
                return true;
            }, IntPtr.Zero)) limited = true;
        }

        internal void Before(CancellationToken cancel)
        {
            Processes(true, cancel);
            Windows(true, 0, cancel);
            cancel.ThrowIfCancellationRequested();
        }

        internal void Watch(Process process, Obj result, DateTime launchUtc, int seconds, CancellationToken cancel)
        {
            started = launchUtc.ToFileTimeUtc();
            var elapsed = Stopwatch.StartNew();
            if (process != null) {
                int pid = process.Id;
                result["processId"] = pid;
                if (!tracked.ContainsKey(pid)) tracked.Add(pid, new Instance { Role = "initial", Pid = pid,
                    Name = fileName, Created = Identity(pid, false) });
            }
            while (!cancel.IsCancellationRequested) {
                long sample = elapsed.ElapsedMilliseconds;
                Processes(false, cancel);
                Windows(false, sample, cancel);
                int remaining = seconds * 1000 - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0) break;
                int interval = sample < 2000 ? 200 : sample < 5000 ? 400 : 750;
                if (cancel.WaitHandle.WaitOne(Math.Min(remaining, interval))) break;
            }
            var fresh = windows.Values.Where(w => !w.Before).ToList();
            result["observedMs"] = elapsed.ElapsedMilliseconds;
            result["existingCount"] = tracked.Values.Count(p => p.Role == "existing");
            result["childCount"] = tracked.Values.Count(p => p.Role == "child");
            result["newWindowCount"] = fresh.Count;
            result["dialogCount"] = fresh.Count(w => w.Dialog);
            result["errorDialogCount"] = fresh.Count(w => w.PossibleError);
            result["observationLimited"] = limited || cancel.IsCancellationRequested;
            result["processes"] = tracked.Values.Select(p => new { pid = p.Pid, role = p.Role, parentPid = p.Parent,
                image = p.Name, runningAtEnd = p.Running }).ToArray();
            result["windows"] = windows.Values.Select(w => new { pid = w.Pid, presentBefore = w.Before, firstSeenMs = w.FirstSeen,
                visibleAtEnd = w.Visible, foregroundObserved = w.Foreground, possibleDialog = w.Dialog,
                possibleErrorTitle = w.PossibleError }).ToArray();
            result["detail"] = "상태와 종료 코드는 최초 프로세스 기준입니다. 일시적인 창·프로세스를 놓칠 수 있습니다. " +
                "새 창의 제목에서 오류 가능성을 추정하므로 실제 증상을 확인하세요.";
        }
    }
}
