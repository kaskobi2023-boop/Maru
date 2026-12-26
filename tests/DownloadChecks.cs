using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class DownloadChecks
    {
        private const long MiB = 1048576;
        private const string Tag = "ETag: \"one\"\r\n";
        private const string Zero601 = "A5BF2084464C07A0DF918C7D7EADCA928E0AE32FBE45B699BD8E95EE2E0E0225";
        private const string Zero4GiB = "8479E43911DC45E89F934FE48D01297E16F51D17AA561D4D1C216B1AE0FCDDCA";

        private static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception("Download: " + test);
        }

        private sealed class Response : MemoryStream
        {
            private long remaining;
            private readonly long offset;
            private readonly Action<long> progress;
            private long sent;
            internal Response(string headers, long size, long from, Action<long> step)
                : base(Encoding.ASCII.GetBytes("HTTP/1.1 " + headers + "\r\n"))
            {
                remaining = size;
                offset = from;
                progress = step;
            }
            public override void Write(byte[] bytes, int start, int count)
            {
                string request = Encoding.ASCII.GetString(bytes, start, count);
                Check(offset == 0 ? !request.Contains("Range:") :
                    request.Contains("\r\nRange: bytes=" + offset + "-\r\nIf-Range: \"one\"\r\n"), "request range");
            }
            public override int Read(byte[] bytes, int start, int count)
            {
                if (Position < Length) return base.Read(bytes, start, count);
                Check(count <= 65536, "bounded buffer");
                int take = (int)Math.Min(count, remaining);
                Array.Clear(bytes, start, take);
                sent += take;
                remaining -= take;
                if (progress != null) progress(sent);
                return take;
            }
            public override int ReadByte()
            {
                if (Position < Length) return base.ReadByte();
                if (remaining == 0) return -1;
                remaining--;
                return 0;
            }
        }

        private static async Task Reject(Task<string> call)
        {
            try { await call; }
            catch (InvalidDataException) { return; }
            catch (IOException) { return; }
            throw new Exception("Expected download failure");
        }

        private static void CheckSpace(long size, string format, long free, bool accepted)
        {
            try { WebTools.CheckDownloadSpace(size, 0, free, format); }
            catch (IOException) { Check(!accepted, "unexpected filesystem refusal"); return; }
            catch (InvalidDataException) { Check(!accepted, "unexpected length refusal"); return; }
            Check(accepted, "unexpected space acceptance");
        }

        private static void Queue()
        {
            var first = new DownloadControl("", "1");
            var second = new DownloadControl("", "2");
            using (var entered = new ManualResetEventSlim())
            using (var stop = new CancellationTokenSource()) {
                var active = Task.Run(() => first.Run("first", stop.Token, token => {
                    first.Receiving(0, -1);
                    entered.Set();
                    token.WaitHandle.WaitOne(5000);
                    token.ThrowIfCancellationRequested();
                    return "";
                }));
                Check(entered.Wait(3000) && !first.Status.Contains("%"), "unknown progress");
                var waiting = Task.Run(() => second.Run("second", CancellationToken.None, token => "unexpected"));
                Check(SpinWait.SpinUntil(() => second.Status.Contains("전송 대기"), 2000), "queued");
                second.Cancel();
                try { waiting.GetAwaiter().GetResult(); throw new Exception("Expected queued cancellation"); }
                catch (IOException) { }
                first.Extend();
                Check(first.Status.Contains("120분"), "extension");
                first.Pause();
                Check(first.Paused && second.Run("third", CancellationToken.None, token => "ok") == "ok", "pause releases slot");
                first.Resume();
                stop.Cancel();
                try { active.GetAwaiter().GetResult(); throw new Exception("Expected stop"); }
                catch (OperationCanceledException) { }
            }
        }

        internal static async Task Run(string root)
        {
            long cap = 4096 * MiB;
            foreach (long size in new[] { 128 * MiB + 1, 2048 * MiB - 1, 2048 * MiB, 2048 * MiB + 1, cap })
                CheckSpace(size, "NTFS", cap, true);
            CheckSpace(cap + 1, "NTFS", cap + 1, false);
            CheckSpace(cap, "FAT32", cap, false);
            CheckSpace(cap - 1, "FAT32", cap, true);
            CheckSpace(250, "NTFS", 249, false);
            Queue();
            string dir = Directory.CreateDirectory(Path.Combine(root, "download-" + Guid.NewGuid().ToString("N"))).FullName;
            string account = Directory.CreateDirectory(Path.Combine(dir, "profile")).FullName;
            Func<Workspace> reopen = () => new Workspace(dir, null, r => true, s => { }) { Downloads = new DownloadControl(account, "case") };
            var work = reopen();
            var args = new Obj { { "path", "demo.bin" }, { "url", "https://example.org/file.bin" }, { "sha256", Zero601 } };
            string path = work.Resolve(args.Text("path"));
            CancellationToken stop = CancellationToken.None;
            Action<long> step = null;
            Func<string, long, long, Task<string>> fetch = (headers, size, from) =>
                WebTools.RunWith("web_download", args, work, stop, null, (u, token) => new Response(headers, size, from, step));

            bool large = Environment.GetEnvironmentVariable("MARU_CHECK_4GIB") == "1";
            long total = large ? cap : 601 * MiB, offset = large ? 2048 * MiB + 1 : 37 * MiB + 1;
            string digest = large ? Zero4GiB : Zero601;
            args["sha256"] = digest;
            var timer = Stopwatch.StartNew();
            using (var process = Process.GetCurrentProcess()) {
                long baseline = process.PrivateMemorySize64, peak = baseline;
                await Reject(fetch("200 OK\r\n" + Tag + "Content-Length: " + total + "\r\n", offset, 0));
                Check(!File.Exists(path) && Directory.GetFiles(dir, "*.part").Length == 1, "disconnect preserves partial");
                work = reopen();
                var pending = Json.Parse(work.Downloads.Pending()).Items("pending").Single();
                Check(pending.Number("bytes") == offset && pending.Text("url") == args.Text("url") &&
                    pending.Text("sha256") == digest && pending.Text("path") == "demo.bin", "recover pending");
                Check(!Json.Parse(new DownloadControl(account, "other").Pending()).Items("pending").Any(), "conversation isolation");
                step = n => {
                    if (n % (16 * MiB) != 0) return;
                    process.Refresh();
                    peak = Math.Max(peak, process.PrivateMemorySize64);
                };
                string range = "206 Partial Content\r\n" + Tag + "Content-Range: bytes " + offset + "-" + (total - 1) + "/" + total + "\r\n";
                Obj result = Json.Parse(await fetch(range + "Content-Length: " + (total - offset) + "\r\n", total - offset, offset));
                Check(result.Number("resumedFrom") == offset && result.Text("sha256") == digest &&
                    new FileInfo(path).Length == total && !Json.Parse(work.Downloads.Pending()).Items("pending").Any(), "resumed hash");
                Console.WriteLine("Download {4} MiB / interrupted at {0} bytes / {1} ms / sampled private delta {2:N1} MiB / zone {3}",
                    offset, timer.ElapsedMilliseconds, (peak - baseline) / (double)MiB, result.Value("internetZone"), total / MiB);
                File.Delete(path);
            }
            step = null;
            args.Remove("sha256");
            args["url"] = "https://example.org/file.bin?version=2";
            string whole = "200 OK\r\n" + Tag + "Content-Length: 6\r\n";
            string rest = "206 Partial Content\r\n" + Tag + "Content-Range: bytes 3-5/6\r\nContent-Length: 3\r\n";
            foreach (string broken in new[] { rest.Replace("one", "two"), rest.Replace("3-5", "2-5"),
                rest.Replace("3-5/6", "3-5/7"), rest.Replace("Length: 3", "Length: 4"), "416 Error\r\n" + Tag + "Content-Range: bytes */6\r\n" }) {
                await Reject(fetch(whole, 3, 0));
                Check(!work.Downloads.Pending().Contains("?version"), "query not persisted");
                await Reject(fetch(broken, 3, 3));
                Check(!File.Exists(path), "refuse changed or invalid source");
            }
            await Reject(fetch(whole, 7, 0));
            await Reject(fetch(whole.Replace("\"one\"", "W/\"one\""), 3, 0));
            Check(!Directory.EnumerateFiles(dir).Any(), "no weak or excess partial");
            await Reject(fetch(whole, 3, 0));
            Obj reset = Json.Parse(await fetch(whole.Replace("one", "two"), 6, 3));
            Check(reset.Number("resumedFrom") == 0 && new FileInfo(path).Length == 6, "200 reset");
            File.Delete(path);
            using (var cancellation = new CancellationTokenSource()) {
                stop = cancellation.Token;
                step = n => { if (n == 6) cancellation.Cancel(); };
                try { await fetch(whole, 6, 0); throw new Exception("Expected interruption"); }
                catch (OperationCanceledException) { }
                stop = CancellationToken.None;
                step = null;
            }
            Obj completed = Json.Parse(await fetch("416 Error\r\n" + Tag + "Content-Range: bytes */6\r\n", 0, 6));
            Check(completed.Number("resumedFrom") == 6 && new FileInfo(path).Length == 6, "416 validated complete");
            File.Delete(path);
            step = n => work.Downloads.Cancel();
            await Reject(fetch(whole, 6, 0));
            Check(!Directory.EnumerateFiles(dir).Any() && !Directory.EnumerateFiles(Path.Combine(account, "Downloads")).Any(), "cancel cleanup");
            step = null;
            await Reject(fetch(whole, 3, 0));
            string part = Directory.GetFiles(dir, "*.part").Single();
            File.WriteAllBytes(part, new byte[] { 1, 2, 3 });
            await Reject(fetch(rest, 3, 3));
            Check(File.ReadAllBytes(part)[0] == 1 && !File.Exists(path), "reject modified partial without touching it");
        }
    }
}
