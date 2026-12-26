using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class PatchChecks
    {
        private static void Check(bool passed, string label)
        {
            Checks.Assert(passed, "Patch " + label);
        }

        private sealed class Page : MemoryStream
        {
            internal Page(string html) : base(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n\r\n" + html)) { }
            public override void Write(byte[] buffer, int offset, int count) { }
        }

        internal static async Task Run(string root)
        {
            const string site = "https://www.microsoft.com/ko-kr/download/details.aspx?id=";
            const string correct = "Microsoft Office 2010 서비스 팩 2 32비트 (KB2687455)";
            const string wrong = "Microsoft Office 2010 SP2 64-bit (KB2687455)";
            const string other = "Microsoft Office 2010 Filter Pack 32-bit (KB2687447)";
            const string support = " 지원되는 운영 체제 Windows 7 x64";
            const string query = "Office 2010 SP2 32-bit KB2687455 site:microsoft.com";
            Func<string, string, PatchTools.Evidence> assess = (id, title) =>
                PatchTools.Assess(site + id, "", title + support, "Office 2010", "x86", "KB2687455", true);
            var rows = new[] { assess("39647", wrong), assess("39671", other), assess("39667", correct) };
            Check(rows[0].rejected.Any(x => x.Contains("비트")), "x64 Office");
            Check(rows[1].rejected.Any(x => x.Contains("제품")) && rows[1].rejected.Any(x => x.Contains("KB")), "Filter Pack");
            Check(rows.Single(x => x.candidate).source == site + "39667", "32-bit Office on 64-bit OS");
            Check(assess("39667", correct.Replace("2010", "2010용")).candidate, "Korean product suffix");
            Check(PatchTools.Suspect("https://aka.ms/vs/17/release/vc_redist.x86.exe%20extra") &&
                !PatchTools.Suspect("https://aka.ms/vs/17/release/vc_redist.x86.exe?a=1%20b"), "do not rewrite valid query");
            Check(rows[2].support.Contains("x64") && rows[2].bits.Single() == "x86", "do not infer product bitness from OS");
            Check(!PatchTools.Usable(query, "Office 2010", correct, site + "39667"), "snippet cannot supply exact KB");
            Check(PatchTools.Suspect(site + "39667%22") && PatchTools.Suspect(site + "39667junk") &&
                PatchTools.Suspect(site + "39667&id=39647"), "malformed ids");
            Check(!PatchTools.Suspect("https://drive.google.com/open?id=Az_0-x&x=1") &&
                PatchTools.Suspect("https://drive.google.com/open?id=Az_0-x%22"), "google id");
            Check(PatchTools.UrlKey(site + "39667#file") == site + "39667" &&
                PatchTools.UrlKey(site + "39667&sig=A+Z%2f") == site + "39667&sig=A+Z%2f", "preserve query");

            string folder = Directory.CreateDirectory(Path.Combine(root, "patch-ms")).FullName;
            int reviews = 0, requests = 0;
            bool allow = true;
            var work = new Workspace(folder, null, review => {
                Check(review.IsCommand && review.Title != "Microsoft 패치 설치", "no install request for invalid files");
                reviews++;
                return allow;
            }, s => { });
            var args = new Obj { { "query", query }, { "engine", "duck" }, { "reason", "patch checks" } };
            string host = "", html = "<a class='result-link' href='" + site + "39647'>" + wrong +
                "</a><a class='result-link' href='" + site + "39671'>" + other + "</a>";
            Func<Uri, CancellationToken, Stream> connect = (uri, token) => {
                requests++; host = uri.Host; return new Page(html);
            };
            Func<Task<string>> search = () => WebTools.RunWith("web_search", args, work, CancellationToken.None, null, connect);
            var first = Json.Parse(await search());
            Check(first.Number("count") == 2 && first.Number("usable") == 0 && host == "lite.duckduckgo.com" &&
                requests == 1 && first.Text("query") == query, "T04 all wrong, no implicit retry");
            args["engine"] = "bing";
            args["query"] = "KB2687455 32비트";
            html = "<h2><a href='" + site + "39667'>" + correct + "</a></h2><h2><a href='" + site + "39667#more'>" + correct + "</a></h2>";
            var second = Json.Parse(await search());
            Check(second.Number("usable") == 1 && second.Number("count") == 1 && host == "www.bing.com" && requests == 2,
                "T04 targeted alternate engine, deduplication");

            const string name = "office-kb2687455-x86.msp";
            const string url = "https://download.microsoft.com/download/test/" + name;
            html = "<h1>" + correct + "</h1><p>" + support + "</p><a href='" + url + "'>download</a>";
            args = new Obj { { "url", site + "39667" }, { "product", "Office 2010" }, { "bits", "x86" },
                { "kb", "KB2687455" }, { "path", name }, { "reason", "offline test" } };
            Func<string, Task<string>> run = tool => PatchTools.RunWith(tool, args, work, CancellationToken.None, null, connect);
            Check((await run("patch_assess")).Contains("\"candidate\":true"), "original text");
            Check(PatchTools.OfficialFile(url, name) && !PatchTools.OfficialFile(url + ".exe", name) &&
                !PatchTools.OfficialFile(url.Replace(".com/", ".com.example/"), name), "domain and filename");
            File.WriteAllText(work.Resolve(name), "abc", new UTF8Encoding(false));
            string sha = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
            Check(PatchTools.CompareReference("SHA-256: " + sha, sha, true).EndsWith(" 일치") &&
                PatchTools.CompareReference("", sha, true).Contains("미확인") &&
                PatchTools.CompareReference("SHA-256: " + sha, new string('0', 64), true).Contains("불일치"), "hash provenance");
            Check((await run("patch_verify")).Contains("다운로드 기록 없음"), "no invented origin");
            PatchTools.Downloaded(work, name, new Uri(url), new Uri(url), sha);
            string result = await run("patch_install");
            Check(Json.Parse(result).Text("state") == "blocked" && result.Contains(sha) && result.Contains("서명 미확인"),
                "reject unsigned before Windows Installer");
            File.AppendAllText(work.Resolve(name), "modified");
            Check((await run("patch_install")).Contains("다운로드 후 파일 변경"), "file changed");
            allow = false;
            Check((await run("patch_install")).Contains("거절") && reviews == requests + 1, "no request after denial");
            Check(PatchTools.IsReader("patch_status") && PatchTools.IsReader("patch_inventory") &&
                !PatchTools.IsReader("patch_install") && !PatchTools.IsReader("patch_verify"), "read-only boundaries");
            Check(PatchTools.Prerequisites("KB123456", new[] { "Update (KB123456)" }) &&
                !PatchTools.Prerequisites("KB123456,KB999999", new[] { "Update (KB123456)" }), "prerequisite check");

            string marker = Path.Combine(folder, "test-receipt");
            string app = Path.Combine(folder, "test-app.version");
            File.WriteAllText(app, "1.0");
            int runs = 0;
            Func<string, int, Obj> simulate = (file, code) => Json.Parse(PatchTools.InstallOnce(file, "test-product", "test-patch",
                File.ReadAllText(app), () => {
                    runs++;
                    if (code < 0) throw new OperationCanceledException();
                    File.WriteAllText(app, "1.1");
                    File.WriteAllText(file + ".log", "Return value 1");
                    return code;
                }, () => File.ReadAllText(app), () => "1"));
            try { simulate(marker, -1); } catch (OperationCanceledException) { }
            Check(simulate(marker, 0).Text("state") == "blocked" && runs == 1 && !File.Exists(marker + ".result"),
                "T06 no replay after interruption");
            var complete = simulate(marker + "-ok", 0);
            Check(complete.Text("state") == "completed" && complete.Text("symptom").Contains("미검증") &&
                complete.Text("before") == "1.0" && complete.Text("after") == "1.1" && complete.Text("log") == "Return value 1",
                "T06 symptom independent of simulated installation and version change");
            Check(simulate(marker + "-restart", 3010).Text("state") == "reboot_required", "T06 pending restart");
            Check(Json.Parse(PatchTools.Outcome(null, "1", "1", "", "")).Text("state") == "unknown", "T06 interrupted");
            Check(Json.Parse(PatchTools.Outcome(0, "1", "1", "", "")).Text("state") == "unconfirmed", "zero alone not success");
        }
    }
}
