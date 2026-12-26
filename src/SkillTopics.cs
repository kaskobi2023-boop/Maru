using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Built-ins are immutable assembly resources. The two indexes are separate from the bodies.
    // Only the build-produced index may map a name to an assembly resource.
    internal sealed class SkillTopic
    {
        internal readonly string Name, Reference, Title, Keywords;
        private readonly string resource, terms, heading;
        private static readonly Lazy<SkillTopic[]> index = new Lazy<SkillTopic[]>(Load);
        internal static bool IndexLoaded { get { return index.IsValueCreated; } }
        internal static IEnumerable<SkillTopic> All { get { return index.Value; } }

        internal static StreamReader Open(string resource)
        {
            var stream = typeof(SkillTopic).Assembly.GetManifestResourceStream(resource);
            if (stream == null) throw new InvalidDataException("내장 스킬 자료가 누락되었습니다.");
            return new StreamReader(stream, new UTF8Encoding(false, true));
        }
        private SkillTopic(string[] row)
        {
            Name = row[0];
            Reference = row[1];
            Title = row[2];
            Keywords = row[3];
            resource = "article." + Name + "." + Reference.Substring("references/".Length);
            heading = Normalize(Title);
            terms = Normalize(Keywords + " " + Name + " " + Reference.Substring("references/".Length));
        }
        public override string ToString() { return Title; }

        private static SkillTopic[] Load()
        {
            var rows = new List<SkillTopic>();
            using (var r = Open("topic-index")) {
                string line;
                while ((line = r.ReadLine()) != null) {
                    string[] row = line.Split('\t');
                    if (row.Length != 4 || !Regex.IsMatch(row[1], @"\Areferences/[a-z0-9-]+\.md\z"))
                        throw new InvalidDataException("내장 자료 색인 오류");
                    rows.Add(new SkillTopic(row));
                }
            }
            return rows.ToArray();
        }

        internal string Read()
        {
            using (var r = Open(resource)) {
                if (r.ReadLine() != "# " + Title) throw new InvalidDataException("참고 자료 제목이 다릅니다.");
                string line;
                do { line = r.ReadLine(); } while (line == "");
                if (line == null || !line.StartsWith("검색어", StringComparison.Ordinal))
                    throw new InvalidDataException("참고 자료의 검색어를 확인하세요.");
                return "# " + Title + "\n\n" + r.ReadToEnd().Replace("\r\n", "\n").Trim();
            }
        }

        private static string Normalize(string value)
        {
            return Regex.Replace(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[^\p{L}\p{Nd}_+.]+", " ").Trim();
        }

        private int Rank(string[] keys)
        {
            int points = 0;
            foreach (var key in keys) {
                bool title = heading.IndexOf(key, StringComparison.Ordinal) >= 0;
                bool term = terms.IndexOf(key, StringComparison.Ordinal) >= 0;
                // Never substitute an unrelated article just because a generic product name matched.
                if (!title && !term) return 0;
                points += (title ? 5 : 0) + (term ? 3 : 0);
            }
            return points;
        }

        internal static IEnumerable<SkillTopic> Match(string query, IEnumerable<string> names)
        {
            var enabled = new HashSet<string>(names, StringComparer.Ordinal);
            var topics = All.Where(t => enabled.Contains(t.Name));
            if (String.IsNullOrWhiteSpace(query)) return topics;
            string[] keys = Normalize(query).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            if (keys.Length == 0) return Enumerable.Empty<SkillTopic>();
            return topics.Select(t => new { topic = t, score = t.Rank(keys) }).Where(t => t.score > 0)
                .OrderByDescending(t => t.score).Select(t => t.topic);
        }
    }

    internal sealed partial class MaruLibrary
    {
        internal string Find(Obj args)
        {
            string query = args.Require("query").Trim();
            if (query.Length < 1 || query.Length > 120 || query.Any(Char.IsControl))
                throw new InvalidDataException("제품명·오류 코드 등 짧은 검색어를 입력하세요.");
            var hits = SkillTopic.Match(query, Active.Where(e => e.Embedded).Select(e => e.Name)).Take(6).ToArray();
            var result = new Obj {
                { "matches", hits.Take(5).Select(t => new { name = t.Name, reference = t.Reference, title = t.Title }).ToArray() },
                { "more", hits.Length > 5 }
            };
            if (UseCases && Cases.Any(c => c.Matches(query))) result["case_search_available"] = true;
            return Json.Encode(result);
        }
    }
}
