using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    // Opt-in child process. Run in a private window station so the user's clipboard is never touched.
    internal static class ImageClipboardCheck
    {
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
        [DllImport("user32", SetLastError = true)] static extern bool SetProcessWindowStation(IntPtr station);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32")] static extern IntPtr GetProcessWindowStation();
        [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        [DllImport("user32", SetLastError = true)] static extern bool CloseWindowStation(IntPtr station);
        [DllImport("user32", SetLastError = true)] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int size, out int needed);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Startup {
            public int cb; public string reserved, desktop, title;
            public uint x, y, cx, cy, xCount, yCount, fill, flags;
            public ushort show, cbReserved; public IntPtr reserved2, input, output, error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo { public IntPtr process, thread; public uint pid, tid; }
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string app, StringBuilder command, IntPtr ps, IntPtr ts, bool inherit,
            uint flags, IntPtr env, string cwd, ref Startup startup, out ProcessInfo info);
        [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr h, out uint result);
        [DllImport("kernel32", SetLastError = true)] static extern bool TerminateProcess(IntPtr h, uint result);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
        [DllImport("user32")] static extern bool GetKeyboardState(byte[] state);
        [DllImport("user32")] static extern bool SetKeyboardState(byte[] state);
        private static string ObjectName(IntPtr h)
        {
            var name = new StringBuilder(256); int needed;
            if (!GetUserObjectInformation(h, 2, name, name.Capacity * 2, out needed)) throw new Win32Exception();
            return name.ToString();
        }
        private static int RunIsolated()
        {
            string name = "MaruTest" + Guid.NewGuid().ToString("N"), exe = Assembly.GetExecutingAssembly().Location;
            string log = Path.Combine(Path.GetTempPath(), name + ".log");
            IntPtr old = GetProcessWindowStation(), station = IntPtr.Zero, desk = IntPtr.Zero;
            var pi = new ProcessInfo();
            try {
                station = CreateWindowStation(name, 0, 0xF037F, IntPtr.Zero);
                if (station == IntPtr.Zero) throw new Win32Exception();
                if (!SetProcessWindowStation(station)) throw new Win32Exception();
                try {
                    desk = CreateDesktop("TestDesktop", IntPtr.Zero, IntPtr.Zero, 0, 0xF01FF, IntPtr.Zero);
                    if (desk == IntPtr.Zero) throw new Win32Exception();
                } finally { if (!SetProcessWindowStation(old)) throw new Win32Exception(); }
                var startup = new Startup { cb = Marshal.SizeOf(typeof(Startup)), desktop = name + "\\TestDesktop" };
                var command = new StringBuilder("\"" + exe + "\" --clipboard-ui-child --station=" + name);
                if (!CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref startup, out pi))
                    throw new Win32Exception();
                if (WaitForSingleObject(pi.process, 60000) != 0) {
                    TerminateProcess(pi.process, 3); WaitForSingleObject(pi.process, 5000);
                    if (File.Exists(log)) Console.Write(File.ReadAllText(log));
                    throw new TimeoutException("Private clipboard child did not finish");
                }
                uint rc; if (!GetExitCodeProcess(pi.process, out rc)) throw new Win32Exception();
                if (File.Exists(log)) Console.Write(File.ReadAllText(log));
                return (int)rc;
            } finally {
                if (pi.thread != IntPtr.Zero) CloseHandle(pi.thread);
                if (pi.process != IntPtr.Zero) CloseHandle(pi.process);
                if (desk != IntPtr.Zero) CloseDesktop(desk);
                if (station != IntPtr.Zero) CloseWindowStation(station);
                if (File.Exists(log)) File.Delete(log);
            }
        }

        private static IEnumerable<Control> Tree(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (var inner in Tree(child)) yield return inner;
            }
        }
        private static void Until(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 8000) { Application.DoEvents(); Thread.Sleep(15); }
            if (!condition()) throw new TimeoutException("UI state did not arrive");
        }
        private static bool Paste(TextBox prompt)
        {
            byte[] old = new byte[256]; if (!GetKeyboardState(old)) throw new Win32Exception();
            byte[] down = (byte[])old.Clone(); down[(int)Keys.ControlKey] = 128;
            try {
                if (!SetKeyboardState(down)) throw new Win32Exception();
                Message key = Message.Create(prompt.Handle, 0x100, (IntPtr)Keys.V, (IntPtr)1);
                return prompt.PreProcessMessage(ref key);
            } finally { SetKeyboardState(old); }
        }
        private sealed class CaptureProvider : DelegatingHandler
        {
            internal volatile string Body;
            internal CaptureProvider() : base(new Provider { Interactive = true }) { }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
            {
                if (!req.RequestUri.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal))
                    return await base.SendAsync(req, cancel).ConfigureAwait(false);
                Body = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                var response = new { status = "completed", output = new[] { new { type = "message", role = "assistant",
                    content = new[] { new { type = "output_text", text = "이미지를 받았습니다." } } } } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                    Json.Encode(new { type = "response.completed", response }) + "\n\n") };
            }
        }
        internal static int Run()
        {
            string dir = null;
            StreamWriter writer = null;
            try {
                string[] args = Environment.GetCommandLineArgs();
                if (!args.Contains("--clipboard-ui-child")) return RunIsolated();
                string flag = args.Single(a => a.StartsWith("--station=MaruTest", StringComparison.Ordinal));
                string requested = flag.Substring("--station=".Length);
                Guid unique;
                if (!Guid.TryParseExact(requested.Substring("MaruTest".Length), "N", out unique)) throw new InvalidOperationException("Missing private station name");
                writer = new StreamWriter(Path.Combine(Path.GetTempPath(), requested + ".log")) { AutoFlush = true };
                Console.SetOut(writer); Console.SetError(writer);
                if (ObjectName(GetProcessWindowStation()) != requested || ObjectName(GetThreadDesktop(GetCurrentThreadId())) != "TestDesktop")
                    throw new InvalidOperationException("Refusing clipboard access outside the private test station and desktop.");
                Checks.Assert(true, "child has its own named window station and desktop before clipboard access");
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MaruPaste-" + Guid.NewGuid().ToString("N"))).FullName;
                string work = Directory.CreateDirectory(Path.Combine(dir, "workspace")).FullName;
                string shot = Path.Combine(dir, "external-screen.png");
                var provider = new CaptureProvider();
                using (var bmp = new Bitmap(80, 60))
                using (var profile = new Profile(Path.Combine(dir, "profile")))
                using (var service = new Service(provider)) {
                    using (var g = Graphics.FromImage(bmp)) g.Clear(Color.DarkGreen);
                    bmp.Save(shot, ImageFormat.Png);
                    using (var g = Graphics.FromImage(bmp)) g.Clear(Color.LightCyan);
                    var account = new Account { ClientId = "paste", Folder = work, Access = "mock-rotated",
                        Scopes = "chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 86400 };
                    profile.Data.Active = account.ClientId;
                    profile.Data.Accounts.Add(account);
                    using (var window = new Window(profile, service)) {
                        Exception failure = null;
                        window.Shown += delegate { window.BeginInvoke((MethodInvoker)delegate {
                        try {
                        var prompt = Tree(window).OfType<TextBox>().Single();
                        var attach = Tree(window).OfType<Button>().Single(b => (b.AccessibleName ?? "").Contains("작업 파일 참조"));
                        var send = Tree(window).OfType<Button>().Single(b => b.AccessibleName == "보내기");
                        Until(() => attach.Enabled && Tree(window).OfType<Button>().Any(b => b.AccessibleName == "모델 선택" && b.Text.Contains("예시")));
                        prompt.Focus();
                        Clipboard.SetImage(bmp);
                        Checks.Assert(Paste(prompt), "focused textbox routes Ctrl+V with a screenshot on an isolated real Windows clipboard");
                        Until(() => window.PendingImageCount == 1 && send.Enabled);
                        Checks.Assert(prompt.TextLength == 0, "image-only draft can be submitted without a path or extra text");
                        window.AddReferences(new[] { shot });
                        Until(() => window.PendingImageCount == 2 && attach.Enabled && send.Enabled);
                        Checks.Assert(prompt.TextLength == 0, "external PNG is attached without leaking the original path into the prompt");
                        window.Size = window.MinimumSize;
                        Application.DoEvents();
                        var chips = Tree(window).OfType<Button>().Where(b => (b.AccessibleName ?? "").Contains("첨부 제거") && b.Visible).ToList();
                        Checks.Assert(chips.Count > 0 && chips.All(b => b.Left >= 0 && b.Right <= b.Parent.ClientSize.Width), "pending image controls fit a small window");
                        using (var frame = new Bitmap(window.Width, window.Height)) {
                            window.DrawToBitmap(frame, new Rectangle(Point.Empty, frame.Size));
                            frame.Save(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "clipboard-ui.png"), ImageFormat.Png);
                        }
                        chips.Single(c => c.AccessibleDescription.Contains("external-screen.png")).PerformClick();
                        Until(() => window.PendingImageCount == 1);
                        Checks.Assert(true, "individual pending image can be removed");
                        Clipboard.SetText("normal paste");
                        prompt.Focus();
                        if (!Paste(prompt)) prompt.Paste();
                        Checks.Assert(prompt.Text.Contains("normal paste") && window.PendingImageCount == 1, "Ctrl+V retains ordinary text paste");
                        send.PerformClick();
                        Until(() => provider.Body != null && window.PendingImageCount == 0 && attach.Enabled);
                        var user = Json.Parse(provider.Body).Items("input").Last(i => i.Text("role") == "user");
                        var parts = user.Items("content").ToArray();
                        var url = parts.Single(p => p.Text("type") == "input_image").Text("image_url");
                        Checks.Assert(parts.Length == 2 && parts[0].Text("text") == "normal paste" && !provider.Body.Contains("external-screen.png"),
                            "send button submits only the remaining image with the pasted text and no external filename");
                        using (var s = new MemoryStream(Convert.FromBase64String(url.Substring(url.IndexOf(',') + 1))))
                        using (var received = new Bitmap(s))
                            Checks.Assert(received.Width == 80 && received.Height == 60 && received.GetPixel(40, 30).ToArgb() == Color.LightCyan.ToArgb(),
                                "submitted image contains the exact private clipboard screenshot pixels");
                        } catch (Exception e) { failure = e; }
                        finally { window.Close(); }
                        }); };
                        Application.Run(window);
                        if (failure != null) throw failure;
                    }
                }
                return 0;
            } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { if (dir != null) Directory.Delete(dir, true); if (writer != null) writer.Dispose(); }
        }
    }
}
