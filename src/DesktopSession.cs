using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Owned by a single Ask. No handles, pixels or interaction credentials enter the saved conversation.
    internal sealed class DesktopSession
    {
        internal sealed class Snapshot
        {
            internal string Token;
            internal ChatImage Image;
        }
        internal sealed class Target
        {
            internal string Title;
            internal Func<Snapshot> Capture;
            internal Func<CancellationToken,string> Controls;
            internal Action<string,int,int> Click;
            internal Action<string,int,int,string> Scroll;
            internal Action<string,string> Type, Key, Window;
            internal Action<string> CheckInput;
        }
        private readonly Func<string,Target> pick;
        private readonly Func<string,string,string,bool> approve;
        private Target target;
        private Snapshot frame;
        private bool requested, inputDenied, used;
        internal string CaptureId { get; private set; }
        internal string ImageNote { get; private set; }
        internal ChatImage LatestImage { get { return frame == null ? null : frame.Image; } }
        internal DesktopSession(Func<string,DesktopWindow> choose, Func<string,string,string,bool> approveInput)
        {
            approve = approveInput;
            pick = reason => {
                DesktopWindow window = choose(reason);
                if (window == null) return null;
                var native = new DesktopControl();
                return new Target { Title = window.Title, Capture = () => {
                    var f = native.Capture(window);
                    return new Snapshot { Token = f.Token, Image = f.Image };
                }, Controls = ct => native.ReadControls(window, ct), Scroll = native.Scroll, Window = native.Arrange,
                    Click = native.Click, Type = native.TypeText, Key = native.PressKey, CheckInput = native.CheckInput };
            };
        }
        private DesktopSession(Func<string,Target> picker, Func<string,string,string,bool> approveInput)
        { pick = picker; approve = approveInput; }
        internal static DesktopSession WithTarget(Func<string,Target> picker, Func<string,string,string,bool> approveInput)
        { return new DesktopSession(picker, approveInput); }
        internal void Begin()
        {
            if (used) throw new InvalidOperationException("새 요청에서는 조작할 창을 다시 선택해야 합니다.");
            used = true;
        }
        private void DropFrame() { frame = null; CaptureId = null; ImageNote = null; }
        internal void End() { DropFrame(); target = null; inputDenied = requested = true; }
        internal static bool IsReader(string name)
        { return name == "desktop_capture" || name == "desktop_controls" || name == "desktop_switch"; }
        internal static bool IsTool(string name)
        { return IsReader(name) || IsInput(name); }
        internal static bool IsInput(string name)
        { return name == "desktop_click" || name == "desktop_type" || name == "desktop_key" ||
                name == "desktop_scroll" || name == "desktop_window"; }
        internal async Task<string> Run(string name, Obj args, string call, bool readOnly, CancellationToken cancel, Action beforeEffect = null)
        {
            cancel.ThrowIfCancellationRequested();
            string reason = args.Text("reason");
            if (reason.Length > 400 || String.IsNullOrWhiteSpace(reason)) throw new InvalidDataException("간단한 작업 이유를 지정하세요.");
            if (IsReader(name)) {
                DropFrame();
                // Explicit reselection replaces access rather than accumulating grants. A refusal
                // ends sharing for this turn and no operation can revive the old frame or picker.
                if (!requested || name == "desktop_switch" && target != null) {
                    if (beforeEffect != null) beforeEffect();
                    requested = true;
                    target = null;
                    target = pick(reason);
                    if (beforeEffect != null) beforeEffect();
                }
                if (target == null) return "사용자가 거절 · 이번 요청에서는 창 공유를 사용할 수 없습니다.";
                cancel.ThrowIfCancellationRequested();
                if (name == "desktop_controls") {
                    string snapshot = await Task.Run(() => {
                        if (beforeEffect != null) beforeEffect();
                        return target.Controls(cancel);
                    }, cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (String.IsNullOrEmpty(snapshot)) throw new IOException("창의 컨트롤을 확인하지 못했습니다.");
                    // Only the transport gets the names. A control overview is never an input token.
                    CaptureId = call;
                    ImageNote = snapshot;
                    return "선택한 창의 표준 컨트롤을 조회했습니다. 항목 이름과 상태는 기록에 저장하지 않습니다.";
                }
                var next = await Task.Run(() => { if (beforeEffect != null) beforeEffect(); return target.Capture(); }, cancel);
                cancel.ThrowIfCancellationRequested();
                if (next == null || next.Image == null || next.Image.Bytes.Length == 0 || String.IsNullOrEmpty(next.Token))
                    throw new IOException("선택한 창에서 사용할 수 있는 화면을 얻지 못했습니다.");
                frame = next;
                CaptureId = call;
                ImageNote = Json.Encode(new { frame_id = frame.Token, width = frame.Image.Width, height = frame.Image.Height,
                    coordinates = "pixels of this image, origin at top left" });
                return "선택한 창 화면 캡처 완료 · " + next.Image.Width + " × " + next.Image.Height + " · 이미지는 대화 기록에 저장하지 않습니다.";
            }
            if (!IsInput(name) || readOnly) throw new InvalidOperationException("창 조작 권한이 없습니다.");
            if (inputDenied || target == null) return "사용자가 거절 · 이번 요청에서는 창 입력을 사용할 수 없습니다.";
            if (frame == null || frame.Token != args.Text("frame_id"))
                throw new InvalidDataException("이 요청의 최신 창 캡처가 필요합니다. 먼저 desktop_capture로 화면을 확인하세요.");
            string token = frame.Token;
            string value, detail;
            Action execute;
            if (name == "desktop_click" || name == "desktop_scroll") {
                object ax = args.Value("x"), ay = args.Value("y");
                if (!(ax is int) || !(ay is int)) throw new InvalidDataException("캡처 이미지의 정수 좌표가 필요합니다.");
                int x = (int)ax, y = (int)ay;
                if (x < 0 || x >= frame.Image.Width || y < 0 || y >= frame.Image.Height)
                    throw new InvalidDataException("조작 좌표가 캡처 범위를 벗어났습니다.");
                if (name == "desktop_click") {
                    detail = "왼쪽 클릭 (" + x + ", " + y + ")";
                    execute = () => target.Click(token, x, y);
                } else {
                    value = args.Text("direction").ToUpperInvariant();
                    if (value != "UP" && value != "DOWN") throw new InvalidDataException("스크롤 방향은 UP 또는 DOWN입니다.");
                    detail = (value == "UP" ? "위" : "아래") + "로 스크롤 한 칸 (" + x + ", " + y + ")";
                    execute = () => target.Scroll(token, x, y, value);
                }
            } else if (name == "desktop_window") {
                value = args.Text("action").ToUpperInvariant();
                switch (value) {
                    case "ACTIVATE": detail = "창을 앞으로 가져오기"; break;
                    case "CENTER": detail = "같은 모니터 가운데로 창 이동"; break;
                    case "LEFT": detail = "같은 모니터 왼쪽으로 창 이동"; break;
                    case "RIGHT": detail = "같은 모니터 오른쪽으로 창 이동"; break;
                    default: throw new InvalidDataException("창 동작은 ACTIVATE, CENTER, LEFT 또는 RIGHT입니다.");
                }
                execute = () => target.Window(token, value);
            } else if (name == "desktop_type") {
                value = args.Text("text");
                if (value.Length == 0 || value.Length > 512 || value.Any(Char.IsControl))
                    throw new InvalidDataException("1~512자의 일반 텍스트 한 줄만 입력할 수 있습니다.");
                detail = "텍스트 입력\r\n" + value;
                execute = () => target.Type(token, value);
            } else {
                value = args.Text("key").ToUpperInvariant();
                if (!(" ENTER TAB ESCAPE BACKSPACE DELETE SPACE UP DOWN LEFT RIGHT HOME END PAGEUP PAGEDOWN ").Contains(" " + value + " ") ||
                    value.Length == 0 || !value.All(c => c >= 'A' && c <= 'Z'))
                    throw new InvalidDataException("지원하는 단일 키를 지정하세요.");
                detail = "키 누르기   " + value;
                execute = () => target.Key(token, value);
            }
            DropFrame();
            if (target.CheckInput != null) await Task.Run(() => target.CheckInput(token), cancel);
            cancel.ThrowIfCancellationRequested();
            if (beforeEffect != null) beforeEffect();
            bool accepted = approve != null && approve(target.Title, detail, reason);
            if (beforeEffect != null) beforeEffect();
            if (!accepted) {
                inputDenied = true;
                return "사용자가 거절 · 이번 요청의 창 입력을 중지했습니다.";
            }
            cancel.ThrowIfCancellationRequested();
            await Task.Run(() => {
                cancel.ThrowIfCancellationRequested();
                if (beforeEffect != null) beforeEffect();
                try { execute(); } catch (Exception e) { throw new DesktopInputUncertain(e); }
            }, cancel);
            return "선택한 창에 입력을 보냈습니다. 결과를 확인하려면 새로 캡처하세요.";
        }
    }
    internal sealed class DesktopInputUncertain : IOException
    {
        internal DesktopInputUncertain(Exception cause) : base("창 입력을 완료하지 못했습니다. 새 캡처로 현재 상태를 확인하세요. " + cause.Message, cause) { }
    }
}
