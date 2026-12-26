using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Maru
{
    internal static partial class LearnTools
    {
        // Reject suspect input as a whole. Never send a guess at a redacted search or URL.
        private static bool Suspect(string input, string pattern)
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        private static bool PrivateData(string input)
        {
            if (Suspect(input, @"환자|성명|주민\s*(?:번호|등록)|주번|진료|의무기록|차트\s*번호|병록|생년월일|전화번호|연락처|이메일|암호화키|비밀번호|계정명|사용자명|토큰|사번|내부망|호스트명|컴퓨터명|비공개|기밀|문서\s*원문|로그\s*덤프") ||
                Suspect(input, @"(?<![가-힣])[김이박최정강조윤장임한오서신권황안송전홍유고문양손배백허남심][길민지영철수희준미현상진성동은유태서재경혜][동수희철지영진민훈준현정우연윤원호은아](?![가-힣])") ||
                Suspect(input, @"\b(?:patient\w*|mrn|ssn|dob|credential\w*|bearer|cookie|authorization|passwd|password|pwd|secret|api[-_ ]?key|(?:access|refresh|id)?[-_ ]?token|user(?:name|id)?|login|account|hostname|localhost|intranet)\b") ||
                Suspect(input, @"(?:^|[^a-z0-9])(?:sk-|gh[pousr]_|github_pat_|eyJ[a-z0-9_-]{5}|AKIA[A-Z0-9]{12}|(?:secret|token|password|private|patient)[_-])|[a-z0-9_]{24,}|(?:[a-f0-9]{4,}-){3}[a-f0-9]{4,}"))
                return true;

            // Numeric identifiers, telephone numbers, dotted IPv4, dates and MAC addresses.
            string numbers = Regex.Replace(input, @"\b[1-9]\d?\.\d{1,2}\.\d{4,5}(?:\.\d{1,5})?\b", " ");
            if (Suspect(numbers, @"(?<![a-z0-9])(?:\d[ .()-]*){9,}|\d{6}[- ]?\d{7}|(?:\d{1,3}\s*\.\s*){3}\d{1,3}(?!\d)|(?:19|20)\d\d[-.]\d\d?[-.]\d\d?\b|(?:[a-f0-9]{2}-){5}[a-f0-9]{2}"))
                return true;

            // Single-label workstation/server names are common in Windows error messages.
            if (Suspect(input, @"\b(?:desktop|laptop|workstation|server|host|pc|emr|pacs|his|sql|db|srv|svr|nas|ws|dc|corp|internal|intra)[-_]?[a-z]*\d+[a-z0-9_-]*\b|\b(?:desktop|laptop|intra|corp|internal|srv|svr|host|emr|pacs|pc)[-_][a-z0-9_-]+|\b[a-z0-9]+[-_](?:pc|srv|svr|ws|db|server|emr|pacs)\d*\b"))
                return true;
            foreach (string local in new[] { Environment.MachineName, Environment.UserName }) {
                if (local.Length > 1 && Suspect(input, @"(?<![a-z0-9])" + Regex.Escape(local) + @"(?![a-z0-9])")) return true;
            }
            return false;
        }

        internal static void CheckPublicQuery(string query)
        {
            const string refusal = "외부 검색에는 공개 제품명·버전·오류 코드만 사용하세요. 개인정보, 주소, 파일명, 계정, 로그 등은 제외하세요.";
            if (String.IsNullOrWhiteSpace(query) || query.Length > 400 ||
                Suspect(query, @"[^a-z0-9가-힣 .,_+#&'""():-]") || Regex.Matches(query, @"\S+").Count > 32 || PrivateData(query))
                throw new InvalidDataException(refusal);
            // Permit public site filters and diagnostic file types while rejecting arbitrary dotted names.
            string text = Regex.Replace(query,
                @"(?i)(?:^| )site:(?:[a-z0-9-]+\.)*(?:microsoft\.com|windows\.net|adobe\.com|github\.com|google\.com|oracle\.com)(?= |$)", " ");
            text = Regex.Replace(text, @"(?i)\b(?:asp\.net|vb\.net|microsoft\.ace\.oledb|microsoft\.jet\.oledb)\b|\.(?:dll|ocx|exe|sys|msi|msp|cat|inf|cab|msu)\b", " ");
            if (Suspect(text, @":|[a-z0-9가-힣_-]\.\s*[a-z가-힣]|[a-z가-힣_-]\.\d+\.[a-z가-힣]"))
                throw new InvalidDataException(refusal);
        }

        private static void CheckLearnUrl(string url)
        {
            const string prefix = "https://learn.microsoft.com/";
            const string refusal = "쿼리·인증 정보·조각 식별자 없는 Microsoft Learn 공개 문서 주소만 사용할 수 있습니다.";
            if (url.Length > 512 || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(refusal);
            string path = url.Substring(prefix.Length);
            // Validate raw input before any URI parser can normalize slashes, dot segments or escapes.
            if (!Regex.IsMatch(path, @"\A(?:[a-zA-Z]{2}-[a-zA-Z]{2}/)?[a-zA-Z0-9_-]+(?:/[a-zA-Z0-9_-]+(?:\.[a-zA-Z0-9_-]+)*)+/?\z") ||
                Suspect(path, @"^(?:[a-z]{2}-[a-z]{2}/)?(?:api|users|profile|answers|search|credentials|collections|auth|signin|redirect)(?:/|$)|\.(?:local|lan|corp|internal|com|org|net|kr|xlsx?|docx?|pptx?|log)(?:/|$)") ||
                PrivateData(path))
                throw new InvalidDataException(refusal);
        }
    }
}
