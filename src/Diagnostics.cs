using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class Diagnostics
    {
        internal static async Task<ShellHealth> CheckTools(Action<string> report, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string fileStatus;
            try {
                await CheckFiles(cancel);
                fileStatus = "임시 폴더에서 CP949 한글 파일 읽기, 수정, 줄바꿈 보존을 확인했습니다.";
            } catch (OperationCanceledException) { throw; }
            catch (Exception e) { fileStatus = "임시 폴더의 한글 파일 확인 실패 · " + e.Message; }
            report(fileStatus);
            // A stalled shell must not hold the temporary file test directory open.
            ShellHealth health = await ShellHealth.Check(Environment.SystemDirectory, cancel);
            report(health.Report);
            return health;
        }

        private static async Task CheckFiles(CancellationToken cancel)
        {
            string dir = Path.Combine(Path.GetTempPath(), "Maru-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "도구확인.txt");
            string backup = Path.Combine(dir, "backup");
            try {
                File.WriteAllText(path, "한글 확인 1\r\n", Encoding.GetEncoding(949));
                // Only these fixed, local operations are used for the diagnostic. No model input enters here.
                var work = new Workspace(dir, backup, r => !r.IsCommand && r.Path == path, s => { });
                var change = Json.Parse(Json.Encode(new { path = "도구확인.txt", old_text = "한글 확인 1", new_text = "한글 확인 2" }));
                await work.Run("replace", change, cancel);
                string read = await work.Run("read", change, cancel);
                if (Json.Parse(read).Text("text") != "한글 확인 2\r\n")
                    throw new IOException("임시 파일의 한글 읽기 또는 수정에 실패했습니다.");
            } finally {
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(backup)) {
                    foreach (string file in Directory.GetFiles(backup, "*-도구확인.txt.bak")) File.Delete(file);
                    Directory.Delete(backup);
                }
                Directory.Delete(dir);
            }
        }
    }
}
