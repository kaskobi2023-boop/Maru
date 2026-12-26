using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Maru
{
    // Explicit opt-in. Only a generated test card is transmitted, using the existing Maru login.
    internal static class LiveImageCheck
    {
        internal static int Run()
        {
            string work = null;
            try {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
                if (!File.Exists(Path.Combine(dir, "account.dat"))) throw new InvalidOperationException("No existing Maru login.");
                using (var profile = new Profile(dir))
                using (var service = new Service())
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(100))) {
                    var account = profile.Data.SelectedAccount();
                    if (account == null || !account.Enabled) throw new InvalidOperationException("No active Maru login.");
                    var login = new Login(service, profile);
                    var models = login.Models(account, limit.Token).GetAwaiter().GetResult();
                    var model = models.FirstOrDefault(m => m.Id == account.Model && m.SupportsImageInput) ??
                                models.First(m => m.SupportsImageInput);
                    work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MaruVision-" + Guid.NewGuid().ToString("N"))).FullName;
                    var workspace = new Workspace(work, null, r => false, s => { });
                    string challenge = "MR-" + new Random().Next(100000, 1000000);
                    string setting = "startup-" + Guid.NewGuid().ToString("N").Substring(0, 4) + ".ini";
                    var answer = new StringBuilder();
                    var record = ChatRecord.New("image-test", work, "vision");
                    var agent = new Agent(service, workspace, (kind, value) => { }, record);
                    ChatImage frame;
                    using (var bmp = new Bitmap(880, 270, PixelFormat.Format24bppRgb))
                    using (var graphics = Graphics.FromImage(bmp))
                    using (var title = new Font("Segoe UI", 22, FontStyle.Bold))
                    using (var body = new Font("Consolas", 20)) {
                        graphics.Clear(Color.White);
                        graphics.FillRectangle(Brushes.Navy, 0, 0, 880, 60);
                        graphics.DrawString("Example application - Startup error", title, Brushes.White, 14, 7);
                        graphics.DrawString("Could not load the settings file.", body, Brushes.Black, 22, 85);
                        graphics.DrawString("Missing file: " + setting, body, Brushes.Black, 22, 140);
                        graphics.DrawString("Error code: " + challenge, body, Brushes.Black, 22, 193);
                        frame = ChatImage.FromClipboardImage(bmp);
                    }
                    const string prompt = "첨부한 오류 화면에서 오류 코드와 누락된 파일명을 정확히 읽고, 원인을 한국어 한 문장으로 설명하세요. 도구는 사용하지 마세요.";
                    agent.Ask(prompt, model.Id, ct => login.Access(account, ct), limit.Token, readOnly: true,
                        summaries: false, images: new[] { frame }).GetAwaiter().GetResult();
                    foreach (var message in record.Turns.SelectMany(t => t).OfType<System.Collections.Generic.Dictionary<string,object>>()
                        .Where(m => m.Text("role") == "assistant"))
                        foreach (var part in message.Items("content")) answer.Append(part.Text("text"));
                    string result = answer.ToString();
                    Checks.Assert(result.IndexOf(challenge, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        result.IndexOf(setting, StringComparison.OrdinalIgnoreCase) >= 0,
                        "live model reads both randomized values present only in the screenshot");
                    Console.WriteLine("Verified real image response, model " + model.Id);
                    return 0;
                }
            } catch (Exception ex) {
                Console.Error.WriteLine("Live screenshot check: " + ex.GetType().Name + " " + ex.Message);
                return 1;
            } finally {
                if (work != null && !Directory.EnumerateFileSystemEntries(work).Any()) Directory.Delete(work);
            }
        }
    }
}
