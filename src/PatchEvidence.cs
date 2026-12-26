using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Maru
{
    internal static partial class PatchTools
    {
        private static Regex Expression(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
        }

        private static readonly Regex Knowledge = Expression(@"(?<![a-z0-9])KB[\s\-]?([0-9]{5,9})(?![0-9])");
        private static readonly Regex Bits = Expression(@"(?<![a-z0-9])(?:(x86|i386|32[\s\-]?(?:bit|비트))|(x64|amd64|64[\s\-]?(?:bit|비트))|(arm64))(?![a-z0-9])");
        private static readonly Regex ProductName = Expression(@"(?<![a-z])(?:office|오피스|excel|엑셀|word|워드|powerpoint|파워포인트|visual\s*c\+\+)(?:\s*(?:20[0-9]{2}|365))?(?![a-z0-9])");
        private static readonly Regex Components = Expression(@"filter\s*pack|필터\s*팩|language\s*pack|언어\s*팩|viewer|뷰어|proofing\s*tools|교정\s*도구|compatibility\s*pack|호환\s*기능\s*팩|sharepoint|project\s*20|visio");
        private static readonly Regex Supports = Expression(@"(?:supported operating systems?|system requirements?|지원되는 운영 체제|지원 운영 체제|시스템 요구 사항|지원되는 운영체제).{0,360}");
        private static readonly Regex ProductYear = Expression(@"20[0-9]{2}|365");
        private static readonly Regex WindowsName = Expression(@"(?:windows|윈도우)\s*(?:11|10|8\.1|8|7|vista|xp)(?![0-9])");
        private static readonly Regex Broken = Expression(@"(?:%22|%27|%3c|%3e|%5c|&(?:amp|quot|lt|gt);|[""'<>\s\\]|%(?![a-f0-9]{2})|[.,;:!)}\]]$)");
        private static readonly Regex DownloadId = Expression(@"(?:^|[?&])id=([0-9]+)(?:&|$)");
        private static readonly Regex FileGarbage = Expression(@"\.(?:exe|msi|msp|msu|cab|zip)(?:%[0-9a-f]{2}|[^\w./-])");

        internal static string UrlKey(string url)
        {
            // Strip only document fragments. The path and entire query may identify (or sign) the package.
            int hash = url.IndexOf('#');
            return hash < 0 ? url : url.Substring(0, hash);
        }

        internal static bool Suspect(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https" || uri.UserInfo != "" ||
                Broken.IsMatch(UrlKey(url)) || FileGarbage.IsMatch(uri.AbsolutePath)) return true;
            if ((uri.Host == "www.microsoft.com" || uri.Host == "microsoft.com") &&
                uri.AbsolutePath.EndsWith("/download/details.aspx", StringComparison.OrdinalIgnoreCase))
                return !DownloadId.IsMatch(uri.Query) || Regex.Matches(uri.Query, @"[?&]id=", RegexOptions.IgnoreCase).Count != 1;
            if ((uri.Host == "drive.google.com" || uri.Host == "docs.google.com") &&
                Regex.IsMatch(uri.Query, @"(?i)[?&]id="))
                return !Regex.IsMatch(uri.Query, @"(?i)[?&]id=[a-z0-9_-]+(?:&|$)") ||
                    Regex.Matches(uri.Query, @"[?&]id=", RegexOptions.IgnoreCase).Count != 1;
            return false;
        }

        private static string Canon(string text)
        {
            return Regex.Replace(text.ToLowerInvariant().Replace("오피스", "office").Replace("엑셀", "excel")
                .Replace("워드", "word").Replace("파워포인트", "powerpoint").Replace("윈도우", "windows")
                .Replace("microsoft", "").Replace("c++", "cpp").Replace("용 ", " "), @"[^\p{L}\p{N}]+", " ").Trim();
        }

        private static bool ProductMatches(string target, string text)
        {
            string expected = Canon(target), observed = Canon(text);
            if (expected.Length == 0 || (Components.IsMatch(text) && !Components.IsMatch(target))) return false;
            if ((" " + observed + " ").Contains(" " + expected + " ")) return true;
            // Installed editions often insert "Professional Plus" between Office and its year.
            string year = ProductYear.Match(expected).Value;
            return year.Length > 0 && expected == "office " + year &&
                Regex.IsMatch(observed, @"\boffice (?:professional plus |professional |standard |home and business |home and student )?" + year + @"\b");
        }

        private static string[] ExtractBits(string text)
        {
            return Bits.Matches(text).Cast<Match>().Select(m => m.Groups[1].Success ? "x86" :
                m.Groups[2].Success ? "x64" : "arm64").Distinct().ToArray();
        }

        private static string[] ExtractKb(string text)
        {
            return Knowledge.Matches(text).Cast<Match>().Select(m => "KB" + m.Groups[1].Value).Distinct().Take(12).ToArray();
        }

        internal sealed class Evidence
        {
            public string source { get; set; }
            public string excerpt { get; set; }
            public string[] kb { get; set; }
            public string[] bits { get; set; }
            public string support { get; set; }
            public string[] missing { get; set; }
            public string[] rejected { get; set; }
            public bool candidate { get; set; }
            public string basis { get; set; }
        }

        internal static Evidence Assess(string url, string title, string body, string product, string bits, string kb, bool original)
        {
            var missing = new List<string>();
            var rejected = new List<string>();
            // The title is a lead only. Do not borrow architecture from a list of supported OSes.
            Match environment = Supports.Match(original ? body : "");
            string sample = original ? body.Substring(0, Math.Min(360, environment.Success ? environment.Index : body.Length)) : title;
            string[] ids = ExtractKb(sample), machines = ExtractBits(sample);
            string support = environment.Value;
            if (Suspect(url)) rejected.Add("주소 형식 의심 · 원문에서 재확인");
            if (product != "" && !ProductMatches(product, sample)) {
                if (ProductName.IsMatch(sample) || Components.IsMatch(sample) || WindowsName.IsMatch(sample))
                    rejected.Add("제품 불일치 · 대상 " + product);
                else missing.Add("제품 " + product);
            }
            if (bits != "") {
                if (machines.Length == 0) missing.Add("앱 비트 수");
                else if (!machines.Contains(bits)) rejected.Add("비트 수 불일치 · 대상 " + bits);
                else if (machines.Length != 1) missing.Add("배포 파일별 비트 수");
            }
            if (kb != "") {
                if (ids.Length == 0) missing.Add(kb);
                else if (!ids.Contains(kb)) rejected.Add("KB 불일치 · 대상 " + kb);
                else if (ids.Length > 1) missing.Add("배포 파일별 KB");
            }
            bool candidate = missing.Count == 0 && rejected.Count == 0;
            if (original && support == "") missing.Add("지원 환경");
            if (original && ids.Length == 0 && kb == "") missing.Add("KB");
            return new Evidence { source = url, excerpt = sample, kb = ids, bits = machines, support = support,
                candidate = candidate, missing = missing.ToArray(), rejected = rejected.ToArray(),
                basis = original ? "원문 일부 · 제품 후보만 판별, 설치 조건 별도 확인" : "검색 제목 · 원문 확인 필요" };
        }

        internal static Evidence SearchEvidence(string query, string title, string summary, string target)
        {
            string product = ProductName.Match(query).Value;
            if (product == "") product = WindowsName.Match(query).Value;
            string[] requestedBits = ExtractBits(query), ids = ExtractKb(query);
            return Assess(target, title, summary, product, requestedBits.Length == 1 ? requestedBits[0] : "",
                ids.Length == 1 ? ids[0] : "", false);
        }

        internal static bool Usable(string query, string title, string summary, string target)
        {
            return SearchEvidence(query, title, summary, target).candidate;
        }
    }
}
