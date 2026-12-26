using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Maru
{
    internal static class DesktopConsentChecks
    {
        private static IEnumerable<Control> Children(Control c)
        {
            foreach (Control child in c.Controls) {
                yield return child;
                foreach (Control nested in Children(child)) yield return nested;
            }
        }

        private static void ShowOffscreen(Form form)
        {
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.Opacity = 0;
            form.Show();
            Application.DoEvents();
        }

        // Exercise the real winexe payload with an isolated profile and without starting its login
        // or prompting for Windows elevation. Program.Main itself selects the actual user's profile.
        private static void PackagedStartup(string root)
        {
            string bin = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string file = Path.Combine(Path.GetDirectoryName(bin), "out", "Maru.exe");
            Assembly app = Assembly.Load(File.ReadAllBytes(file));
            var main = app.EntryPoint;
            var program = app.GetType("Maru.Program", true);
            const BindingFlags stat = BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags ctor = BindingFlags.NonPublic | BindingFlags.Instance;
            var policy = app.GetType("Maru.AdminStartup", true).GetMethod("RequestsFull", stat);
            var formType = app.GetType("Maru.Window", true);
            var profileType = app.GetType("Maru.Profile", true);
            var serviceType = app.GetType("Maru.Service", true);
            byte[] entry = main.GetMethodBody().GetILAsByteArray();
            var run = program.GetMethod("Run", stat);
            // Calls to these local methods are emitted as call + their MethodDef tokens.
            var entryWords = BitConverter.ToString(entry);
            Func<MethodBase,string> token = m => BitConverter.ToString(BitConverter.GetBytes(m.MetadataToken));
            Checks.Assert(main.DeclaringType == program && main.GetParameters().Single().ParameterType == typeof(string[]) &&
                entryWords.Contains("28-" + token(policy)) && entryWords.Contains("28-" + token(run)) &&
                entryWords.Contains("28-" + token(app.GetType("Maru.AdminStartup", true).GetMethod("Elevate", stat))) &&
                entryWords.Contains("28-" + token(app.GetType("Maru.Shell", true).GetProperty("IsAdministrator", stat).GetGetMethod(true))),
                "packaged exe entry point calls the mode policy, token check, elevation path and GUI starter");
            var formCtor = formType.GetConstructors(ctor).Single();
            // ldarg.0 (elevation flag), ldnull (use the real guest launcher), newobj.
            Checks.Assert(BitConverter.ToString(run.GetMethodBody().GetILAsByteArray()).Contains("02-14-73-" + token(formCtor)),
                "packaged GUI starter forwards the selected elevation flag to the actual window");
            using (var profile = (IDisposable)Activator.CreateInstance(profileType, ctor, null, new object[] {
                Path.Combine(root, "packaged-ui-profile") }, null))
            using (var service = (IDisposable)Activator.CreateInstance(serviceType, ctor, null, new object[]{null}, null)) {
                foreach (string[] args in new[] { new[] {"--review"}, new string[0] }) {
                    bool full = (bool)policy.Invoke(null, new object[] {args});
                    if (full && !Shell.IsAdministrator) continue; // Do not trigger a real consent prompt during the suite.
                    using (var form = (Form)formCtor.Invoke(new object[]{profile,service,null,false,full,null})) {
                        string modeName = full ? "전체 권한" : "변경 전 확인";
                        Checks.Assert(Children(form).OfType<Button>().Any(b => b.Text == modeName) &&
                            form.Text.Contains("관리자") == full, full ?
                            "packaged default window starts in labeled administrator full mode with a temp profile" :
                            "packaged confirmation window opens with a temp profile and per-action approvals");
                    }
                }
            }
        }

        internal static void Run(string root)
        {
            PackagedStartup(root);
            var example = new DesktopWindow { Title = "시험용 오류", ProcessName = "Sample", Pid = 582 };
            using (var dialog = new DesktopAccessDialog("오류 코드 읽기", true, false, false, () => new[] { example })) {
                ShowOffscreen(dialog);
                var choose = Children(dialog).OfType<ListBox>().Single();
                var allow = Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "선택한 창 허용");
                Checks.Assert(choose.SelectedIndex == -1 && !allow.Enabled && dialog.Target == null &&
                    dialog.CancelButton.DialogResult == DialogResult.Cancel,
                    "window picker requires a specific local selection and allows cancel");
                choose.SelectedIndex = 0;
                Checks.Assert(allow.Enabled && dialog.Target == example && choose.GetItemText(example).Contains("Sample"),
                    "window title and process identify the exact local selection");
                Checks.Assert(Children(dialog).OfType<Label>().Any(l => l.Text.Contains("읽기 전용") && l.Text.Contains("모델에 전송")),
                    "read-only consent discloses capture transfer and lack of input");
            }
            using (var dialog = new DesktopAccessDialog("화면 확인", false, true, true, () => new DesktopWindow[0])) {
                ShowOffscreen(dialog);
                var labels = Children(dialog).OfType<Label>().Select(l => l.Text).ToArray();
                Checks.Assert(labels.Any(l => l.Contains("추가 확인 없이")) && labels.Any(l => l.Contains("Ctrl+Shift+F10")),
                    "full-access consent explains direct input and the stop shortcut");
                Checks.Assert(labels.Any(l => l.Contains("선택할 창이 없습니다")) && dialog.Target == null,
                    "empty selection is actionable and does not grant access");
            }
            using (var dialog = new DesktopAccessDialog("시험용 창", "텍스트 입력\r\n예시123", "검색 상자 채우기", false)) {
                ShowOffscreen(dialog);
                Checks.Assert(Children(dialog).OfType<TextBox>().Any(t => t.ReadOnly && t.Text.Contains("예시123")) &&
                    Children(dialog).OfType<Label>().Any(l => l.Text.Contains("시험용 창")),
                    "input review shows the exact proposed action and target window");
            }
            using (var profile = new Profile(Path.Combine(root, "desktop-mode-ui")))
            using (var service = new Service(new Provider())) {
                if (Shell.IsAdministrator) {
                    using (var admin = new Window(profile, service, adminFull: true)) {
                        var button = Children(admin).OfType<Button>().Single(b => b.Text == "전체 권한");
                        Checks.Assert(button.AccessibleDescription.Contains("관리자") && admin.Text.Contains("관리자"),
                            "explicit elevated startup defaults to full permissions and visibly labels elevation");
                        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                        var method = typeof(Window).GetMethod("SelectMode", flags);
                        method.Invoke(admin, new[]{Enum.Parse(method.GetParameters()[0].ParameterType, "ReadOnly")});
                        typeof(Window).GetMethod("ResetChat", flags).Invoke(admin, new object[]{false});
                        Checks.Assert(button.Text == "읽기 전용", "manually lowering elevated mode survives a new conversation");
                    }
                } else {
                    bool denied = false;
                    try { using (var admin = new Window(profile, service, adminFull: true)) {} }
                    catch (InvalidOperationException) { denied = true; }
                    Checks.Assert(denied, "a standard token cannot silently initialize administrative full access");
                }
                using (var usual = new Window(profile, service)) Checks.Assert(
                    Children(usual).OfType<Button>().Any(b => b.Text == "변경 전 확인"),
                    "confirmation-mode startup retains per-action approvals");
            }
        }
    }
}
