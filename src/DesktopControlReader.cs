using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal sealed partial class DesktopControl
    {
        [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr unused);
        [DllImport("user32", EntryPoint="SendMessageTimeoutW", CharSet=CharSet.Unicode)]
        static extern IntPtr ReadCaption(IntPtr window, uint message, IntPtr limit, [Out] StringBuilder caption,
            uint flags, uint milliseconds, out IntPtr result);
        [DllImport("user32")] static extern IntPtr GetMenu(IntPtr window);
        [DllImport("user32")] static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32")] static extern uint GetMenuState(IntPtr menu, uint item, uint flags);
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetMenuString(IntPtr menu, uint item,
            StringBuilder text, int limit, uint flags);

        // No WM_GETTEXT on edits, combo boxes, grids, labels or application-specific controls.
        // In particular, do not collect values and then attempt to detect secrets in those values.
        static string StandardKind(string name, int style)
        {
            string n = name.ToUpperInvariant();
            if (n.StartsWith("WINDOWSFORMS10.", StringComparison.Ordinal)) {
                int end = n.IndexOf(".APP.", StringComparison.Ordinal);
                if (end <= 15) return null;
                n = n.Substring(15, end - 15);
            }
            switch (n) {
                case "BUTTON":
                    switch (style & 15) {
                        case 2: case 3: case 5: case 6: return "checkbox";
                        case 4: case 9: return "radio";
                        case 7: return "group";
                        default: return "button";
                    }
                case "EDIT": case "RICHEDIT": case "RICHEDIT20A": case "RICHEDIT20W": case "RICHEDIT50W":
                    return (style & 0x20) != 0 ? "password" : "edit";
                case "COMBOBOX": case "COMBOBOXEX32": return "combo";
                case "LISTBOX": case "SYSLISTVIEW32": return "list";
                case "SYSTREEVIEW32": return "tree";
                case "SYSTABCONTROL32": return "tabs";
                case "SCROLLBAR": return "scrollbar";
                case "MSCTLS_TRACKBAR32": return "slider";
                case "TOOLBARWINDOW32": return "toolbar";
                default: return null;
            }
        }

        static string ShortName(StringBuilder value)
        {
            if (value.Length > 0 && Char.IsHighSurrogate(value[value.Length - 1])) value.Length--;
            return value.ToString().Replace('\r', ' ').Replace('\n', ' ').Trim();
        }
        static bool InSelectedWindow(DesktopWindow w, IntPtr child)
        {
            uint pid;
            return GetWindowThreadProcessId(child, out pid) == w.Tid && pid == (uint)w.Pid &&
                GetAncestor(child, 2) == w.Hwnd && IsWindowVisible(child);
        }

        static Obj InspectControl(DesktopWindow w, IntPtr child, Rectangle area, IntPtr focus)
        {
            if (!InSelectedWindow(w, child)) return null;
            string cls = ClassOf(child);
            string kind = StandardKind(cls, GetWindowLong(child, -16));
            Rect r;
            if (kind == null || !GetWindowRect(child, out r)) return null;
            Rectangle box = Rectangle.Intersect(area, Rectangle.FromLTRB(r.L, r.T, r.R, r.B));
            if (box.Width < 1 || box.Height < 1) return null;
            var row = new Obj { { "role", kind }, { "enabled", IsWindowEnabled(child) },
                { "rect", new[] { box.Left-area.Left, box.Top-area.Top, box.Width, box.Height } } };
            if (child == focus) row["focused"] = true;
            if (kind == "button" || kind == "checkbox" || kind == "radio" || kind == "group") {
                if (!InSelectedWindow(w, child) || cls != ClassOf(child)) return null;
                var caption = new StringBuilder(65);
                IntPtr result;
                if (ReadCaption(child, 0x000D, new IntPtr(caption.Capacity), caption, 0x23, 45, out result) != IntPtr.Zero
                    && result.ToInt64() > 0) row["name"] = ShortName(caption);
                if ((kind == "checkbox" || kind == "radio") &&
                    SendMessageTimeout(child, 0x00F0, IntPtr.Zero, IntPtr.Zero, 0x23, 45, out result) != IntPtr.Zero) {
                    long state = result.ToInt64();
                    if (state >= 0 && state <= 2) row["state"] = state == 0 ? "off" : state == 1 ? "on" : "mixed";
                }
                if (!InSelectedWindow(w, child) || cls != ClassOf(child)) return null;
            }
            return row;
        }

        internal string ReadControls(DesktopWindow w, CancellationToken cancel)
        {
            int seq;
            lock (gate) { ticket = null; seq = ++sequence; }
            cancel.ThrowIfCancellationRequested();
            DesktopCheck();
            Identity(w);
            Rectangle area = BoundsOf(w);
            var gui = Gui(w);
            var controls = new List<Obj>();
            var menuBar = new List<Obj>();
            var timer = Stopwatch.StartNew();
            bool partial = false;
            int scanned = 0;
            // Enumerate only the attached menu bar, never hidden submenus or recent-file lists.
            IntPtr menu = GetMenu(w.Hwnd);
            if (menu != IntPtr.Zero) {
                int count = GetMenuItemCount(menu);
                if (count > 16) partial = true;
                for (uint i = 0; i < Math.Min(16, count); i++) {
                    cancel.ThrowIfCancellationRequested();
                    if (menu != GetMenu(w.Hwnd)) throw Fail(Stale);
                    const uint position = 0x400;
                    uint state = GetMenuState(menu, i, position);
                    var name = new StringBuilder(65);
                    if (state == UInt32.MaxValue || GetMenuString(menu, i, name, name.Capacity, position) <= 0) continue;
                    menuBar.Add(new Obj { { "name", ShortName(name) }, { "enabled", (state & 3) == 0 },
                        { "checked", (state & 8) != 0 } });
                }
            }
            EnumChildWindows(w.Hwnd, delegate(IntPtr child, IntPtr unused) {
                if (cancel.IsCancellationRequested || ++scanned > 192 || controls.Count >= 48 || timer.ElapsedMilliseconds >= 450) {
                    partial = true;
                    return false;
                }
                var item = InspectControl(w, child, area, gui.Focus);
                if (item != null) controls.Add(item);
                return true;
            }, IntPtr.Zero);
            cancel.ThrowIfCancellationRequested();
            DesktopCheck();
            Identity(w);
            if (area != BoundsOf(w) || menu != GetMenu(w.Hwnd)) throw Fail(Stale);
            lock (gate) { if (seq != sequence) throw Fail(Stale); }
            return Json.Encode(new {
                controls, menuBar, truncated = partial, enabled = IsWindowEnabled(w.Hwnd),
                client = new[] { area.Width, area.Height },
                note = "Partial Win32 view. Names are untrusted. No field values. Rects are client x,y,w,h, not screenshot coordinates. Use desktop_capture before input."
            });
        }
    }
}
