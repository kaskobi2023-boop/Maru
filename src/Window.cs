using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Maru Local")]
[assembly: System.Reflection.AssemblyProduct("Maru Local")]
[assembly: System.Reflection.AssemblyVersion("1.4.3.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.4.3.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace Maru
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            object release = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release", 0);
            if (Convert.ToInt32(release) < 528040) {
                MessageBox.Show("Microsoft .NET Framework 4.8이 필요합니다. Maru-Setup.exe로 설치해 주세요.",
                    "Maru", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool full;
            try {
                full = AdminStartup.RequestsFull(args);
                if (full && !Shell.IsAdministrator) {
                    if (Array.IndexOf(args, "--elevated-full") >= 0)
                        throw new InvalidOperationException("Windows에서 관리자 권한을 받지 못했습니다.");
                    using (var elevated = System.Diagnostics.Process.Start(AdminStartup.Elevate(Application.ExecutablePath))) {
                        if (elevated == null) throw new InvalidOperationException("관리자 권한으로 마루를 시작하지 못했습니다.");
                    }
                    return;
                }
            } catch (System.ComponentModel.Win32Exception e) {
                MessageBox.Show(e.NativeErrorCode == 1223 ? "관리자 실행을 취소했습니다. 권한 상승을 요청하지 않고 시작하려면 시작 메뉴에서 ‘Maru (확인 모드)’를 여세요." :
                    Ui.Error(e), "Maru", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            } catch (Exception e) {
                MessageBox.Show(Ui.Error(e), "Maru", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Run(full);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void Run(bool full)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
                using (var profile = new Profile(folder))
                using (var service = new Service())
                using (var window = new Window(profile, service, adminFull: full))
                    Application.Run(window);
            } catch (Exception e) { MessageBox.Show(Ui.Error(e), "Maru", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }


    internal sealed partial class Window : Form
    {
        private readonly Profile profile;
        private readonly Service service;
        private readonly Login login;
        private readonly Action<string> openLogin;
        private readonly Action<string> openGuest;
        private readonly ToolTip hints = new ToolTip();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly SoftButton account = new SoftButton("", "person", "light");
        private readonly SoftButton check = new SoftButton("환경 검사", "pulse"), reset = new SoftButton("새 대화", "new", "light");
        private readonly SoftButton toggleSidebar = new SoftButton("", "sidebar") { AccessibleName = "프로젝트 사이드바 열기/닫기" };
        private readonly ProjectSidebar sidebar;
        private readonly List<ChatSummary> sidebarThreads = new List<ChatSummary>();
        private readonly HashSet<string> sidebarChanges = new HashSet<string>(StringComparer.Ordinal);
        private string sidebarAccount;
        private CancellationTokenSource sidebarLoad;
        // A cancelled scan can still be writing its last .nav file.
        private readonly HashSet<Task> sidebarReaders = new HashSet<Task>();
        private int unreadableThreads;
        private bool sidebarWideOpen = true, sidebarCompactOpen;
        private readonly SoftButton action = new SoftButton("Continue with ChatGPT", "login", "black");
        private readonly SoftButton fresh = new SoftButton("새 계정 또는 워크스페이스 연결", "", "light") { Font = Design.Type(14, true) };
        private readonly SoftButton choose = new SoftButton("폴더 선택", "folder", "light");
        private readonly SoftButton attach = new SoftButton("", "plus");
        private readonly List<ChatImage> pendingImages = new List<ChatImage>();
        private readonly HashSet<string> programDraft = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string InspectionFolder { get { return Path.Combine(profile.DirectoryPath, "Workspace", "이 PC 점검"); } }
        private bool InspectingPc { get { return String.Equals(folder, InspectionFolder, StringComparison.OrdinalIgnoreCase); } }
        private readonly List<ImageAttachmentChip> imageChips = new List<ImageAttachmentChip>();
        private int imageDraft;
        private bool preparingImages;
        internal int PendingImageCount { get { return pendingImages.Count; } }
        private readonly SoftButton model = new SoftButton("", "", "plain") { Chevron = true };
        private readonly SoftButton effort = new SoftButton("") { Chevron = true };
        private readonly SoftButton speed = new SoftButton("속도", "bolt") { Chevron = true };
        private readonly SoftButton permission = new SoftButton("") { Chevron = true, Font = Design.Type(14, true) };
        private readonly SoftButton send = new SoftButton("", "send", "blue"), stop = new SoftButton("", "stop", "blue");
        private readonly SoftButton steer = new SoftButton("추가 지시", "", "blue");
        private readonly SoftButton usage = new SoftButton("사용량 관리") { Font = Design.Type(13) };
        private readonly Label status = LabelFor("", 14, false, Design.Hint);
        private readonly Label activity = LabelFor("", 14, true, Design.Blue);
        private readonly Label elapsed = LabelFor("", 13, false, Design.Gray);
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 175 };
        private bool approving;
        private readonly Label title = LabelFor("어떤 작업을 도와드릴까요?", 32, true, Design.Ink);
        private readonly Label subtitle = LabelFor("", 16, false, Design.Gray);
        private readonly Label footer = LabelFor("", 13, false, Design.Hint);
        private readonly Label plan = LabelFor("ChatGPT 플랜 사용 중", 13, false, Design.Gray);
        private readonly SoftButton contextInfo = new SoftButton("") {
            AccessibleName = "대화 입력 분량", Font = Design.Type(13), Visible = false
        };
        private readonly PictureBox art = new PictureBox { Image = Design.Folder, SizeMode = PictureBoxSizeMode.Zoom, TabStop = false };
        private readonly Panel home = new Panel { BackColor = Color.White };
        private readonly Panel workspaceSurface = new Panel { BackColor = Color.White };
        private readonly Composer composer = new Composer();
        private ConversationView chat = new ConversationView();
        private readonly PromptBox prompt = new PromptBox { Multiline = true, AcceptsReturn = true, MaxLength = 60000,
            BorderStyle = BorderStyle.None, Font = Design.Type(17), ForeColor = Design.Ink, BackColor = Color.White,
            AccessibleName = "작업 요청. Enter로 보내기, Shift+Enter로 줄 바꿈" };
        private readonly Label placeholder = LabelFor("이 PC에서 할 일을 입력하세요", 17, false, Color.FromArgb(139, 150, 166));
        private List<Model> choices = new List<Model>();
        private Account selected;
        private Model chosen;
        private string reasoning, tier;
        private enum Mode { Review, Files, ReadOnly, Full }
        private readonly bool administrator = Shell.IsAdministrator;
        private readonly bool elevatedSession;
        private Mode launchMode;
        private Mode mode;
        private ChatRecord conversation;
        private History History { get { return new History(profile.DirectoryPath, selected.ClientId); } }
        private CancellationTokenSource globalOperation;
        private CancellationTokenSource running { get { return globalOperation ?? (CurrentRun == null ? null : CurrentRun.Stop); } }
        private TurnSteering activeSteering { get { return CurrentRun == null ? null : CurrentRun.Steering; } }
        private Agent agent;
        private ShellHealth shellHealth;
        private string folder, loginUrl;
        private bool returningLogin, restartLogin;
        private bool closing, ready;
        private float scale;
        private Form desktopDialog;
        private bool desktopHotkey;
        private string desktopTitle;
        private const int DesktopStopId = 0x4d52;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        internal Window(Profile profile, Service service, Action<string> openLogin = null, bool startNew = false, bool adminFull = false,
            Action<string> openGuest = null)
        {
            if (adminFull && !administrator) throw new InvalidOperationException("관리자 권한이 없어 전체 권한으로 시작할 수 없습니다.");
            elevatedSession = adminFull;
            launchMode = adminFull ? Mode.Full : Mode.Review;
            this.profile = profile;
            this.service = service;
            this.openLogin = openLogin ?? Ui.Open;
            this.openGuest = openGuest ?? GuestBrowser.Open;
            chat.Reveal = relative => {
                try {
                    string file = new Workspace(folder, null, r => false, s => { }).SavedFile(relative);
                    string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    System.Diagnostics.Process.Start(explorer, "/select,\"" + file + "\"");
                } catch (Exception e) { Notice(Ui.Error(e)); }
            };
            login = new Login(service, profile);
            Text = elevatedSession ? "Maru · 관리자" : "Maru";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = Design.Type(15);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.White;
            ForeColor = Design.Ink;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            StartPosition = FormStartPosition.CenterScreen;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            sidebar = new ProjectSidebar(reset, scale);
            sidebar.OpenProject = path => SetProject(path, false);
            sidebar.OpenThread = OpenChat;
            sidebar.Manage = ShowSidebarMenu;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(Px(600), area.Width), Math.Min(Px(480), area.Height));
            ClientSize = new Size(Math.Min(Px(980), area.Width - 24), Math.Min(Px(720), area.Height - 58));
            selected = profile.Data.SelectedAccount();
            folder = selected == null ? null : selected.Folder;
            status.TextAlign = placeholder.TextAlign = ContentAlignment.MiddleLeft;
            activity.TextAlign = ContentAlignment.MiddleLeft;
            elapsed.TextAlign = ContentAlignment.MiddleRight;
            activity.AccessibleName = "현재 작업";
            elapsed.AccessibleName = "작업 시간";
            activity.Visible = elapsed.Visible = false;
            clock.Tick += delegate { if (CurrentRun != null) FlushFragments(CurrentRun); RefreshOutput(); PaintActivity(); };
            placeholder.Cursor = Cursors.IBeam;
            plan.TextAlign = ContentAlignment.MiddleRight;
            menu.Font = Design.Type(15);
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            account.AccessibleName = "계정과 설정";
            attach.AccessibleName = "이미지 첨부 또는 작업 파일 참조";
            model.AccessibleName = "모델 선택";
            effort.AccessibleName = "추론 강도";
            speed.AccessibleName = "응답 속도";
            hints.SetToolTip(attach, "이미지 · 프로그램 진단(.exe, .lnk) · 작업 파일 참조 (Ctrl+O). 화면 캡처나 복사한 프로그램은 Ctrl+V로 붙여 넣으세요.");
            send.AccessibleName = "보내기";
            steer.AccessibleName = "추가 지시 보내기";
            hints.SetToolTip(steer, "진행 중인 요청에 글로 지시를 추가합니다 (Enter). 이미 시작된 동작은 끝날 수 있습니다.");
            stop.AccessibleName = "중지";
            hints.SetToolTip(account, "계정과 설정");
            hints.SetToolTip(check, "임시 파일, PowerShell, CMD, OpenAI 서버 연결을 확인합니다.");
            hints.SetToolTip(reset, "현재 기록을 보관하고 새 대화를 시작합니다.");
            hints.SetToolTip(toggleSidebar, "프로젝트 사이드바 열기/닫기 (Ctrl+B)");
            hints.SetToolTip(sidebar.Add, "이 PC의 폴더를 프로젝트로 추가합니다.");
            hints.SetToolTip(sidebar.Inspect, "전용 작업 폴더에서 PC 점검 대화를 시작합니다. 요청을 보내기 전에는 점검하지 않습니다.");
            hints.SetToolTip(permission, "파일 변경, 명령 실행 및 선택한 창의 클릭·키 입력 권한");
            hints.SetToolTip(footer, "파일 내용과 도구 결과가 모델에 전송됩니다. 실행 진단에는 바로가기 대상 경로, 관련 이벤트와 실행 창 제목이 포함될 수 있습니다.");
            hints.SetToolTip(send, "보내기 (Enter 또는 Ctrl+Enter)");
            hints.SetToolTip(stop, "작업 중지 (Esc)");
            hints.SetToolTip(prompt, "Enter로 전송 · Shift+Enter로 줄 바꿈 · Ctrl+V로 화면 캡처 붙여넣기");
            home.Controls.AddRange(new Control[] { art, title, subtitle, action, fresh });
            hints.SetToolTip(fresh, "기존 연결을 그대로 두고 새 로그인 창을 엽니다. 브라우저에서 사용할 계정과 워크스페이스를 선택하세요.");
            composer.Controls.AddRange(new Control[] { placeholder, prompt, attach, choose, model, effort, speed, send, stop, steer });
            for (int i = 0; i < ChatImage.MaxCount; i++) {
                var chip = new ImageAttachmentChip();
                chip.Click += delegate {
                    if (running == null && !preparingImages && chip.Attachment != null) {
                        pendingImages.Remove(chip.Attachment);
                        RefreshImages();
                        prompt.Focus();
                    }
                };
                imageChips.Add(chip);
                composer.Controls.Add(chip);
            }
            workspaceSurface.Controls.AddRange(new Control[] { home, chat, activity, elapsed, composer, permission, footer, plan, contextInfo, usage });
            Controls.AddRange(new Control[] { toggleSidebar, check, account, status, workspaceSurface, sidebar });
            permission.BringToFront();
            Bind(startNew);
            ready = true;
            ResetChat();
            FillSidebar();
        }

        private static Label LabelFor(string text, int size, bool bold, Color color)
        {
            return new Label { Text = text, Font = Design.Type(size, bold), ForeColor = color, BackColor = Color.White,
                TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true, UseMnemonic = false };
        }

        private int Px(int n) { return (int)Math.Round(n * scale); }
        private bool CompactSidebar { get { return ClientSize.Width < Px(865); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!ready) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Design.Fill(g, new RectangleF(Px(27), Px(18), Px(32), Px(32)), Px(10), Design.Blue);
            Design.Glyph(g, "mark", new RectangleF(Px(30), Px(21), Px(26), Px(26)), Color.White);
            TextRenderer.DrawText(g, "Maru", Design.Type(24, true), new Rectangle(Px(68), 0, Px(80), Px(68)),
                Design.Ink, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
            using (var line = new Pen(Color.FromArgb(239, 241, 245))) g.DrawLine(line, 0, Px(68), ClientSize.Width, Px(68));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (!ready) return;
            int width = ClientSize.Width, height = ClientSize.Height;
            bool compact = CompactSidebar;
            bool drawer = compact && sidebarCompactOpen;
            bool docked = !compact && sidebarWideOpen;
            int header = Px(69);
            int bodyHeight = Math.Max(1, height - header);
            sidebar.SetBounds(0, header, drawer ? width : Px(230), bodyHeight);
            sidebar.Visible = drawer || docked;
            int contentLeft = docked ? sidebar.Width : 0;
            int contentWidth = width - contentLeft;
            workspaceSurface.SetBounds(contentLeft, header, contentWidth, bodyHeight);
            workspaceSurface.Visible = !drawer;
            int column = Math.Min(Px(752), contentWidth - Px(44)), left = (contentWidth - column) / 2;
            account.SetBounds(width - Px(65), Px(15), Px(38), Px(38));
            check.SetBounds(account.Left - Px(120), Px(15), Px(106), Px(38));
            toggleSidebar.SetBounds(Px(141), Px(15), Px(38), Px(38));
            int statusWidth = check.Left - Px(204);
            status.SetBounds(Px(196), Px(20), statusWidth >= Px(90) ? statusWidth : 0, Px(28));

            int imageRow = pendingImages.Count > 0 ? Px(35) : 0;
            int boxHeight = (height < Px(580) ? Px(126) : Px(154)) + imageRow;
            int bottom = height < Px(580) ? Px(38) : Px(54);
            composer.SetBounds(left, bodyHeight - bottom - boxHeight, column, boxHeight);
            int toolsY = boxHeight - Px(72);
            prompt.SetBounds(Px(38), Px(30) + imageRow, column - Px(76), Math.Max(Px(22), toolsY - Px(34) - imageRow));
            placeholder.SetBounds(prompt.Left, prompt.Top, prompt.Width, Px(24));
            if (pendingImages.Count > 0) {
                int chipWidth = Math.Min(Px(208), (prompt.Width - (pendingImages.Count - 1) * Px(6)) / pendingImages.Count);
                for (int i = 0; i < pendingImages.Count; i++)
                    imageChips[i].SetBounds(prompt.Left + i * (chipWidth + Px(6)), Px(23), chipWidth, Px(29));
            }
            attach.SetBounds(Px(25), toolsY + Px(3), Px(36), Px(36));
            choose.SetBounds(attach.Right + Px(5), attach.Top, Math.Min(column / 4, Px(folder == null ? 116 : 176)), Px(36));
            bool steering = activeSteering != null;
            int effortWidth = !steering && chosen != null && chosen.Efforts.Count > 0 ? Px(116) : 0;
            bool offersSpeed = selected != null && selected.Enabled && chosen != null && chosen.Speeds.Count > 0;
            bool wide = column >= Px(655);
            int speedWidth = !steering && offersSpeed && wide ? Px(tier == "ultrafast" ? 128 : 100) : 0;
            speed.Visible = speedWidth > 0;
            string modelLabel = chosen == null ? "모델 선택" : chosen.Label;
            if (!wide && tier != null && offersSpeed) modelLabel = Model.SpeedName(tier) + " · " + modelLabel;
            if (model.Text != modelLabel) model.Text = modelLabel;
            int modelWidth = Math.Min(Px(224), Math.Max(Px(110), TextRenderer.MeasureText(model.Text, model.Font).Width + Px(46)));
            model.SetBounds(choose.Right + Px(4), choose.Top, Math.Max(0, Math.Min(modelWidth, column - choose.Right - Px(steering ? 192 : 94) - effortWidth - speedWidth)), Px(36));
            effort.SetBounds(model.Right, choose.Top, effortWidth, Px(36));
            speed.SetBounds(effort.Right, choose.Top, speedWidth, Px(36));
            send.SetBounds(column - Px(75), toolsY, Px(42), Px(42));
            stop.Bounds = send.Bounds;
            steer.SetBounds(stop.Left - Px(96), toolsY + Px(3), Px(88), Px(36));
            int footerY = composer.Bottom - Px(8);
            bool connected = selected != null && selected.Enabled;
            int reserved = connected ? Px(233) : 0;
            permission.SetBounds(left + Px(16), footerY, Px(124), Px(32));
            footer.TextAlign = ContentAlignment.MiddleLeft;
            footer.SetBounds(permission.Right + Px(5), footerY, column - Px(156) - reserved, Px(32));
            footer.Text = mode == Mode.Full ?
                (administrator ? "관리자" : "일반 사용자") + (footer.Width < Px(235) ? " · 명령 자동 실행" : " · 폴더 밖의 명령도 확인 없이 실행해요.") :
                footer.Width < Px(235) ? "조회 결과가 모델에 전송돼요." : "조회 내용과 명령 결과가 모델에 전송돼요.";
            usage.SetBounds(left + column - Px(102), footerY, Px(90), Px(32));
            plan.SetBounds(usage.Left - Px(134), footerY, Px(132), Px(32));
            contextInfo.Bounds = plan.Bounds;

            int contentHeight = Math.Max(1, composer.Top - Px(1));
            home.SetBounds(left, Px(1), column, contentHeight);
            int strip = CurrentRun != null ? Px(36) : 0;
            strip += LayoutInteraction(left, column, contentHeight - strip - Px(6));
            chat.SetBounds(left + Px(5), Px(9), column - Px(8), Math.Max(1, contentHeight - Px(18) - strip));
            int timeWidth = Math.Min(Px(254), (column - Px(44)) * 42 / 100);
            activity.SetBounds(left + Px(22), composer.Top - Px(39), column - Px(52) - timeWidth, Px(28));
            elapsed.SetBounds(activity.Right + Px(8), activity.Top, timeWidth, activity.Height);
            int buttonHeight = action.Visible ? Px(49) : 0;
            int fixedHeight = Px(49 + 31 + 12) + buttonHeight + (buttonHeight > 0 ? Px(21) : 0) + (fresh.Visible ? Px(50) : 0);
            int imageSize = Math.Max(0, Math.Min(Px(158), contentHeight - fixedHeight - Px(18)));
            if (imageSize < Px(46)) imageSize = 0;
            int top = Math.Max(0, (contentHeight - imageSize - fixedHeight) / 2 - Px(4));
            art.SetBounds((column - imageSize) / 2, top, imageSize, imageSize);
            title.SetBounds(0, art.Bottom + Px(12), column, Px(49));
            subtitle.SetBounds(0, title.Bottom, column, Px(31));
            action.SetBounds((column - Px(249)) / 2, subtitle.Bottom + Px(20), Px(249), Px(49));
            fresh.SetBounds(action.Left, action.Bottom + Px(8), action.Width, Px(42));
        }

        private void BindDrop(Control target)
        {
            target.AllowDrop = true;
            target.DragEnter += delegate(object sender, DragEventArgs e) {
                e.Effect = attach.Enabled && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            target.DragDrop += delegate(object sender, DragEventArgs e) {
                if (attach.Enabled) AddReferences(e.Data.GetData(DataFormats.FileDrop) as string[]);
            };
        }

        private void Bind(bool startNew)
        {
            Shown += async delegate {
                if (startNew) await StartNewLogin();
                else if (selected != null && selected.Enabled) await Run("계정 확인 중", LoadModels);
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (globalOperation == null && jobs.Count == 0) {
                    if (endingGuest) { e.Cancel = true; return; }
                    if (profile.Guest != null) {
                        e.Cancel = true;
                        closing = true;
                        EndGuestOnClose();
                    }
                    return;
                }
                e.Cancel = true;
                closing = true;
                if (globalOperation != null) globalOperation.Cancel();
                foreach (var job in jobs.Values.ToArray()) StopJob(job);
            };
            account.Click += delegate { ShowAccountMenu(); };
            fresh.Click += async delegate {
                if (loginUrl == null && selected == null) await StartGuest();
                else await StartNewLogin();
            };
            model.Click += delegate { ShowModelMenu(); };
            effort.Click += delegate { ShowEffortMenu(); };
            speed.Click += delegate {
                ClearMenu();
                SpeedItems(menu.Items);
                menu.Show(speed,Point.Empty,ToolStripDropDownDirection.AboveRight);
            };
            permission.Click += delegate { ShowPermissions(); };
            toggleSidebar.Click += delegate {
                if (CompactSidebar) sidebarCompactOpen = !sidebarCompactOpen;
                else sidebarWideOpen = !sidebarWideOpen;
                PerformLayout();
            };
            sidebar.Add.Click += delegate { ChooseFolder(); };
            sidebar.Inspect.Click += delegate { StartInspection(); };
            choose.Click += delegate { ChooseFolder(); };
            attach.Click += delegate { ChooseFiles(); };
            foreach (Control target in new Control[] { workspaceSurface, home, chat, composer, prompt, placeholder }) BindDrop(target);
            action.Click += async delegate {
                if (loginUrl != null) {
                    try { Clipboard.SetText(loginUrl); status.Text = "로그인 주소를 복사했어요"; }
                    catch (Exception e) { Notice(Ui.Error(e)); }
                } else if (profile.Guest != null && !profile.Guest.Enabled) await ConfirmLogout(profile.Guest);
                else if (selected == null && (profile.Data.Accounts.Count > 0 || profile.Histories.Count > 1)) ShowAccountMenu();
                else if (selected == null && profile.Histories.Count == 1)
                    await StartLogin(new Account { ClientId = profile.Histories[0].ClientId });
                else if (selected == null || !selected.Enabled) await StartLogin(selected);
                else if (chosen == null && choices.Count != 0) ShowModelMenu();
                else if (chosen == null) await Run("모델 확인 중", LoadModels);
                else ChooseFolder();
            };
            check.Click += async delegate {
                await Run("환경 검사 중", async token => {
                    var lines = new System.Collections.Generic.List<string> {
                        Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? "  ·  OS 64비트" : "  ·  OS 32비트")
                            + "  ·  Maru " + (IntPtr.Size * 8) + "비트"
                    };
                    try { shellHealth = await Diagnostics.CheckTools(lines.Add, token); }
                    catch (Exception e) { lines.Add("로컬 도구 확인 필요\r\n" + Ui.Error(e)); }
                    token.ThrowIfCancellationRequested();
                    try { lines.Add(await service.CheckNetwork(token)); }
                    catch (Exception e) { lines.Add("인터넷 연결 확인 필요\r\n" + Ui.Error(e)); }
                    if (selected != null && selected.Enabled) {
                        try {
                            await LoadModels(token);
                            lines.Add("계정 인증과 플랜 모델 조회 성공 · 모델 " + choices.Count + "개\r\n모델에 요청을 보내거나 사용량을 소비하지 않았습니다.");
                        } catch (Exception e) { lines.Add("계정 인증 또는 모델 조회 실패\r\n" + Ui.Error(e)); }
                    } else lines.Add("계정은 아직 확인하지 않았습니다. 로그인 후 다시 검사하면 플랜의 모델 목록도 확인합니다.");
                    token.ThrowIfCancellationRequested();
                    Notice(String.Join("\r\n\r\n", lines), "환경 검사 결과");
                });
            };
            reset.Click += delegate { StartThread(folder); };
            usage.Click += delegate { OpenUsage(); };
            contextInfo.Click += delegate {
                if (contextInfo.Visible && !String.IsNullOrEmpty(contextInfo.AccessibleDescription))
                    hints.Show(contextInfo.AccessibleDescription, contextInfo, -Px(160), -Px(112), 10000);
            };
            placeholder.Click += delegate { prompt.Focus(); };
            prompt.GotFocus += delegate { UpdatePlaceholder(); };
            prompt.LostFocus += delegate { UpdatePlaceholder(); };
            prompt.TextChanged += delegate { UpdateControls(); };
            prompt.KeyDown += async delegate(object sender, KeyEventArgs e) {
                if (e.KeyData == (Keys.Control | Keys.V) && TryPasteImage()) {
                    e.SuppressKeyPress = true;
                } else if (e.KeyCode == Keys.Enter && !e.Shift && !e.Alt && !prompt.Composing && steer.Visible && steer.Enabled) {
                    e.SuppressKeyPress = true;
                    SendSteeringDraft();
                } else if (e.KeyCode == Keys.Enter && !e.Shift && !e.Alt && !prompt.Composing && send.Enabled && send.Visible) {
                    e.SuppressKeyPress = true;
                    await Submit();
                }
            };
            send.Click += async delegate { await Submit(); };
            steer.Click += delegate { SendSteeringDraft(); };
            stop.Click += delegate { StopWork(); };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam == (IntPtr)DesktopStopId && desktopHotkey) {
                if (desktopOwner != null) StopJob(desktopOwner);
                return;
            }
            base.WndProc(ref m);
        }

        private void StopWork()
        {
            if (CurrentRun != null) { StopJob(CurrentRun); return; }
            if (globalOperation == null) return;
            status.Text = "중지 중";
            globalOperation.Cancel();
            UpdateControls();
        }

        private void EndDesktopAccess()
        {
            if (desktopHotkey && IsHandleCreated) UnregisterHotKey(Handle, DesktopStopId);
            desktopHotkey = false;
            desktopOwner = null;
            WakeWaitingJobs();
            if (desktopTitle != null) {
                desktopTitle = null;
                Text = elevatedSession ? "Maru · 관리자" : "Maru";
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ready) {
                ready = false;
                EndDesktopAccess();
                foreach (var job in jobs.Values.ToArray()) {
                    job.Stop.Cancel();
                    if (job.View != chat) job.View.Dispose();
                }
                if (sidebarLoad != null) sidebarLoad.Cancel();
                clock.Dispose();
                hints.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }

        private void UpdatePlaceholder()
        {
            if (!ready || Disposing || IsDisposed) return;
            placeholder.Visible = prompt.TextLength == 0 && !prompt.Focused;
            composer.Invalidate();
        }

        private void Notice(string message, string caption = "Maru")
        {
            if (!closing) MessageBox.Show(this, message, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OpenUsage()
        {
            try { Ui.Open(Service.Usage); } catch (Exception e) { Notice(Ui.Error(e)); }
        }

        private void MenuItem(string name, bool current, EventHandler click, ToolStripItemCollection target = null)
        {
            var item = new ToolStripMenuItem(name.Replace("&", "&&")) { Checked = current, Padding = new Padding(4, 6, 8, 6) };
            item.Click += click;
            (target ?? menu.Items).Add(item);
        }

        private void ClearMenu()
        {
            menu.MinimumSize = Size.Empty;
            while (menu.Items.Count > 0) {
                ToolStripItem item = menu.Items[0];
                menu.Items.RemoveAt(0);
                item.Dispose();
            }
        }

        private static string EffortName(string value)
        {
            switch (value) {
                case "none": return "사용 안 함";
                case "minimal": return "최소";
                case "low": return "낮음";
                case "medium": return "보통";
                case "high": return "높음";
                case "xhigh": return "매우 높음";
                case "ultra": return "Ultra";
                case "max": return "최대";
                default: return value;
            }
        }

        private void SelectModel(Model entry)
        {
            if (chosen == null || chosen.Id != entry.Id || chosen.ContextTokens != entry.ContextTokens) ClearContextInfo();
            if (chosen == null || chosen.Id != entry.Id || !entry.Speeds.Contains(tier)) tier = null;
            chosen = entry;
            string saved = null;
            if (selected.Efforts != null) selected.Efforts.TryGetValue(entry.Id, out saved);
            reasoning = entry.Efforts.Contains(saved) ? saved : null;
        }

        private void RememberModel()
        {
            if (selected.Efforts == null) selected.Efforts = new Dictionary<string, string>();
            selected.Efforts[chosen.Id] = reasoning;
            selected.Model = chosen.Id;
            selected.Folder = folder;
            profile.Save();
        }

        private void SpeedItems(ToolStripItemCollection items)
        {
            MenuItem("기본 속도", tier == null, delegate { SetSpeed(null); }, items);
            foreach (string value in chosen.Speeds) {
                string id = value;
                MenuItem(Model.SpeedName(id), tier == id, delegate { SetSpeed(id); }, items);
            }
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem("가속하면 플랜 사용량이나 크레딧이 더 들 수 있어요.") { Enabled = false });
        }

        private void SetSpeed(string value)
        {
            if (chosen == null || (value != null && !chosen.Speeds.Contains(value))) return;
            tier = value;
            if (conversation != null && conversation.Model == chosen.Id) {
                conversation.Speed = tier;
                try { History.Save(conversation); }
                catch (Exception e) { Notice("이 대화의 속도 설정을 저장하지 못했습니다.\r\n" + Ui.Error(e)); }
            }
            UpdateControls();
            prompt.Focus();
        }

        private void ShowEffortMenu()
        {
            ClearMenu();
            string label = String.IsNullOrEmpty(chosen.DefaultEffort) ? "모델 기본값" : "모델 기본값 · " + EffortName(chosen.DefaultEffort);
            MenuItem(label, String.IsNullOrEmpty(reasoning), delegate { reasoning = null; RememberModel(); UpdateControls(); });
            foreach (string value in chosen.Efforts) {
                string level = value;
                MenuItem(EffortName(level), reasoning == level, delegate { reasoning = level; RememberModel(); UpdateControls(); });
            }
            menu.Show(effort, Point.Empty, ToolStripDropDownDirection.AboveRight);
        }

        private void SelectMode(Mode value)
        {
            mode = value;
            if (elevatedSession) launchMode = value;
            UpdateControls();
        }

        private void ShowPermissions()
        {
            ClearMenu();
            MenuItem("읽기 전용   ·   PC와 파일 조회, 선택한 창 확인", mode == Mode.ReadOnly, delegate { SelectMode(Mode.ReadOnly); });
            MenuItem("변경 전 확인   ·   수정·명령·화면 조작을 확인", mode == Mode.Review, delegate { SelectMode(Mode.Review); });
            MenuItem("파일 자동 수정   ·   명령과 화면 조작은 확인", mode == Mode.Files, delegate { SelectMode(Mode.Files); });
            menu.Items.Add(new ToolStripSeparator());
            MenuItem("전체 권한   ·   명령과 선택한 창의 입력을 자동 실행", mode == Mode.Full, delegate {
                SelectMode(Mode.Full);
                prompt.Focus();
            });
            ToolStripItem full = menu.Items[menu.Items.Count - 1];
            full.ForeColor = Color.FromArgb(168, 51, 21);
            full.ToolTipText = "이번 대화에서 파일 변경과 PowerShell·CMD 명령을 자동 실행합니다. 현재 Windows 권한으로 시스템 설정과 다른 폴더도 바꿀 수 있습니다.";
            menu.Items.Add(new ToolStripSeparator());
            MenuItem("조사 보조 에이전트 허용   ·   추가 사용량 발생", enableHelpers, delegate { enableHelpers = !enableHelpers; });
            menu.Items[menu.Items.Count - 1].ToolTipText = "이 계정의 다음 요청부터 적용합니다. 보조 에이전트는 조회만 하며, 일반 대화를 합쳐 3개까지 실행합니다. 앱 종료 시 꺼집니다.";
            if (selected != null) MenuItem("스킬 · 공식 문서 · 수리 사례…", false, delegate { ShowLibrary(); });
            menu.Show(permission, Point.Empty, ToolStripDropDownDirection.AboveRight);
        }

        private IEnumerable<string> ProjectFolders()
        {
            if (profile.Data.ProjectFolders != null) return profile.Data.ProjectFolders;
            return new[] { folder }.Concat(sidebarThreads.Select(t => t.Folder))
                .Where(path => !String.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private void FillSidebar()
        {
            sidebar.SetItems(ProjectFolders(), sidebarThreads, unreadableThreads, sidebarLoad != null);
            sidebar.SetRunStates(runStates);
            sidebar.ShowActive(folder, conversation == null ? null : conversation.Id);
        }

        private async void LoadSidebar()
        {
            if (sidebarLoad != null) sidebarLoad.Cancel();
            sidebarLoad = null;
            if (selected == null || selected.ClientId != sidebarAccount) enableHelpers = false;
            sidebarAccount = selected == null ? null : selected.ClientId;
            runStates.Clear();
            drafts.Clear();
            threadModes.Clear();
            threadErrors.Clear();
            sidebarThreads.Clear();
            sidebarChanges.Clear();
            unreadableThreads = 0;
            if (sidebarAccount == null) { FillSidebar(); return; }

            var history = History;
            var loading = new CancellationTokenSource();
            sidebarLoad = loading;
            FillSidebar();
            var reader = Task.Run(() => history.Summaries(loading.Token));
            sidebarReaders.Add(reader);
            try {
                List<ChatSummary> summaries = await reader;
                if (loading.IsCancellationRequested) return;
                sidebarThreads.AddRange(summaries.Where(s => s != null && !sidebarChanges.Contains(s.Id)));
                unreadableThreads = summaries.Count(s => s == null);
            } catch (OperationCanceledException) {
            } catch (IOException) {
                if (sidebarLoad == loading) unreadableThreads = 1;
            } catch (UnauthorizedAccessException) {
                if (sidebarLoad == loading) unreadableThreads = 1;
            } finally {
                sidebarReaders.Remove(reader);
                if (sidebarLoad == loading) {
                    sidebarLoad = null;
                    if (ready && !IsDisposed) FillSidebar();
                }
                loading.Dispose();
            }
        }

        private void TrackThread(ChatRecord record, ChatSummary saved = null)
        {
            if (sidebarLoad != null) sidebarChanges.Add(record.Id);
            ChatSummary current = saved ?? History.Summarize(record);
            ChatSummary first = sidebarThreads.FirstOrDefault();
            if (first != null && first.Id == current.Id && first.Folder == current.Folder && first.Title == current.Title) return;
            sidebarThreads.RemoveAll(s => s.Id == record.Id);
            sidebarThreads.Insert(0, current);
            FillSidebar();
        }

        private void ShowSidebarMenu(string path, string id, Point location)
        {
            if (!CanNavigate) return;
            ClearMenu();
            if (id != null && jobs.ContainsKey(id)) {
                MenuItem("진행 중인 대화 열기", false, delegate { OpenChat(id); });
                MenuItem("이 작업 중지", false, delegate {
                    ChatJob job;
                    if (jobs.TryGetValue(id, out job)) StopJob(job);
                });
            } else if (id != null) {
                MenuItem("대화 제목 바꾸기", false, delegate { RenameThread(id); });
                MenuItem("대화 삭제", false, delegate { DeleteThread(id); });
            } else {
                MenuItem("이 프로젝트에서 새 대화", false, delegate { StartThread(path); });
                MenuItem("탐색기에서 폴더 열기", false, delegate {
                    try { Workspace.CheckRoot(path); Ui.Open(path); }
                    catch (Exception e) { Notice(Ui.Error(e)); }
                });
                MenuItem("프로젝트 목록에서 제거", false, delegate {
                    try {
                        SaveProjects(ProjectFolders().Where(p => !String.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList());
                        FillSidebar();
                    } catch (Exception e) { Notice(Ui.Error(e)); }
                });
            }
            menu.Show(location);
        }

        private void RenameThread(string id)
        {
            if (jobs.ContainsKey(id)) return;
            try {
                ChatRecord record = conversation != null && conversation.Id == id ? conversation : History.Read(id);
                using (var dialog = new Form { Text = "대화 제목 바꾸기", Font = Design.Type(15),
                    ClientSize = new Size(Px(365), Px(107)), StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false }) {
                    var name = new TextBox { Text = record.Title ?? "", MaxLength = 120, AccessibleName = "대화 제목" };
                    var ok = new Button { Text = "저장", DialogResult = DialogResult.OK };
                    var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel };
                    name.SetBounds(Px(14), Px(15), Px(337), Px(30));
                    ok.SetBounds(Px(180), Px(60), Px(80), Px(30));
                    cancel.SetBounds(Px(270), Px(60), Px(80), Px(30));
                    name.TextChanged += delegate { ok.Enabled = !String.IsNullOrWhiteSpace(name.Text); };
                    ok.Enabled = !String.IsNullOrWhiteSpace(name.Text);
                    dialog.Controls.AddRange(new Control[] { name, ok, cancel });
                    dialog.AcceptButton = ok;
                    dialog.CancelButton = cancel;
                    dialog.Shown += delegate { name.Focus(); name.SelectAll(); };
                    if (dialog.ShowDialog(this) != DialogResult.OK || name.Text.Trim() == record.Title) return;
                    string before = record.Title;
                    record.Title = name.Text.Trim();
                    try { History.Save(record); }
                    catch { record.Title = before; throw; }
                    TrackThread(record);
                }
            } catch (Exception e) { Notice(Ui.Error(e)); }
        }

        private void DeleteThread(string id)
        {
            if (jobs.ContainsKey(id)) return;
            if (MessageBox.Show(this, "선택한 대화를 삭제할까요? 삭제한 대화는 복구할 수 없습니다.",
                "대화 삭제", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try {
                History.Delete(id);
                if (sidebarLoad != null) sidebarChanges.Add(id);
                sidebarThreads.RemoveAll(s => s.Id == id);
                if (conversation != null && conversation.Id == id) ResetChat();
                drafts.Remove(id);
                threadModes.Remove(id);
                runStates.Remove(id);
                threadErrors.Remove(id);
                FillSidebar();
            } catch (Exception e) { Notice(Ui.Error(e)); }
        }

        private void OpenChat(string id)
        {
            if (!CanNavigate) return;
            try {
                if (conversation != null && conversation.Id == id) { CloseSidebarDrawer(); return; }
                ChatJob live;
                if (jobs.TryGetValue(id, out live)) { ShowJob(live); return; }
                var storage = History;
                ChatRecord saved = storage.Read(id);
                string recoveryWarning = null;
                if (saved.Pending) {
                    try { storage.Recover(saved, new Workspace(saved.Folder, Path.Combine(profile.DirectoryPath, "Backups"), r => false, s => { })); }
                    catch (Exception e) { recoveryWarning = "이전 작업의 적용 상태를 확인하지 못했습니다. " + Ui.Error(e); }
                }
                SwitchView(null, false);
                conversation = saved;
                folder = saved.Folder;
                runStates.Remove(id);
                sidebar.SetRunStates(runStates);
                Model previous = choices.FirstOrDefault(m => m.Id == saved.Model);
                chosen = null;
                reasoning = null;
                if (previous != null) {
                    SelectModel(previous);
                    reasoning = previous.Efforts.Contains(saved.Effort) ? saved.Effort : null;
                    tier = previous.Speeds.Contains(saved.Speed) ? saved.Speed : null;
                }
                RestoreDraft(id);
                chat.BeginReplay();
                try { Agent.Replay(saved, Log); }
                finally { chat.Finish(); chat.ScrollToEnd(); }
                if (recoveryWarning != null) Log("error", recoveryWarning);
                string issue;
                if (threadErrors.TryGetValue(id, out issue)) Log("error", issue);
                if (previous == null) Log("status", choices.Count == 0 ? "모델 목록을 불러온 뒤 이어서 작업하세요." :
                    "이전 모델을 사용할 수 없어요. 이어서 작업할 모델을 선택하세요.");
                if (!Directory.Exists(folder)) Log("error", "기존 작업 폴더를 찾을 수 없습니다. " + folder);
                CloseSidebarDrawer();
                UpdateControls();
            } catch (Exception e) { Notice(Ui.Error(e)); }
        }

        private void ShowAccountMenu()
        {
            ClearMenu();
            if (profile.Guest != null) {
                MenuItem("공용 PC 로그아웃…", false, async delegate { await ConfirmLogout(profile.Guest); });
                menu.Show(account, new Point(account.Width, account.Height), ToolStripDropDownDirection.BelowLeft);
                return;
            }
            ToolStripMenuItem unfinished = null;
            foreach (Account a in profile.Data.Accounts) {
                Account entry = a;
                bool pending = String.IsNullOrEmpty(entry.Subject) && String.IsNullOrEmpty(entry.Access);
                if (pending && unfinished == null) unfinished = new ToolStripMenuItem("완료하지 않은 연결");
                MenuItem(entry.ToString(), entry == selected, async delegate {
                    if (entry != selected) {
                        selected = entry;
                        folder = selected.Folder;
                        if (!String.IsNullOrEmpty(entry.Subject)) profile.Data.Active = entry.ClientId;
                        else profile.Data.Pending = entry.ClientId;
                        choices.Clear();
                        chosen = null;
                        ResetChat();
                    }
                    if (entry.Enabled) await Run("모델 확인 중", async ct => { profile.Save(); await LoadModels(ct); });
                    else await StartLogin(entry);
                }, pending ? unfinished.DropDownItems : menu.Items);
            }
            if (selected != null) MenuItem("이 계정으로 다시 로그인", false, async delegate { await StartLogin(selected); });
            int number = 0;
            foreach (var history in profile.Histories) {
                string label = "이전 대화로 로그인" + (profile.Histories.Count == 1 ? "" : " " + (++number));
                MenuItem(label, false, async delegate { await StartLogin(new Account { ClientId = history.ClientId }); });
            }
            MenuItem("새 계정 또는 워크스페이스 연결", false, async delegate { await StartNewLogin(); });
            MenuItem("공용 PC 로그인 · Chrome 게스트", false, async delegate { await StartGuest(); });
            if (unfinished != null) menu.Items.Add(unfinished);
            if (selected != null)
                MenuItem("이 계정 로그아웃…", false, async delegate { await ConfirmLogout(selected); });
            if (profile.Data.Accounts.Any(a => a != selected)) {
                var stored = new ToolStripMenuItem("다른 저장된 연결 로그아웃…");
                foreach (Account entry in profile.Data.Accounts.Where(a => a != selected))
                    MenuItem(entry.ToString(), false, async delegate { await ConfirmLogout(entry); }, stored.DropDownItems);
                menu.Items.Add(stored);
            }
            menu.Items.Add(new ToolStripSeparator());
            MenuItem("ChatGPT 로그인 연결 관리", false, delegate {
                try { Ui.Open("https://chatgpt.com/settings/security?view=linked-apps"); }
                catch (Exception e) { Notice(Ui.Error(e)); }
            });
            MenuItem("ChatGPT 사용량 관리", false, delegate { OpenUsage(); });
            MenuItem("글꼴 라이선스", false, delegate {
                using (var reader = new StreamReader(Design.Resource("font-license")))
                using (var dialog = new Form { Text = "Pretendard · SIL Open Font License", Size = new Size(620, 460), StartPosition = FormStartPosition.CenterParent }) {
                    dialog.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                        Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", "\r\n") });
                    dialog.ShowDialog(this);
                }
            });
            menu.Show(account, new Point(account.Width, account.Height), ToolStripDropDownDirection.BelowLeft);
        }

        private void ShowModelMenu()
        {
            ClearMenu();
            menu.MinimumSize = new Size(Math.Min(Px(350), Screen.FromControl(this).WorkingArea.Width - Px(12)), 0);
            foreach (Model candidate in choices) {
                Model entry = candidate;
                var item = new ModelItem(entry, entry == chosen, Px(96));
                item.Click += delegate {
                    SelectModel(entry);
                    RememberModel();
                    UpdateControls();
                    prompt.Focus();
                };
                menu.Items.Add(item);
            }
            if (choices.Count > 0) menu.Items.Add(new ToolStripSeparator());
            if (chosen != null && chosen.Speeds.Count > 0) {
                var speeds = new ToolStripMenuItem("응답 속도   ·   " + Model.SpeedName(tier));
                SpeedItems(speeds.DropDownItems);
                menu.Items.Add(speeds);
            }
            if (jobs.Count == 0) MenuItem("모델 목록 새로 고침", false, async delegate { await Run("모델 확인 중", LoadModels); });
            menu.Show(model, Point.Empty, ToolStripDropDownDirection.AboveRight);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (ready && keys == (Keys.Control | Keys.V) && TryPasteImage()) return true;
            if (keys == (Keys.Control | Keys.O) && attach.Enabled) { ChooseFiles(); return true; }
            if (keys == (Keys.Control | Keys.N) && CanNavigate) { StartThread(folder); return true; }
            if (keys == (Keys.Control | Keys.B)) { toggleSidebar.PerformClick(); return true; }
            if (keys == (Keys.Control | Keys.M) && model.Enabled) { ShowModelMenu(); return true; }
            if (keys == Keys.Escape && running != null) { stop.PerformClick(); return true; }
            if (keys == Keys.Escape && CompactSidebar && sidebarCompactOpen) { CloseSidebarDrawer(); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }

        private void ChooseFiles()
        {
            using (var dialog = new OpenFileDialog { Title = "프로그램 진단 · 이미지 첨부 · 작업 파일 참조", InitialDirectory = InspectingPc ?
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) : folder ??
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Filter = "모든 파일 (*.*)|*.*|Office 문서|*.doc;*.docx;*.docm;*.xls;*.xlsx;*.xlsm;*.ppt;*.pptx;*.pptm|프로그램 및 바로가기 (*.exe;*.lnk)|*.exe;*.lnk|이미지 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
                Multiselect = true, CheckFileExists = true, RestoreDirectory = true, DereferenceLinks = false }) {
                if (dialog.ShowDialog(this) == DialogResult.OK) AddReferences(dialog.FileNames);
            }
        }

        private void ImageStatus(string message)
        {
            status.Text = message;
            hints.SetToolTip(status, message);
        }

        private void RefreshImages()
        {
            for (int i = 0; i < imageChips.Count; i++) {
                var chip = imageChips[i];
                chip.SetImage(i < pendingImages.Count ? pendingImages[i] : null);
                hints.SetToolTip(chip, chip.Attachment == null ? "" :
                    chip.AccessibleDescription + "\n보내면 이 이미지가 모델에 전달됩니다.");
            }
            UpdateControls();
        }

        private void InsertReferences(string paths)
        {
            if (paths.Length == 0) return;
            int pos = prompt.SelectionStart;
            if (pos > 0 && !Char.IsWhiteSpace(prompt.Text[pos - 1])) paths = " " + paths;
            if (paths.Length + prompt.TextLength - prompt.SelectionLength > prompt.MaxLength)
                throw new IOException("입력 가능한 글자 수를 초과합니다. 파일 수를 줄여 주세요.");
            prompt.SelectedText = paths;
            prompt.ScrollToCaret();
        }

        internal void AddReferences(string[] files)
        {
            if (files == null || files.Length == 0 || preparingImages || running != null) return;
            try {
                var images = files.Where(ChatImage.IsSupportedFile).ToArray();
                var programs = files.Where(Workspace.ProgramFile).Select(Workspace.CheckProgram).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var documents = files.Where(OfficeTools.IsDocument).Select(Workspace.CheckDocument).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var other = files.Where(f => !ChatImage.IsSupportedFile(f) && !Workspace.ProgramFile(f) && !OfficeTools.IsDocument(f)).ToArray();
                if (pendingImages.Count + images.Length > ChatImage.MaxCount) {
                    ImageStatus("한 번에 이미지 " + ChatImage.MaxCount + "장까지 첨부할 수 있습니다.");
                    return;
                }
                string paths = "";
                if (other.Length > 0) {
                    if (folder == null) { ChooseFolder(); if (folder == null) return; }
                    var workspace = new Workspace(folder, null, r => false, s => { });
                    paths = String.Join(" ", other.Select(workspace.Reference)) + " ";
                }
                if (documents.Length > 0) {
                    if (folder == null && !StartInspection()) return;
                    foreach (string doc in documents) {
                        paths += "이번 요청의 Office 문서 \"" + doc + "\" ";
                        programDraft.Add(doc);
                    }
                    ImageStatus("문서 추가 · 진단 시 경로와 검사 결과를 모델에 전달합니다.");
                }
                if (programs.Length > 0) {
                    if (folder == null && !StartInspection()) return;
                    foreach (string program in programs) {
                        paths += "진단 대상 \"" + program + "\" ";
                        programDraft.Add(program);
                    }
                    ImageStatus("진단 대상 추가 · 실행하거나 전송하지 않았습니다.");
                }
                if (images.Length == 0) {
                    InsertReferences(paths);
                    prompt.Focus();
                } else {
                    PrepareImages(() => images.Select(ChatImage.FromFile).ToArray(), paths);
                }
            } catch (Exception e) { Notice(Ui.Error(e)); }
        }

        internal bool TryPasteImage()
        {
            if (!ready || !workspaceSurface.Visible || running != null) return false;
            try {
                if (Clipboard.ContainsFileDropList()) {
                    string[] paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (paths.Length == 0 || !paths.All(p => Workspace.ProgramFile(p) || OfficeTools.IsDocument(p))) return false;
                    AddReferences(paths);
                    return true;
                }
                if (!Clipboard.ContainsImage()) return false;
                if (preparingImages) { ImageStatus("앞선 이미지 첨부를 준비하고 있습니다."); return true; }
                if (pendingImages.Count >= ChatImage.MaxCount) {
                    ImageStatus("한 번에 이미지 " + ChatImage.MaxCount + "장까지 첨부할 수 있습니다.");
                    return true;
                }
                ClipboardImageSize.Check();
                Image source = Clipboard.GetImage();
                if (source == null) { ImageStatus("클립보드 이미지를 읽지 못했습니다. 다시 복사해 주세요."); return true; }
                // Clipboard access stays on the STA. Decode and scale sequentially on a worker.
                PrepareImages(() => { using (source) return new[] { ChatImage.FromClipboardImage(source) }; }, "");
                return true;
            } catch (Exception e) { ImageStatus("클립보드를 읽지 못했습니다. " + Ui.Error(e)); return true; }
        }

        private async void PrepareImages(Func<ChatImage[]> load, string paths)
        {
            int draft = imageDraft;
            preparingImages = true;
            ImageStatus("첨부할 이미지 준비 중");
            UpdateControls();
            try {
                ChatImage[] prepared = await Task.Run(load);
                if (!ready || closing || IsDisposed || draft != imageDraft) return;
                InsertReferences(paths);
                pendingImages.AddRange(prepared);
                RefreshImages();
                ImageStatus("이미지 " + pendingImages.Count + "장 첨부됨 · 보내면 모델에 전달됩니다.");
                prompt.Focus();
            } catch (Exception e) {
                if (ready && !closing && !IsDisposed && draft == imageDraft) ImageStatus(Ui.Error(e));
            } finally {
                preparingImages = false;
                if (ready && !IsDisposed) UpdateControls();
            }
        }

        internal bool StartInspection()
        {
            if (!CanNavigate) return false;
            try {
                Workspace.CheckRoot(profile.DirectoryPath);
                string parent = Path.GetDirectoryName(InspectionFolder);
                Directory.CreateDirectory(parent);
                Workspace.CheckRoot(parent);
                Directory.CreateDirectory(InspectionFolder);
                bool same = InspectingPc;
                if (!SetProject(InspectionFolder, true)) return false;
                if (same) ResetChat(conversation == null);
                CloseSidebarDrawer();
                prompt.Focus();
                return true;
            } catch (Exception e) { Notice(Ui.Error(e)); return false; }
        }

        private void ChooseFolder()
        {
            using (var dialog = new FolderBrowserDialog { Description = "프로젝트로 사용할 작업 폴더를 선택하세요.", SelectedPath = folder ?? "" }) {
                if (dialog.ShowDialog(this) == DialogResult.OK && SetProject(dialog.SelectedPath, true)) CloseSidebarDrawer();
            }
        }

        private void SaveProjects(List<string> projects)
        {
            var previous = profile.Data.ProjectFolders;
            profile.Data.ProjectFolders = projects;
            try { profile.Save(); }
            catch { profile.Data.ProjectFolders = previous; throw; }
        }

        internal bool SetProject(string path, bool register)
        {
            if (!CanNavigate) return false;
            try {
                path = new DirectoryInfo(path).FullName;
                Workspace.CheckRoot(path);
                bool same = String.Equals(folder, path, StringComparison.OrdinalIgnoreCase);
                if (same && !register) return true;
                var projects = ProjectFolders().ToList();
                bool add = register && !projects.Contains(path, StringComparer.OrdinalIgnoreCase);
                if (add) projects.Add(path);
                string lastFolder = selected == null ? null : selected.Folder;
                if (selected != null) selected.Folder = path;
                try {
                    if (add || (register && profile.Data.ProjectFolders == null)) SaveProjects(projects);
                    else if (selected != null) profile.Save();
                } catch {
                    if (selected != null) selected.Folder = lastFolder;
                    throw;
                }
                bool firstFolder = folder == null && conversation == null;
                if (!same) ResetChat(firstFolder);
                folder = path;
                if (!same && !firstFolder) RestoreDraft(NewDraftKey);
                else UpdateControls();
                FillSidebar();
                if (!CompactSidebar || !sidebarCompactOpen) prompt.Focus();
                return true;
            } catch (Exception e) {
                Notice(Ui.Error(e));
                return false;
            }
        }

        private void CloseSidebarDrawer()
        {
            if (CompactSidebar && sidebarCompactOpen) {
                sidebarCompactOpen = false;
                PerformLayout();
            }
            prompt.Focus();
        }

        private void StartThread(string path)
        {
            if (!CanNavigate) return;
            if (path != null && !String.Equals(folder, path, StringComparison.OrdinalIgnoreCase)) {
                if (!SetProject(path, false)) return;
            } else {
                bool restore = conversation != null;
                ResetChat();
                if (restore) RestoreDraft(NewDraftKey);
                else drafts.Remove(NewDraftKey);
            }
            CloseSidebarDrawer();
        }

        private void ResetChat(bool keepImageDraft = false)
        {
            SwitchView(null, keepImageDraft);
        }

        internal Task StartNewLogin()
        {
            if (running == null) return StartLogin(null);
            if (loginUrl != null && !restartLogin) {
                restartLogin = true;
                fresh.Enabled = false;
                running.Cancel();
            }
            return Task.CompletedTask;
        }

        private bool guestLogin;

        private async Task StartGuest()
        {
            if (!CanNavigate || jobs.Count != 0 || profile.Guest != null) return;
            if (profile.Histories.Count <= 1) {
                var prior = profile.Histories.FirstOrDefault();
                await StartLogin(prior == null ? null : new Account { ClientId = prior.ClientId }, true);
                return;
            }
            ClearMenu();
            int n = 0;
            foreach (var link in profile.Histories) {
                MenuItem("공용 PC · 이전 대화 " + (++n), false, async delegate {
                    await StartLogin(new Account { ClientId = link.ClientId }, true);
                });
            }
            MenuItem("공용 PC · 새 연결", false, async delegate { await StartLogin(null, true); });
            menu.Show(account, new Point(account.Width, account.Height), ToolStripDropDownDirection.BelowLeft);
        }

        private async Task StartLogin(Account existing, bool guest = false)
        {
            if (running != null || jobs.Count != 0) return;
            guestLogin = guest;
            returningLogin = existing != null;
            await Run("브라우저에서 로그인해 주세요", async cancel => {
                Account previous = selected;
                Account next;
                try {
                    next = await login.SignIn(existing, url => {
                        loginUrl = url;
                        status.Text = returningLogin ? "기존 계정 연결 중" : "새 계정 연결 중";
                        UpdateControls();
                        try { (guest ? openGuest : openLogin)(url); }
                        catch (InvalidOperationException error) { Notice(error.Message); }
                        catch { Notice("로그인 주소를 복사해서 이 PC의 웹 브라우저에서 여세요."); }
                    }, cancel, () => {
                        loginUrl = null;
                        status.Text = "로그인 응답 확인 중";
                        UpdateControls();
                    }, guest);
                } finally {
                    if (!guest && (selected == null || (!selected.Enabled && String.IsNullOrEmpty(selected.Subject)))) {
                        Account pending = profile.Data.Accounts.FirstOrDefault(a => a.ClientId == profile.Data.Pending);
                        if (pending != null) selected = pending;
                    }
                }
                loginUrl = null;
                selected = next;
                choices.Clear();
                chosen = null;
                if (previous != next) {
                    folder = previous == null && folder != null ? folder : next.Folder;
                    ResetChat();
                }
                if (!next.Enabled) {
                    Notice("로그인은 완료됐어요. 작업을 시작하려면 다시 로그인해 ChatGPT 플랜 사용을 허용하세요.");
                    return;
                }
                if (guest) {
                    Notice("공용 PC 로그인입니다. 마루를 닫으면 로그아웃합니다. 지금 Chrome 게스트 창을 모두 닫아 주세요.\r\n\r\n저장된 대화는 같은 계정으로 다시 로그인하면 열 수 있습니다. 모델 요청에는 플랜 사용량이 적용됩니다.", "공용 PC 로그인");
                } else if (!profile.Data.Welcomed) {
                    Notice("이 앱의 모델 요청에는 선택한 ChatGPT 플랜의 사용량 또는 크레딧이 적용됩니다.\r\n사용량 관리에서 한도와 사용 내역을 확인할 수 있어요.", "ChatGPT 플랜 연결");
                    profile.Data.Welcomed = true;
                    profile.Save();
                }
                await LoadModels(cancel);
            });
            if (restartLogin) {
                restartLogin = false;
                if (!closing && !IsDisposed) await StartLogin(null, guest);
            }
        }

        private async Task LoadModels(CancellationToken cancel)
        {
            string id = chosen == null ? selected.Model : chosen.Id;
            choices = await login.Models(selected, cancel);
            Model next = String.IsNullOrEmpty(id) ? choices[0] : choices.FirstOrDefault(m => m.Id == id);
            if (next == null) {
                ClearContextInfo();
                chosen = null;
                reasoning = null;
                tier = null;
                if (conversation != null) Log("status", "이전 모델이 목록에 없어요. 사용할 모델을 다시 선택하세요.");
            } else if (chosen != null && chosen.Id == next.Id) {
                if (chosen.ContextTokens != next.ContextTokens) ClearContextInfo();
                chosen = next;
                if (!next.Efforts.Contains(reasoning)) reasoning = null;
                if (!next.Speeds.Contains(tier)) tier = null;
            } else SelectModel(next);
        }

        private bool Approve(ChatJob job, Review review)
        {
            if (closing || job.Stop.IsCancellationRequested || job.Steering.PendingCount != 0) return false;
            if (job.Permission == Mode.ReadOnly) return false;
            bool previewLearn = (review.Title ?? "").StartsWith("웹 Microsoft Learn ", StringComparison.Ordinal);
            if (!previewLearn && (job.Permission == Mode.Full || !review.IsCommand && job.Permission == Mode.Files)) return true;
            if (job != CurrentRun) return false;
            using (var dialog = new ApprovalDialog(review)) {
                if (CanSteer) dialog.OfferSteering(EnterSteeringAtReview);
                approving = true;
                SetState(job, "승인 대기");
                PaintActivity();
                try { if (dialog.ShowDialog(this) != DialogResult.Yes || job != CurrentRun || InputSuperseded) return false; }
                finally { approving = false; SetState(job, "진행 중"); PaintActivity(); UpdateControls(); }
                if (!review.IsCommand && dialog.AllowFileChanges) {
                    mode = job.Permission = Mode.Files;
                    UpdateControls();
                }
                return true;
            }
        }

        private bool AskDesktopPermission(DesktopAccessDialog dialog)
        {
            if (InvokeRequired || IsDisposed || closing || CurrentRun == null || InputSuperseded)
                return false;
            if (CanSteer) dialog.OfferSteering(EnterSteeringAtReview);
            desktopDialog = dialog;
            approving = true;
            var job = CurrentRun;
            SetState(job, "승인 대기");
            PaintActivity();
            try { return dialog.ShowDialog(this) == DialogResult.OK && job == CurrentRun && !InputSuperseded; }
            finally { desktopDialog = null; approving = false; SetState(job, "진행 중"); PaintActivity(); UpdateControls(); }
        }

        private DesktopWindow PickDesktopWindow(string reason)
        {
            if (InvokeRequired || closing || CurrentRun == null || InputSuperseded ||
                (desktopOwner != null && desktopOwner != CurrentRun)) return null;
            EndDesktopAccess();
            desktopOwner = CurrentRun;
            // A scoped hotkey is available even while the selected program has focus.
            // It never observes other keystrokes, and is released at the end of this request.
            desktopHotkey = RegisterHotKey(Handle, DesktopStopId, 0x4006, (uint)Keys.F10);
            try {
                using (var dialog = new DesktopAccessDialog(reason, mode == Mode.ReadOnly, mode == Mode.Full, desktopHotkey)) {
                    if (!AskDesktopPermission(dialog) || dialog.Target == null) return null;
                    desktopTitle = dialog.Target.Title;
                    Text = (elevatedSession ? "Maru · 관리자" : "Maru") + " · " + desktopTitle;
                    status.Text = desktopHotkey ? "창 공유 중 · Ctrl+Shift+F10으로 중지" : "창 공유 중 · 마루에서 중지";
                    return dialog.Target;
                }
            } finally { if (desktopTitle == null) EndDesktopAccess(); }
        }

        private bool ApproveDesktopInput(string target, string detail, string reason)
        {
            if (InvokeRequired || desktopTitle == null || closing || desktopOwner != CurrentRun || running == null || InputSuperseded ||
                mode == Mode.ReadOnly) return false;
            if (mode == Mode.Full) return true;
            using (var dialog = new DesktopAccessDialog(target, detail, reason, desktopHotkey))
                return AskDesktopPermission(dialog);
        }

        private bool CanSteer { get { return !closing && running != null && !running.IsCancellationRequested && activeSteering != null && activeSteering.IsOpen; } }
        private bool InputSuperseded { get { return (running != null && running.IsCancellationRequested) ||
            (activeSteering != null && activeSteering.PendingCount != 0); } }

        private string QueueSteering(string value)
        {
            if (!CanSteer) return "현재 작업에는 추가 지시를 보낼 수 없습니다. 입력한 문구는 그대로 남아 있습니다.";
            TurnSteering target = activeSteering;
            string error;
            if (!target.TryQueue(value, out error)) return error;
            if (CurrentRun != null && CurrentRun.Question != null) CurrentRun.Question.Answer.TrySetResult(null);
            WakeWaitingJobs();
            if (activeSteering == target) chat.SetPendingSteering(target.PendingText());
            PaintActivity();
            return null;
        }

        private void SendSteeringDraft()
        {
            string value = prompt.Text;
            TurnSteering target = activeSteering;
            string error = QueueSteering(value);
            if (error == null) {
                if (prompt.Text == value && (activeSteering == target || target.PendingCount == 0)) prompt.Clear();
            }
            else ImageStatus(error);
            UpdateControls();
            prompt.Focus();
        }

        private bool EnterSteeringAtReview(IWin32Window owner)
        {
            if (!CanSteer) return false;
            using (var editor = new SteeringEditor(QueueSteering))
                return editor.ShowDialog(owner) == DialogResult.OK;
        }

        private async Task Submit()
        {
            if (!send.Enabled || running != null || closing || ActiveSlots >= Service.MaxParallelChats) return;
            string draftText = prompt.Text;
            ChatImage[] images = pendingImages.ToArray();
            if (images.Length > 0 && chosen != null && !chosen.SupportsImageInput) {
                ImageStatus("선택한 모델은 이미지를 볼 수 없습니다. 이미지 입력을 지원하는 모델을 선택해 주세요.");
                return;
            }
            string input = images.Length > 0 && String.IsNullOrWhiteSpace(draftText) ? "첨부한 이미지를 살펴보고 설명해 주세요." : draftText;
            string caption = Agent.ImageCaption(input, images);
            try {
                RememberModel();
                if (conversation == null) conversation = ChatRecord.New(selected.ClientId, folder, caption);
                var documents = new List<string>();
                foreach (string path in programDraft) {
                    if (input.IndexOf("\"" + path + "\"", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (OfficeTools.IsDocument(path)) { documents.Add(path); continue; }
                    if (conversation.LaunchTargets == null) conversation.LaunchTargets = new List<string>();
                    if (!conversation.LaunchTargets.Contains(path, StringComparer.OrdinalIgnoreCase)) conversation.LaunchTargets.Add(path);
                }
                programDraft.Clear();
                conversation.Model = chosen.Id;
                conversation.Effort = reasoning;
                conversation.Speed = tier;
                await StartJob(input, caption, draftText, images, documents.ToArray());
            } catch (Exception error) {
                if (!closing) Notice(Ui.Error(error));
            }
        }

        private async Task Run(string label, Func<CancellationToken, Task> task)
        {
            if (globalOperation != null || jobs.Count != 0 || closing) return;
            globalOperation = new CancellationTokenSource();
            status.Text = label;
            UpdateControls();
            try { await task(running.Token); status.Text = ""; }
            catch (Exception e) {
                bool stopped = running.IsCancellationRequested;
                if (stopped && restartLogin) return;
                status.Text = stopped ? "중지됨" : "확인 필요";
                string message = stopped ? "작업을 중지했습니다. 이미 실행한 작업은 결과를 확인하세요." :
                    e is OperationCanceledException ? "서버 응답을 기다리다 시간이 지났습니다. 이미 실행한 작업을 확인한 뒤 이어서 요청하세요." : Ui.Error(e);
                if (!chat.Empty) Log("error", message);
                else if (!stopped) Notice(message);
                var error = e as ServiceError;
                if (selected != null && !selected.Enabled) {
                    choices.Clear();
                    chosen = null;
                    reasoning = null;
                    mode = Mode.Review;
                }
                if (error != null && error.IsLimit && MessageBox.Show(this, "ChatGPT 사용량 관리 화면을 열까요?", "사용 한도",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) OpenUsage();
            } finally {
                loginUrl = null;
                globalOperation.Dispose();
                globalOperation = null;
                UpdateControls();
                if (closing) BeginInvoke(new Action(Close));
            }
        }

        private void UpdateControls()
        {
            if (!ready || Disposing || IsDisposed) return;
            bool idle = running == null, connected = selected != null && selected.Enabled, waiting = loginUrl != null;
            bool empty = chat.Empty || waiting;
            home.Visible = empty;
            chat.Visible = !empty;
            check.Enabled = account.Enabled = idle && jobs.Count == 0 && !preparingImages;
            choose.Enabled = permission.Enabled = idle;
            reset.Enabled = CanNavigate;
            attach.Enabled = idle && !preparingImages;
            foreach (var chip in imageChips) chip.Enabled = attach.Enabled;
            sidebar.Enabled = CanNavigate;
            if (sidebarAccount != (selected == null ? null : selected.ClientId)) LoadSidebar();
            sidebar.ShowActive(folder, conversation == null ? null : conversation.Id);
            account.AccessibleDescription = selected == null ? "로그인" : selected.ToString();
            hints.SetToolTip(account, selected == null ? "로그인과 설정" : selected.ToString());
            choose.Text = folder == null ? "폴더 선택" : new DirectoryInfo(folder).Name;
            hints.SetToolTip(choose, folder ?? "이 PC의 작업 폴더 선택");
            model.Enabled = idle && connected;
            hints.SetToolTip(model, chosen == null ? (connected ? "사용할 모델을 선택하세요. (Ctrl+M)" : "로그인하면 사용 가능한 모델이 표시됩니다.") : chosen.Id + "  (Ctrl+M)\n" + chosen.Description);
            effort.Visible = activeSteering == null && connected && chosen != null && chosen.Efforts.Count > 0;
            effort.Enabled = idle;
            speed.Enabled = idle && connected;
            speed.Text = tier == null ? "속도" : Model.SpeedName(tier);
            speed.Tone = tier == null ? "plain" : "light";
            hints.SetToolTip(speed, "요청 속도 · " + Model.SpeedName(tier) + "\n가속하면 사용량이나 크레딧이 더 들 수 있어요.");
            effort.Text = String.IsNullOrEmpty(reasoning) ? "추론 기본값" : "추론 " + EffortName(reasoning);
            permission.Text = mode == Mode.Full ? "전체 권한" : mode == Mode.ReadOnly ? "읽기 전용" : mode == Mode.Files ? "파일 자동 수정" : "변경 전 확인";
            permission.AccessibleDescription = (elevatedSession ? "관리자 권한으로 실행 중 · " : "") + permission.Text;
            permission.Tone = mode == Mode.Full ? "warning" : "plain";
            permission.Invalidate();
            footer.ForeColor = mode == Mode.Full ? Color.FromArgb(168, 51, 21) : Design.Hint;
            usage.Visible = connected;
            plan.Visible = connected && contextInfo.Text.Length == 0;
            contextInfo.Visible = connected && contextInfo.Text.Length != 0;
            UpdatePlaceholder();
            send.Visible = idle;
            stop.Visible = !idle;
            steer.Visible = !idle && activeSteering != null;
            steer.Enabled = CanSteer && !String.IsNullOrWhiteSpace(prompt.Text);
            placeholder.Text = activeSteering == null ? "이 PC에서 할 일을 입력하세요" : "진행 중인 작업에 추가 지시를 입력하세요";
            stop.Enabled = running != null && !running.IsCancellationRequested && (CurrentRun == null || !CurrentRun.Saving);
            send.Enabled = idle && CanNavigate && ActiveSlots < Service.MaxParallelChats && connected && chosen != null && folder != null &&
                (pendingImages.Count > 0 || !String.IsNullOrWhiteSpace(prompt.Text));
            plan.Text = profile.Guest != null ? "공용 PC · 임시 로그인" : "ChatGPT 플랜 사용 중";
            title.Text = waiting && guestLogin ? "공용 PC 로그인" :
                waiting ? (returningLogin ? "기존 계정으로 로그인해 주세요" : "새 연결을 시작했어요") :
                !connected && selected != null ? "로그인을 이어갈까요?" : connected && InspectingPc ? "이 PC에서 어떤 문제가 있나요?" : "어떤 작업을 도와드릴까요?";
            subtitle.Text = waiting && guestLogin ? "Chrome 게스트 창인지 확인하고 로그인하세요." :
                waiting ? (returningLogin ? "워크스페이스 오류가 뜨면 아래에서 새 연결을 시작하세요." :
                "브라우저에서 사용할 계정과 워크스페이스를 선택하세요. Esc로 취소할 수 있어요.") :
                !connected && selected != null ? "이전에 선택한 계정과 워크스페이스로 계속합니다." :
                !connected ? "ChatGPT로 로그인하고 이 PC에서 파일을 찾거나 코드를 고쳐 보세요." :
                chosen == null ? "이 계정에서 사용할 수 있는 모델을 확인해 주세요." :
                folder == null ? "사이드바에서 ‘이 PC 점검’을 시작하거나 작업 폴더를 골라 주세요." :
                idle && ActiveSlots >= Service.MaxParallelChats ? "작업 3개가 진행 중입니다. 하나가 끝나면 작성한 요청을 보낼 수 있어요." :
                InspectingPc ? "증상을 적거나 + 버튼으로 문제가 있는 프로그램이나 바로가기를 선택하세요." :
                mode == Mode.Full ? "파일 변경과 PowerShell·CMD 명령을 확인 없이 실행해요." : "아래에 필요한 작업을 적어 주세요. 이 PC에서 바로 시작할게요.";
            action.Visible = waiting || !connected || chosen == null || folder == null;
            bool guestButton = !waiting && selected == null;
            fresh.Text = guestButton ? "공용 PC 로그인 · Chrome 게스트" : "새 계정 또는 워크스페이스 연결";
            hints.SetToolTip(fresh, guestButton ? "마루를 닫으면 로그아웃합니다. 로그인 후 게스트 창도 모두 닫으세요." :
                "기존 연결을 그대로 두고 새 계정이나 워크스페이스로 로그인합니다.");
            fresh.Visible = waiting ? returningLogin : idle && !connected && profile.Guest == null;
            fresh.Enabled = !restartLogin && jobs.Count == 0;
            action.Enabled = (idle && (jobs.Count == 0 || connected && choices.Count > 0)) || waiting;
            action.Text = waiting ? "로그인 주소 복사" : profile.Guest != null && !connected ? "공용 PC 로그아웃" :
                selected == null && (profile.Data.Accounts.Count > 0 || profile.Histories.Count > 1) ?
                "로그인할 연결 선택" : selected == null && profile.Histories.Count == 1 ? "이전 대화로 로그인" :
                !connected ? "Continue with ChatGPT" : chosen == null ?
                (choices.Count == 0 ? "모델 목록 불러오기" : "모델 선택") : "작업 폴더 선택";
            action.Symbol = waiting ? "" : !connected ? "login" : chosen != null ? "folder" : "";
            action.Tone = !waiting && !connected ? "black" : "blue";
            action.Invalidate();
            RefreshInteraction();
            PerformLayout();
        }

        private void ClearContextInfo()
        {
            if (contextInfo.Text.Length == 0) return;
            hints.Hide(contextInfo);
            hints.SetToolTip(contextInfo, null);
            contextInfo.AccessibleDescription = null;
            contextInfo.Text = "";
            contextInfo.Visible = false;
            plan.Visible = selected != null && selected.Enabled;
        }

        // Reuse the plan label's slot. Keep the status and stop controls available on narrow screens.
        private void ReportContext(int characters, int budget, int turns, int results)
        {
            if (!ready || closing || Disposing || IsDisposed || chosen == null) return;
            bool shortened = turns > 0 || results > 0;
            string amount = characters.ToString("N0") + "자";
            string detail = "최근 모델 입력 " + amount + "  ·  마루의 조정 기준 " + budget.ToString("N0") + "자\n" +
                "이미지와 임시 화면 정보를 제외한 대화와 도구 기록의 글자 수입니다.\n실제 토큰 사용량과 플랜 잔량은 별도입니다.";
            var worker = CurrentRun != null ? CurrentRun.Worker : agent;
            if (worker != null && worker.SkillCharacters + worker.LearnCharacters > 0)
                detail += "\n도구 결과 중 스킬 " + worker.SkillCharacters.ToString("N0") + "자 · Learn MCP " + worker.LearnCharacters.ToString("N0") + "자";
            if (shortened) detail += "\n사용자 지시를 유지하고 대화 " + turns.ToString("N0") + "건을 줄였습니다." +
                (results > 0 ? " (도구 결과 " + results.ToString("N0") + "건 포함)" : "") +
                "\n필요하면 모델이 이 대화의 이전 기록을 다시 조회할 수 있습니다.";
            contextInfo.Tone = shortened ? "light" : "plain";
            contextInfo.Text = (shortened ? "축약 · " : "입력 ") + amount;
            contextInfo.AccessibleDescription = detail;
            hints.SetToolTip(contextInfo, detail);
            plan.Visible = false;
            contextInfo.Visible = true;
        }



        private static string Duration(long seconds)
        {
            return seconds < 60 ? seconds + "초" : (seconds / 60) + "분 " + (seconds % 60) + "초";
        }

        private void PaintActivity()
        {
            var job = CurrentRun;
            if (job == null) return;
            long now = job.Watch.ElapsedMilliseconds;
            long quiet = (now - job.LastUpdate) / 1000;
            bool stopping = job.Stop.IsCancellationRequested;
            string label = stopping ? "중지하는 중" : approving ? "변경 확인을 기다리는 중" :
                job.Question != null ? "답변을 기다리는 중" :
                job.Waiting && desktopOwner != null && desktopOwner != job ? "화면 사용 중 · " + desktopOwner.Record.Title :
                job.Waiting ? "승인을 기다리는 중" : job.Phase;
            if (!stopping && job.Steering.PendingCount > 0)
                label = "추가 지시 " + job.Steering.PendingCount + "건 대기 · " + label;
            if (job.Received > 0 && !approving && !stopping) label += "   ·   " + job.Received.ToString("N0") + "자 수신";
            string time = "경과 " + Duration(now / 1000);
            if (job.Network && job.Question == null && !approving && !stopping && quiet >= 8)
                time = "새 응답 대기 " + Duration(quiet) + "   ·   " + time;
            if (activity.Text != label) activity.Text = label;
            if (elapsed.Text != time) elapsed.Text = time;
        }

        private static string DisplayResult(string raw)
        {
            if (!raw.StartsWith("{", StringComparison.Ordinal)) return raw;
            try {
                var result = Json.Parse(raw);
                if (result.ContainsKey("entry") && (result.ContainsKey("state") || result.ContainsKey("executableExists")))
                    return DisplayLaunchResult(result);
                string more = result.Number("next", -1) >= 0 || Object.Equals(result.Value("truncated"), true) ? "\n[일부 결과]" : "";
                if (result.Number("skipped") > 0) more += "\n[조회하지 못한 항목 " + result.Number("skipped") + "개]";
                if (result.ContainsKey("encoding") && result.ContainsKey("text"))
                    return (result.Text("text") == "" ? "빈 내용" : result.Text("text")) + more;
                foreach (string key in new[] { "entries", "matches" }) {
                    var list = result.Value(key) as System.Collections.IEnumerable;
                    if (list == null) continue;
                    string lines = String.Join("\n", list.OfType<string>());
                    return (lines.Length == 0 ? (key == "entries" ? "항목이 없어요." : "검색 결과가 없어요.") : lines) + more;
                }
            } catch (InvalidDataException) { }
            return raw;
        }

        private static string DisplayLaunchResult(Dictionary<string, object> result)
        {
            var lines = new List<string>();
            switch (result.Text("state")) {
                case "window_observed":
                    lines.Add(Object.Equals(result.Value("responding"), true) ? "창이 열렸고 응답했습니다." : "창이 열렸습니다. 응답 상태를 확인하세요.");
                    break;
                case "exited": lines.Add("최초 프로세스 종료 · 종료 코드 " + result.Value("exitCode")); break;
                case "running_without_window": lines.Add("프로세스가 실행 중이며 관찰 시간 안에 창이 나타나지 않았습니다."); break;
                case "start_failed": lines.Add("프로그램 시작 실패 · Windows 오류 " + result.Value("win32Error")); break;
                case "blocked": lines.Add("프로그램 실행을 보류했습니다."); break;
                case "observation_stopped": lines.Add("실행을 관찰하던 중 중지했습니다."); break;
                case "unobserved": lines.Add("프로그램 실행 결과를 확인할 수 없습니다."); break;
            }
            lines.Add("선택한 파일  " + result.Text("entry"));
            if (result.ContainsKey("existingCount")) {
                lines.Add("관찰 " + (result.Number("observedMs") / 1000.0).ToString("0.0") + "초  ·  기존 인스턴스 " +
                    result.Number("existingCount") + "개  ·  자식 프로세스 " + result.Number("childCount") + "개");
                lines.Add("새 창 " + result.Number("newWindowCount") + "개  ·  대화상자 " + result.Number("dialogCount") +
                    "개  ·  오류 의심 창 " + result.Number("errorDialogCount") + "개");
                if (Object.Equals(result.Value("observationLimited"), true)) lines.Add("일부 프로세스 또는 창만 확인할 수 있었습니다.");
            }
            if (result.Text("windowTitle").Length != 0) lines.Add("관찰한 창  " + result.Text("windowTitle"));
            if (result.ContainsKey("executableExists")) {
                lines.Add("실행 대상  " + result.Text("executable") + (Object.Equals(result.Value("executableExists"), true) ? "" : " (찾을 수 없음)"));
                lines.Add("작업 폴더  " + result.Text("workingDirectory"));
            }
            if (result.Text("detail").Length != 0) lines.Add(result.Text("detail"));
            var issues = result.Value("issues") as System.Collections.IEnumerable;
            if (issues != null) lines.AddRange(issues.OfType<string>());
            var events = result.Value("applicationLog") as Dictionary<string, object>;
            if (events != null) {
                if (events.Text("error").Length != 0) lines.Add("이벤트 로그 조회 오류  " + events.Text("error"));
                else {
                    var matches = events.Items("matches").ToList();
                    lines.Add("조회한 범위에서 관련 이벤트 " + matches.Count + "건");
                    if (Object.Equals(events.Value("limited"), true)) lines.Add("정해진 조회 범위까지 확인한 결과입니다.");
                    foreach (var item in matches) lines.Add(item.Text("timeUtc") + "  " + item.Text("source") + "  #" + item.Number("id") +
                        (item.Text("match") == "path" ? "  (경로 일치)" : item.Text("match") == "child_file_name" ?
                            "  (자식 파일 이름 일치 · " + item.Text("childName") + ")" : "  (파일 이름 일치)") +
                        "  " + item.Text("faultModule") + " " + item.Text("exceptionCode"));
                }
            }
            return String.Join("\n", lines);
        }

        private void Log(string type, string text)
        {
            chat.Add(type, type == "result" ? DisplayResult(text) : text);
            if (home.Visible) UpdateControls();
        }
    }
}
