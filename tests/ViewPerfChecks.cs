using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Maru
{
    internal static class ViewPerfChecks
    {
        internal static void Run()
        {
            using (var form = new Form { StartPosition = FormStartPosition.Manual,
                Location = new Point(-4000,-4000), ShowInTaskbar = false, ClientSize = new Size(680,400) })
            using (var view = new ConversationView { Dock = DockStyle.Fill }) {
                form.Controls.Add(view);
                form.Show();
                Application.DoEvents();
                var sheet = view.Controls.OfType<Panel>().Single();
                var scroll = view.Controls.OfType<VScrollBar>().Single();
                var messages = sheet.Controls.OfType<MessageText>();
                var buttons = sheet.Controls.OfType<Button>();
                Func<int> visible = () => messages.Count(m => m.AccessibleName == "내 질문");
                Func<int> bottom = () => scroll.Maximum - scroll.LargeChange + 1;
                Func<string,Button> page = name => buttons.Single(b => b.AccessibleName.StartsWith(name));
                view.BeginReplay();
                for (int i = 0; i < 67; i++) {
                    view.Add("user", "질문 " + i);
                    if (i == 0) {
                        view.Add("tool", "파일 수정   sample.ini");
                        view.Add("result", "저장 완료. sample.ini");
                    }
                    view.Add("assistant", "답변 " + i);
                }
                view.Finish();
                Application.DoEvents();
                Checks.Assert(visible() == 20 && !messages.Any(m => m.Text == "질문 0") &&
                    view.Transcript.Contains("질문 0") && view.Transcript.Contains("답변 66") &&
                    scroll.Value == bottom(), "replay keeps full history but only builds the latest page");
                scroll.Value = 0;
                var anchor = messages.Single(m => m.Text == "질문 47");
                int screenY = sheet.Top + anchor.Top;
                page("이전 대화").PerformClick();
                Checks.Assert(visible() == 40 && !anchor.IsDisposed && sheet.Top + anchor.Top == screenY,
                    "loading older messages preserves the first visible question position");
                scroll.Value = 0;
                messages.First(m => m.Text == "질문 27").Wheel(120);
                Checks.Assert(visible() == 40 && messages.Any(m => m.Text == "질문 7") && anchor.IsDisposed,
                    "mouse wheel crosses page boundaries and releases distant controls");
                scroll.Value = 0;
                page("이전 대화").PerformClick();
                string revealed = null;
                view.Reveal = p => revealed = p;
                page("sample.ini").PerformClick();
                page("작업 과정").PerformClick();
                page("파일 수정").PerformClick();
                Checks.Assert(visible() == 27 && revealed == "sample.ini" &&
                    messages.Any(m => m.AccessibleName == "작업 상세" && m.Text.Contains("저장 완료")) &&
                    !buttons.Any(b => b.AccessibleName.StartsWith("이전 대화")),
                    "partial first page supports original details, file links and expansion");
                scroll.Value = bottom();
                var nextAnchor = messages.Single(m => m.Text == "질문 26");
                int nextY = sheet.Top + nextAnchor.Top;
                page("다음 대화").PerformClick();
                Checks.Assert(visible() == 40 && sheet.Top + nextAnchor.Top == nextY,
                    "newer page preserves scroll anchor");
                page("최신 대화").PerformClick();
                Checks.Assert(visible() == 20 && scroll.Value == bottom() && messages.Any(m => m.Text == "답변 66"),
                    "jump from a previous page to the latest reply");
                view.Add("user", "마지막");
                var prior = messages.Single(m => m.Text == "답변 66");
                prior.Select(0,2);
                scroll.Value = 50;
                view.Add("delta", "응답");
                view.Add("delta", " 작성 중");
                Checks.Assert(scroll.Value == 50 && prior.SelectedText == "답변" &&
                    visible() == 20 && messages.Any(m => m.Text == "응답 작성 중"),
                    "streaming preserves earlier text selection and manual scroll position");
                view.SetPendingSteering(new[] { "추가 주문" });
                Checks.Assert(messages.Any(m => m.Text == "추가 주문") && scroll.Value == bottom(),
                    "pending steering renders after live answer");
                view.SetPendingSteering(new string[0]);
                view.Add("steering_interrupted", "중단");
                view.Add("steering", "계속");
                view.Add("delta", "완료");
                view.Finish();
                Checks.Assert(!messages.Any(m => m.Text == "추가 주문") &&
                    messages.Any(m => m.Text == "계속" && m.AccessibleName == "추가 지시") &&
                    messages.Any(m => m.Text == "완료"), "steering survives page rollover");
                view.Clear();
                Checks.Assert(view.Empty && sheet.Controls.Count == 0 && !scroll.Visible,
                    "reset releases all active controls and page navigation");
                view.Add("user", "긴 파일 점검");
                for (int n = 1; n <= 100; n++) {
                    view.Add("tool", "파일 읽기   page-" + n);
                    view.Add("result", "확인 " + n);
                }
                Func<int> rows = () => buttons.Count(b => b.AccessibleName.StartsWith("파일 읽기 "));
                Checks.Assert(rows() == 24 && page("파일 읽기 page-100") != null &&
                    page("작업 과정").AccessibleName.Contains("도구 100회") && view.Transcript.Contains("확인 1"),
                    "long live requests keep 24 tool rows while retaining the full transcript and total");
                var newestRow = page("파일 읽기 page-100");
                page("이전 단계").PerformClick();
                view.Add("tool", "파일 읽기   page-101");
                view.Add("result", "확인 101");
                Checks.Assert(rows() == 24 && newestRow.IsDisposed && page("파일 읽기 page-76") != null,
                    "paging a live request releases distant controls and holds the selected steps");
                for (int n = 0; n < 3; n++) page("이전 단계").PerformClick();
                buttons.Single(b => b.AccessibleName == "파일 읽기 page-1").PerformClick();
                Checks.Assert(messages.Any(m => m.AccessibleName == "작업 상세" && m.Text.Contains("확인 1")),
                    "first tool details remain available after 100 more calls");
                page("다음 단계").PerformClick();
                page("최신 단계").PerformClick();
                view.Add("tool", "파일 읽기   page-102");
                view.Add("result", "확인 102");
                view.Add("assistant", "장기 작업 완료");
                view.Finish();
                Checks.Assert(rows() == 24 && page("파일 읽기 page-102") != null &&
                    messages.Any(m => m.Text == "장기 작업 완료"), "latest steps resume following the live result and final answer");
                view.Clear();
                string tall = String.Concat(Enumerable.Repeat("진단 정보 확인 중\n", 115));
                view.BeginReplay();
                for (int i=0;i<19;i++) {
                    view.Add("user", "점검 " + i);
                    view.Add("assistant", tall);
                }
                view.Add("user", "최종 결과");
                view.Add("assistant", "정상 동작");
                view.Finish();
                var final = messages.Single(m => m.Text == "정상 동작");
                Checks.Assert(scroll.Maximum > 32767 && sheet.Top + final.Top >= 0 &&
                    sheet.Top + final.Bottom <= view.Height, "last reply is reachable beyond Win32 child position limits");
                scroll.Value = 0;
                var first = messages.Single(m => m.Text == "점검 0");
                Checks.Assert(sheet.Top + first.Top >= 0 && sheet.Top + first.Bottom <= view.Height,
                    "very tall transcript scrolls back to the first question");
            }
        }
    }
}
