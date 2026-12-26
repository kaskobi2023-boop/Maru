using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    // A preview is tied to one commit. Never follow fetch URLs supplied by a document or response.
    internal sealed class SkillImportSource
    {
        internal const string Example = "https://github.com/microsoft/skills/blob/main/.github/skills/microsoft-docs/SKILL.md";
        private const string Web = "https://github.com/";
        private const string Api = "https://api.github.com/repos/";
        private const string Raw = "https://raw.githubusercontent.com/";
        private const int MaxBytes = 65536;
        private readonly string document, license, repository, sha, path;
        internal string Original { get { return document; } }
        private readonly string[] choices;
        internal string[] Choices { get { return (string[])choices.Clone(); } }

        private SkillImportSource(string repository, string sha, string path, string document, string license)
        {
            this.repository = repository;
            this.sha = sha;
            this.path = path;
            this.document = document;
            this.license = license;
            // Relative paths in Markdown links, inline code or plain text. No URL decoding or traversal.
            choices = Regex.Matches(document,
                @"(?:^|[\s(\x60""'])(?:\./)?(references/[a-zA-Z0-9._/-]{1,180}\.(?:md|txt))(?=$|[\s)#\x60""',])")
                .Cast<Match>().Select(m => m.Groups[1].Value).Where(SafePath)
                .Distinct(StringComparer.Ordinal).Take(64).ToArray();
        }

        private static bool SafePath(string value)
        {
            return !Regex.IsMatch(value, @"(?i)(?:gh[pousr]_|github_pat_|sk-[a-z0-9]{16}|(?:[0-9]{1,3}\.){3}[0-9]{1,3})") &&
                value.Split('/').All(s => Regex.IsMatch(s, @"\A[A-Za-z0-9_.-]{1,100}\z") &&
                    !s.EndsWith(".", StringComparison.Ordinal) && !s.Contains(".."));
        }

        internal static HttpClient Client()
        {
            return new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            });
        }

        internal static async Task<SkillImportSource> Load(HttpClient client, string url, CancellationToken cancel)
        {
            if (String.IsNullOrEmpty(url) || url.Length > 512 || !url.StartsWith(Web, StringComparison.Ordinal) ||
                !url.EndsWith("/SKILL.md", StringComparison.Ordinal) || !SafePath(url.Substring(Web.Length)))
                throw new InvalidDataException("공개 GitHub의 SKILL.md 파일 주소를 입력하세요. 쿼리와 인증 정보는 허용되지 않습니다.");
            string[] parts = url.Substring(Web.Length).Split('/');
            if (parts.Length < 5 || parts[2] != "blob" || !Regex.IsMatch(parts[0], @"^[A-Za-z0-9-]{1,39}$"))
                throw new InvalidDataException("주소 형식은 https://github.com/소유자/저장소/blob/브랜치/경로/SKILL.md 입니다.");
            string repository = parts[0] + "/" + parts[1], revision = parts[3], path = String.Join("/", parts.Skip(4));
            string sha = (await Get(client, Api + repository + "/commits/" + revision, "application/vnd.github.sha",
                "커밋", cancel).ConfigureAwait(false)).Trim();
            if (!Regex.IsMatch(sha, @"\A[0-9a-f]{40}\z") || (Regex.IsMatch(revision, @"^[0-9a-fA-F]{40}$") &&
                !sha.Equals(revision, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("고정할 GitHub 커밋을 확인하지 못했습니다.");
            string document = await Get(client, Raw + repository + "/" + sha + "/" + path, "text/plain",
                "SKILL.md", cancel).ConfigureAwait(false);
            SkillEntry.Parse(document);
            string license = await Get(client, Api + repository + "/license?ref=" + sha, "application/vnd.github.raw+json",
                "저장소 라이선스", cancel).ConfigureAwait(false);
            return new SkillImportSource(repository, sha, path, document, license);
        }

        internal async Task<SkillEntry> Preview(HttpClient client, string[] selection, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (selection.Length > 4 || selection.Distinct().Count() != selection.Length || selection.Except(choices).Any())
                throw new InvalidDataException("목록에 있는 참고 자료를 최대 4개까지 선택하세요.");
            var entry = SkillEntry.Parse(document);
            entry.Source = Web + repository + "/blob/" + sha + "/" + path;
            entry.Version = sha;
            entry.License = license;
            string folder = Raw + repository + "/" + sha + "/" + path.Substring(0, path.LastIndexOf('/') + 1);
            foreach (string item in selection) {
                string text = await Get(client, folder + item, "text/plain", "참고 자료", cancel).ConfigureAwait(false);
                entry.References.Add(item, text);
            }
            return entry;
        }

        private static async Task<string> Get(HttpClient client, string url, string accept, string label, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (var request = new HttpRequestMessage(HttpMethod.Get, url)) {
                request.Headers.UserAgent.ParseAdd("Maru/1.4.3");
                request.Headers.Accept.ParseAdd(accept);
                using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false)) {
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new IOException(label + " 조회에 실패했습니다 (GitHub HTTP " + (int)response.StatusCode + ").");
                    if (response.Content == null || response.Content.Headers.ContentLength > MaxBytes)
                        throw new InvalidDataException(label + " 응답이 없거나 64 KiB를 넘었습니다.");
                    var type = response.Content.Headers.ContentType;
                    if (type != null && (type.MediaType == "application/json" || type.MediaType == "text/html"))
                        throw new InvalidDataException(label + " 텍스트를 확인할 수 없습니다.");
                    var bytes = new byte[MaxBytes + 1];
                    int total = 0;
                    using (cancel.Register(response.Dispose))
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false)) {
                        while (total < bytes.Length) {
                            int n = await stream.ReadAsync(bytes, total, bytes.Length - total, cancel).ConfigureAwait(false);
                            if (n == 0) break;
                            total += n;
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    long? expected = response.Content.Headers.ContentLength;
                    if (total > MaxBytes || (expected.HasValue && expected.Value != total))
                        throw new InvalidDataException(label + " 응답이 불완전하거나 64 KiB를 넘었습니다.");
                    string text;
                    try { text = new UTF8Encoding(false, true).GetString(bytes, 0, total).TrimStart('\uFEFF'); }
                    catch (DecoderFallbackException) { throw new InvalidDataException(label + " 파일이 UTF-8 텍스트가 아닙니다."); }
                    if (String.IsNullOrWhiteSpace(text) || Regex.IsMatch(text, @"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069]") ||
                        text.StartsWith("version https://git-lfs.github.com/spec/", StringComparison.Ordinal))
                        throw new InvalidDataException(label + "에 빈 내용, 제어 문자 또는 대용량 파일 포인터가 있습니다.");
                    return text.Replace("\r\n", "\n").Replace('\r', '\n');
                }
            }
        }
    }
}
