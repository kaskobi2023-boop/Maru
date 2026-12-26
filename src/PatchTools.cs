using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static partial class PatchTools
    {
        private sealed class Receipt
        {
            internal string Original, Final, Digest;
        }

        // Model-supplied URLs and hashes are never accepted as a download receipt.
        private static readonly ConditionalWeakTable<Workspace, Dictionary<string, Receipt>> Receipts =
            new ConditionalWeakTable<Workspace, Dictionary<string, Receipt>>();

        internal static void Downloaded(Workspace work, string relative, Uri original, Uri final, string hash)
        {
            var files = Receipts.GetOrCreateValue(work);
            lock (files) {
                if (files.Count >= 64) files.Clear();
                files[relative] = new Receipt { Original = original.AbsoluteUri, Final = final.AbsoluteUri, Digest = hash };
            }
        }

        internal static bool IsReader(string name) { return name == "patch_inventory" || name == "patch_status"; }
        internal static bool IsTool(string name)
        {
            return IsReader(name) || name == "patch_assess" || name == "patch_verify" || name == "patch_install";
        }

        internal static Task<string> Run(string name, Obj args, Workspace work, CancellationToken cancel, Action beforeEffect)
        {
            return RunWith(name, args, work, cancel, beforeEffect, null);
        }

        internal static async Task<string> RunWith(string name, Obj args, Workspace work, CancellationToken cancel, Action beforeEffect,
            Func<Uri, CancellationToken, Stream> connect)
        {
            cancel.ThrowIfCancellationRequested();
            if (name == "patch_inventory") return await Task.Run(() => Inventory(args.Require("query"), cancel), cancel);
            if (name == "patch_status") return await Task.Run(() => Status(work.Resolve(args.Require("path")), cancel), cancel);
            if (!IsTool(name)) throw new InvalidDataException("알 수 없는 패치 도구입니다.");
            string product = args.Require("product").Trim(), bits = args.Require("bits").ToLowerInvariant(),
                kb = args.Text("kb").Trim().ToUpperInvariant();
            if (product.Length < 2 || product.Length > 100 || product.Any(Char.IsControl) ||
                (bits != "x86" && bits != "x64") || (kb != "" && !Regex.IsMatch(kb, @"^KB[0-9]{5,9}$")))
                throw new InvalidDataException("제품명, 앱 비트 수(x86/x64), KB 번호를 확인하세요.");
            bool install = name == "patch_install";
            string relative = name == "patch_assess" ? null : args.Require("path");
            var request = new Obj { { "url", args.Require("url") }, { "reason", args.Text("reason") } };
            string output = await (connect == null ? WebTools.Run("web_open", request, work, cancel, beforeEffect)
                : WebTools.RunWith("web_open", request, work, cancel, beforeEffect, connect));
            if (!output.StartsWith("{", StringComparison.Ordinal)) return output;
            Obj page = Json.Parse(output);
            var basis = Assess(page.Require("url"), "", page.Text("text"), product, bits, kb, true);
            if (relative == null) return Json.Encode(new { notice = page.Text("notice"), product, bits, kb, evidence = basis,
                links = page.Value("links"), next = page.Value("next") });
            var files = Receipts.GetOrCreateValue(work);
            Receipt receipt;
            lock (files) files.TryGetValue(relative, out receipt);
            var check = await Task.Run(() => Inspect(work.Resolve(relative), receipt, page, basis, product, bits, kb, cancel), cancel);
            if (!install || check.blocks.Count != 0)
                return Json.Encode(new { state = check.blocks.Count == 0 ? "verified" : "blocked", executed = false, check });
            string prerequisites = args.Require("prerequisites").Trim(), recovery = args.Require("recovery").Trim();
            if (!Prerequisites(prerequisites, check.target.updates) || recovery.Length < 4 || String.IsNullOrWhiteSpace(args.Text("reason")))
                throw new InvalidDataException("설치 요청 근거, 선행 조건 확인 결과와 복구 방법을 지정하세요.");
            if (beforeEffect != null) beforeEffect();
            cancel.ThrowIfCancellationRequested();
            if (!work.ReviewTool(new Review {
                Title = "Microsoft 패치 설치", IsCommand = true, Reason = args.Text("reason"), Path = work.Resolve(relative),
                After = check.target.name + " " + check.target.version + " " + bits + " · " + kb + " · " + check.publisher +
                    "\r\n" + basis.source + "\r\n" + check.finalUrl + "\r\nSHA-256 " + check.sha256 +
                    "\r\n" + check.reference + "\r\n선행 조건  " + prerequisites + "\r\n복구  " + recovery +
                    "\r\nWindows Installer · 자동 재시작 금지 · 시작 후 중지는 관찰만 중단합니다."
            })) return "사용자가 거절했습니다. 같은 작업을 다시 시도하거나 다른 방법으로 실행하지 마세요.";
            return await Task.Run(() => Install(work, relative, check, prerequisites, cancel, beforeEffect), cancel);
        }

        private sealed class Verification
        {
            public string requestedUrl { get; set; }
            public string finalUrl { get; set; }
            public string publisher { get; set; }
            public string sha256 { get; set; }
            public string reference { get; set; }
            public bool trusted { get; set; }
            public bool revocationChecked { get { return false; } }
            public Evidence evidence { get; set; }
            public ApplicationInfo target { get; set; }
            public string patchCode { get; set; }
            public List<string> blocks { get; set; }
        }

        internal static string Digest(Stream file, CancellationToken cancel)
        {
            using (var sha = SHA256.Create()) {
                byte[] buffer = new byte[65536];
                int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) != 0) {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, buffer, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        private static bool OfficialPage(string source)
        {
            Uri uri;
            return !Suspect(source) && Uri.TryCreate(source, UriKind.Absolute, out uri) &&
                uri.Host == "www.microsoft.com" && uri.IsDefaultPort &&
                Regex.IsMatch(uri.AbsolutePath, @"^/(?:[a-z]{2}-[a-z]{2}/)?download/details\.aspx$", RegexOptions.IgnoreCase) &&
                Regex.IsMatch(uri.Query, @"^\?id=[0-9]+$", RegexOptions.IgnoreCase);
        }

        internal static bool OfficialFile(string link, string name)
        {
            Uri uri;
            return !Suspect(link) && Uri.TryCreate(link, UriKind.Absolute, out uri) && uri.IsDefaultPort &&
                uri.Host == "download.microsoft.com" && uri.AbsolutePath.StartsWith("/download/", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(Uri.UnescapeDataString(uri.Segments.Last()), name, StringComparison.OrdinalIgnoreCase);
        }

        internal static string CompareReference(string text, string digest, bool unambiguous)
        {
            var values = Regex.Matches(text, @"(?i)\bSHA[\s-]?256\s*[:=]?\s*([a-f0-9]{64})\b");
            if (values.Count == 0 || !unambiguous) return "계산만 완료 · 해당 파일의 공식 기준값 미확인";
            return values.Count == 1 && values[0].Groups[1].Value.Equals(digest, StringComparison.OrdinalIgnoreCase)
                ? "공식 SHA-256 일치" : "공식 SHA-256 불일치 또는 여러 값";
        }

        private static Verification Inspect(string path, Receipt receipt, Obj page, Evidence basis, string product, string bits,
            string kb, CancellationToken cancel)
        {
            var blocks = new List<string>();
            var check = new Verification { evidence = basis, blocks = blocks };
            string name = Path.GetFileName(path);
            bool official = OfficialPage(basis.source);
            if (!official) blocks.Add("공식 Microsoft 다운로드 센터 원문 미확인");
            if (!basis.candidate || kb == "") blocks.Add("대상 제품, KB 또는 앱 비트 수 확인 필요");
            var links = page.Items("links").Select(x => x.Text("url")).ToArray();
            if (receipt == null) blocks.Add("현재 대화에서 이 경로의 다운로드 기록 없음");
            else {
                check.requestedUrl = receipt.Original;
                check.finalUrl = receipt.Final;
                if (!links.Contains(receipt.Original) || !OfficialFile(receipt.Original, name) || !OfficialFile(receipt.Final, name))
                    blocks.Add("원문 링크, 배포 도메인, 최종 주소 또는 파일명 불일치");
            }
            using (var file = File.OpenRead(path)) {
                check.sha256 = Digest(file, cancel);
                if (receipt != null && receipt.Digest != check.sha256) blocks.Add("다운로드 후 파일 변경");
                check.reference = CompareReference(page.Text("text"), check.sha256, official && receipt != null &&
                    links.Contains(receipt.Original) && links.Count(l => l.StartsWith("https://download.microsoft.com/", StringComparison.OrdinalIgnoreCase)) == 1 &&
                    page.Number("next") == -1);
                if (check.reference.Contains("불일치")) blocks.Add(check.reference);
                string publisher;
                check.trusted = WebTools.VerifySignature(path, out publisher) == 0;
                check.publisher = publisher;
                if (!check.trusted || publisher != "Microsoft Corporation") blocks.Add("신뢰된 Microsoft Corporation 서명 미확인");
                if (!name.EndsWith(".msp", StringComparison.OrdinalIgnoreCase))
                    blocks.Add("자동 설치는 Windows Installer MSP 패치만 지원합니다. 다른 형식은 별도 검토가 필요합니다.");
                if (blocks.Count > 0) return check;
                if (!ExtractKb(name).SequenceEqual(new[] { kb }) || !ExtractBits(name).SequenceEqual(new[] { bits }))
                    blocks.Add("파일명에서 KB 또는 비트 수 확인 불가");
                if (basis.support == "" || !SupportedWindows(basis.support, OsName()))
                    blocks.Add("원문에서 현재 Windows 지원 여부 미확인");
                if (blocks.Count > 0) return check;
                var apps = Applications(Canon(product).Split(' ')[0], blocks, cancel)
                    .Where(a => a.productCode != null && a.bits == bits && ProductMatches(product, a.name)).ToArray();
                if (apps.Length != 1) blocks.Add("일치하는 시스템 MSI 제품을 하나로 특정할 수 없음");
                else {
                    check.target = apps[0];
                    if (String.IsNullOrWhiteSpace(check.target.language) || String.IsNullOrWhiteSpace(check.target.version) ||
                        !check.target.updatesComplete) blocks.Add("기존 제품 버전, 언어 또는 패치 목록 미확인");
                    if (check.target.updates != null && check.target.updates.SelectMany(ExtractKb).Contains(kb))
                        blocks.Add("이미 같은 KB 적용됨");
                    check.patchCode = PatchCode(path);
                    if (check.patchCode == "" || !Applicable(path, check))
                        blocks.Add("이미 등록됐거나 Windows Installer에서 적용 조건 미확인");
                }
            }
            return check;
        }

        private static bool SupportedWindows(string support, string current)
        {
            string name = WindowsName.Match(current).Value;
            return name != "" && WindowsName.Matches(support).Cast<Match>().Any(x => Canon(x.Value) == Canon(name));
        }
    }
}
