using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Maru
{
    internal sealed partial class LibraryDialog
    {
        private ComboBox topicScope;
        private TextBox topicQuery, articlePreview;
        private Label topicSummary;
        private ListBox topicList;
        private Button useArticle;
        private bool changingScope;
        private static readonly string AllTopics = "스킬 전체";

        private void ShowTopics(TabPage page, string name)
        {
            if (topicScope == null) {
                var grid = Stack(34, 38, 0, 44);
                grid.Controls.Add(Ui.Label("오류 코드, 증상, 파일명으로 검색하세요. 이 화면에서는 인터넷 연결이나 모델 사용량이 필요하지 않습니다."));
                var filters = Ui.Grid(3, 1);
                filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
                filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
                topicScope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "스킬 선택" };
                topicScope.Items.Add(AllTopics);
                foreach (var entry in data.Skills.Where(e => e.Embedded)) topicScope.Items.Add(entry.Name);
                topicQuery = new TextBox { Name = "topicQuery", Dock = DockStyle.Fill, MaxLength = 120, AccessibleName = "오류 코드 또는 증상 검색" };
                filters.Controls.Add(topicScope);
                filters.Controls.Add(Ui.Label("검색"));
                filters.Controls.Add(topicQuery);
                grid.Controls.Add(filters);
                var panes = Ui.Grid(2, 1);
                panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
                panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
                topicList = new ListBox { Name = "topicList", Dock = DockStyle.Fill, IntegralHeight = false,
                    HorizontalScrollbar = true, AccessibleName = "참고 자료 목록" };
                articlePreview = new TextBox { Name = "articlePreview", ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                    Dock = DockStyle.Fill, BackColor = Color.White, ForeColor = Design.Ink, AccessibleName = "자료 본문과 근거" };
                panes.Controls.Add(topicList);
                panes.Controls.Add(articlePreview);
                grid.Controls.Add(panes);
                var bottom = Ui.Grid(2, 1);
                bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 182));
                topicSummary = Ui.Label("");
                topicSummary.AutoSize = false;
                topicSummary.AutoEllipsis = true;
                topicSummary.Dock = DockStyle.Fill;
                topicSummary.TextAlign = ContentAlignment.MiddleLeft;
                useArticle = ActionButton("요청에 넣기", ChooseTopic, true);
                useArticle.Name = "useArticle";
                useArticle.Dock = DockStyle.Fill;
                bottom.Controls.Add(topicSummary);
                bottom.Controls.Add(useArticle);
                grid.Controls.Add(bottom);
                page.Controls.Add(grid);
                topicScope.SelectedIndexChanged += delegate { ReloadTopics(); };
                topicQuery.TextChanged += delegate { ReloadTopics(); };
                topicList.SelectedIndexChanged += delegate { PreviewTopic(); };
                name = name ?? AllTopics;
            }
            if (name == null) { PreviewTopic(); return; }
            changingScope = true;
            topicScope.SelectedItem = name;
            topicQuery.Clear();
            changingScope = false;
            ReloadTopics();
        }

        private void ReloadTopics()
        {
            if (changingScope) return;
            var names = data.Skills.Where(e => e.Embedded && (topicScope.SelectedIndex == 0 || (string)topicScope.SelectedItem == e.Name))
                .Select(e => e.Name);
            var rows = SkillTopic.Match(topicQuery.Text, names).ToArray();
            topicList.BeginUpdate();
            try {
                topicList.Items.Clear();
                topicList.Items.AddRange(rows);
                if (rows.Length != 0) topicList.SelectedIndex = 0;
                else PreviewTopic();
            } finally { topicList.EndUpdate(); }
        }
        private int SkillIndex(string name)
        {
            for (int i = 0; i < skills.Items.Count; i++) if (((SkillEntry)skills.Items[i]).Name == name) return i;
            return -1;
        }
        private void PreviewTopic()
        {
            var article = topicList.SelectedItem as SkillTopic;
            useArticle.Enabled = canSelect && article != null;
            if (article == null) {
                articlePreview.Text = "일치하는 자료가 없습니다. 스킬 전체에서 짧은 제품명이나 오류 코드로 검색해 보세요.";
                topicSummary.Text = "검색 결과 없음";
                useArticle.Text = "요청에 넣기";
                return;
            }
            useArticle.Text = skills.GetItemChecked(SkillIndex(article.Name)) ? "요청에 넣기" : "켜고 요청에 넣기";
            topicSummary.Text = topicList.Items.Count + "건  ·  " + article.Name + "  ·  " + article.Reference;
            articlePreview.Text = PreviewText(article.Read());
            articlePreview.SelectionStart = 0;
        }
        private static string PreviewText(string markdown)
        {
            var sources = new StringBuilder();
            int number = 0;
            string body = Regex.Replace(markdown.Substring(2), @"\[([^\]\n]+)\]\((https://[^)\s]+)\)", m => {
                string label = m.Groups[1].Value + " [" + (++number) + "]";
                sources.Append("\n\n").Append(label).Append('\n').Append(m.Groups[2].Value);
                return label;
            });
            body = body.Replace("**", "").Replace("\n- ", "\n• ");
            if (number != 0) body += "\n\n참고 문서" + sources;
            return body.Replace("\n", "\r\n");
        }
        private void ChooseTopic()
        {
            var article = topicList.SelectedItem as SkillTopic;
            if (!canSelect || article == null) return;
            skills.SetItemChecked(SkillIndex(article.Name), true);
            SaveLibrary(article.Name + " (" + article.Reference + " 참고)");
        }
    }
}
