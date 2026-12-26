using System;
using System.Drawing;
using System.Windows.Forms;

namespace Maru
{
    // Only the user's selection leaves this dialog. Other window titles remain local.
    internal sealed class DesktopAccessDialog : Form
    {
        private readonly ListBox choices = new ListBox();
        private readonly Label notice = new Label();
        private readonly Button allow, deny;
        private readonly FlowLayoutPanel buttons;
        internal void OfferSteering(Func<IWin32Window,bool> edit) { SteeringEditor.AddChoice(this,buttons,edit,DialogResult.Cancel); }
        private readonly TableLayoutPanel layout;
        internal DesktopWindow Target { get { return choices.SelectedItem as DesktopWindow; } }

        private DesktopAccessDialog(string title, string heading, string description, string reason, string yes)
        {
            Text = title;
            Font = Design.Type(15);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.White;
            ClientSize = new Size(544, 390);
            MinimumSize = new Size(380, 290);

            layout = Ui.Grid(1, 6);
            layout.Padding = new Padding(16, 12, 16, 12);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 6; i++) layout.RowStyles.Add(i == 3
                ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            layout.Controls.Add(Paragraph(heading, 21, true), 0, 0);
            layout.Controls.Add(Paragraph(description, 15, false), 0, 1);
            // Keep model-provided text separate from application instructions. Cap its UI footprint.
            var why = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true,
                Height = 42, ScrollBars = ScrollBars.Vertical, AccessibleName = "모델의 요청 이유",
                Text = "모델의 요청 이유  " + (reason ?? ""), BackColor = Design.Light, TabStop = false };
            layout.Controls.Add(why, 0, 2);
            notice.Dock = DockStyle.Fill;
            notice.AutoSize = true;
            notice.UseMnemonic = false;
            notice.Font = Design.Type(13);
            notice.ForeColor = Design.Gray;
            notice.Margin = new Padding(3, 6, 3, 0);
            layout.Controls.Add(notice, 0, 4);
            buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            allow = Ui.Button(yes, true);
            deny = Ui.Button("거절");
            allow.AccessibleName = yes;
            deny.AccessibleName = "거절";
            allow.DialogResult = DialogResult.OK;
            deny.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(allow);
            buttons.Controls.Add(deny);
            layout.Controls.Add(buttons, 0, 5);
            CancelButton = deny;
            ActiveControl = deny;
            Shown += delegate {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                if (Width > area.Width || Height > area.Height) {
                    MinimumSize = Size.Empty;
                    Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                }
                Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
                Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            };
        }

        private Label Paragraph(string text, int size, bool bold)
        {
            var label = Ui.Label(text);
            label.Font = Design.Type(size, bold);
            label.ForeColor = bold ? Design.Ink : Design.Gray;
            label.Dock = DockStyle.Fill;
            label.Margin = new Padding(3, 3, 3, 6);
            return label;
        }

        internal DesktopAccessDialog(string reason, bool readOnly, bool full, bool hotkey, Func<DesktopWindow[]> windowsForPicker = null)
            : this("Maru · 화면 접근", "어느 창을 마루에 보여 줄까요?",
                "이번 요청 동안 선택한 창의 화면, 버튼·메뉴 이름과 상태가 모델에 전송될 수 있습니다. " +
                (readOnly ? "읽기 전용이므로 창을 조작하지 않습니다." :
                full ? "전체 권한에서는 클릭, 키 입력, 스크롤과 창 이동을 추가 확인 없이 실행합니다." :
                "클릭, 키 입력, 스크롤과 창 이동은 동작마다 확인합니다."),
                reason, "선택한 창 허용")
        {
            choices.AccessibleName = "공유할 창 목록";
            choices.Dock = DockStyle.Fill;
            choices.IntegralHeight = false;
            choices.HorizontalScrollbar = true;
            choices.FormattingEnabled = true;
            choices.Format += delegate(object sender, ListControlConvertEventArgs e) {
                var window = e.ListItem as DesktopWindow;
                if (window != null) e.Value = window.Title + "   ·   " + window.ProcessName + " (" + window.Pid + ")";
            };
            choices.SelectedIndexChanged += delegate { allow.Enabled = Target != null; };
            var list = Ui.Grid(1, 2);
            list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            list.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var refresh = Ui.Button("창 목록 새로 고침");
            refresh.Margin = new Padding(0, 3, 0, 3);
            refresh.Height = 30;
            refresh.AccessibleName = "창 목록 새로 고침";
            list.Controls.Add(refresh, 0, 0);
            list.Controls.Add(choices, 0, 1);
            layout.Controls.Add(list, 0, 3);
            string hint = "환자 정보나 암호처럼 공유하면 안 되는 내용은 먼저 가려 주세요. " +
                (hotkey ? "다른 창에서도 Ctrl+Shift+F10으로 마루를 중지할 수 있습니다." :
                "작업을 중지하려면 마루 창의 중지 버튼을 누르세요.");
            Action load = delegate {
                allow.Enabled = false;
                choices.Items.Clear();
                try {
                    var windows = windowsForPicker == null ? new DesktopControl().ListWindows() : windowsForPicker();
                    choices.Items.AddRange(windows);
                    choices.SelectedIndex = -1;
                    notice.Text = (choices.Items.Count == 0 ? "선택할 창이 없습니다. 창을 연 뒤 목록을 새로 고치세요. " : "") + hint;
                } catch (Exception ex) { notice.Text = "창 목록을 읽지 못했습니다. " + Ui.Error(ex); }
            };
            refresh.Click += delegate { load(); };
            Shown += delegate { load(); };
            allow.Enabled = false;
        }

        internal DesktopAccessDialog(string targetTitle, string action, string reason, bool hotkey)
            : this("Maru · 입력 확인", "이 창에서 다음 동작을 실행할까요?",
                "대상 창  " + (targetTitle ?? ""), reason, "이번 동작 허용")
        {
            var preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                BackColor = Design.Light, ScrollBars = ScrollBars.Vertical, WordWrap = true,
                Text = action ?? "", AccessibleName = "실행할 화면 조작" };
            layout.Controls.Add(preview, 0, 3);
            notice.Text = "허용하면 선택한 창에서 실제 동작이 실행됩니다. " +
                (hotkey ? "중지 단축키는 Ctrl+Shift+F10입니다." : "중지하려면 마루 창으로 돌아가세요.");
        }
    }
}
