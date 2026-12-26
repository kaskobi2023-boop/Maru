using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Maru
{
    internal static class Ui
    {
        internal static Button Button(string text, bool primary = false)
        {
            return new SoftButton(text, "", primary ? "blue" : "light") {
                Width = 146, Height = 42, Margin = new Padding(6, 12, 0, 0)
            };
        }

        internal static Label Label(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
                ForeColor = Design.Gray, Margin = new Padding(5, 5, 5, 5), UseMnemonic = false };
        }

        internal static TableLayoutPanel Grid(int columns, int rows)
        {
            return new TableLayoutPanel { ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        internal static void Open(string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        internal static string Error(Exception ex)
        {
            if (ex is System.Net.Http.HttpRequestException || ex is System.Net.WebException)
                return "인터넷 연결을 확인하세요. Win7에서는 PC 날짜와 루트 인증서, TLS 1.2 상태를 확인한 뒤 연결 검사를 다시 실행하세요.\r\n" +
                    ex.GetBaseException().Message;
            return ex.Message;
        }
    }

    internal sealed class ApprovalDialog : Form
    {
        private readonly CheckBox remember = new CheckBox();
        private FlowLayoutPanel buttons;
        internal void OfferSteering(Func<IWin32Window,bool> edit) { SteeringEditor.AddChoice(this,buttons,edit,DialogResult.No); }
        internal bool AllowFileChanges { get { return remember.Checked; } }

        internal ApprovalDialog(Review review)
        {
            Text = "Maru";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = Design.Type(15);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoScroll = true;
            Shown += delegate {
                Rectangle screen = Screen.FromControl(this).WorkingArea;
                MaximumSize = new Size(screen.Width, screen.Height);
                if (Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
                if (Top < screen.Top && Left >= screen.Left) Top = screen.Top;
            };
            Padding = new Padding(24, 20, 24, 20);
            var layout = Ui.Grid(1, 0);
            layout.Dock = DockStyle.None;
            layout.Location = new Point(Padding.Left, Padding.Top);
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 510));
            Controls.Add(layout);

            bool creating = !review.IsCommand && review.Before == null;
            bool verifying = review.IsCommand && review.Title == "프로그램 실행 확인";
            bool web = review.IsCommand && (review.Title ?? "").StartsWith("웹 ", StringComparison.Ordinal);
            bool undoing = review.Title == "파일 변경 되돌리기";
            string question = verifying ? "이 프로그램을 실행해서 상태를 확인할까요?" :
                undoing ? "마루가 이 파일 변경을 되돌려도 될까요?" :
                web ? review.Title + (review.Title == "웹 검색" ? "을 허용할까요?" : "를 허용할까요?") :
                review.Title == "Microsoft 패치 설치" ? "이 Microsoft 패치를 설치할까요?" :
                (review.Title ?? "").StartsWith("Office ", StringComparison.Ordinal) ? review.Title + "을 허용할까요?" :
                review.IsCommand ? ((review.Title ?? "").StartsWith("CMD", StringComparison.Ordinal) ? "이 CMD 명령을 실행할까요?" : "이 PowerShell 명령을 실행할까요?") :
                creating ? "마루가 새 파일을 만들어도 될까요?" : "마루가 이 파일을 수정해도 될까요?";
            var title = Ui.Label(question);
            title.Font = Design.Type(23, true);
            title.ForeColor = Design.Ink;
            Add(layout, title);
            if (!String.IsNullOrWhiteSpace(review.Reason)) {
                var reason = Ui.Label(review.Reason);
                reason.MaximumSize = new Size(490, 0);
                reason.Font = Design.Type(16);
                Add(layout, reason);
            }
            var target = Ui.Label(review.Path);
            target.MaximumSize = new Size(490, 0);
            target.Font = Design.Type(14, true);
            Add(layout, target);
            if (review.IsCommand) {
                Add(layout, Preview(review.After, Design.Light, 142));
                var note = Ui.Label(undoing ? "생성한 파일의 현재 내용이 변경 기록과 일치하는지 확인하고 백업합니다." :
                    verifying ? "프로그램을 실제로 시작합니다. 실행 중인 창은 확인이 끝난 뒤에도 열려 있을 수 있어요." :
                    web ? "외부 사이트에 연결하며 결과가 모델에 전달됩니다. 개인정보나 내부 주소가 포함되어 있는지 확인하세요." :
                    "현재 사용자 권한으로 실행돼요. 명령은 폴더 밖에도 영향을 줄 수 있고 결과가 모델에 전달돼요.");
                note.MaximumSize = new Size(490, 0);
                Add(layout, note);
            } else {
                var details = Ui.Grid(1, 0);
                details.Dock = DockStyle.Top;
                details.AutoSize = true;
                details.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                if (!creating) {
                    Add(details, Ui.Label("현재 내용  ·  " + review.Title));
                    Add(details, Preview(review.Before, Color.FromArgb(255, 245, 242), 76));
                }
                Add(details, Ui.Label(creating ? "마루가 작성할 내용" : "마루가 수정한 뒤"));
                Add(details, Preview(review.After, Color.FromArgb(239, 249, 246), creating ? 136 : 76));
                var toggle = Ui.Button("내용 미리 보기");
                toggle.Margin = new Padding(5, 10, 0, 6);
                toggle.Click += delegate {
                    details.Visible = !details.Visible;
                    toggle.Text = details.Visible ? "미리 보기 닫기" : "내용 미리 보기";
                    Rectangle screen = Screen.FromControl(this).WorkingArea;
                    if (Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
                };
                Add(layout, toggle);
                Add(layout, details);
                details.Visible = false;
                remember.Text = "이번 대화에서는 이 폴더의 파일 생성과 수정을 계속 허용";
                remember.AutoSize = true;
                remember.Margin = new Padding(6, 14, 0, 6);
                Add(layout, remember);
            }
            buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var yes = Ui.Button(undoing ? "되돌리기 허용" : review.IsCommand ? "실행 허용" : creating ? "생성 허용" : "수정 허용", true);
            var no = Ui.Button("건너뛰기");
            yes.DialogResult = DialogResult.Yes;
            no.DialogResult = DialogResult.No;
            buttons.Controls.Add(yes);
            buttons.Controls.Add(no);
            Add(layout, buttons);
            CancelButton = no;
            ActiveControl = no;
        }

        private static void Add(TableLayoutPanel layout, Control control)
        {
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, row);
        }

        private static TextBox Preview(string text, Color color, int height)
        {
            return new TextBox { Multiline = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
                Dock = DockStyle.Top, Height = height, Font = Design.Type(15), BackColor = color, ForeColor = Design.Ink,
                BorderStyle = BorderStyle.None, Text = text.Length == 0 ? "(이 부분을 지웁니다)" :
                    text.Replace("\r\n", "\n").Replace("\n", "\r\n") };
        }
    }
}
