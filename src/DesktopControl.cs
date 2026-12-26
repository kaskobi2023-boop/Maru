using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal sealed class DesktopWindow
    {
        internal string Id, Title, ProcessName, Class;
        internal int Pid;
        internal long Started;
        internal IntPtr Hwnd;
        internal uint Tid;
        public override string ToString() { return Title + "   (" + ProcessName + ")"; }
    }

    internal sealed class DesktopFrame
    {
        internal string Token;
        internal ChatImage Image;
        internal DesktopWindow Window;
    }

    // All coordinates and all messages belong to the selected window's CLIENT area.
    // No desktop BitBlt, global SendInput, clipboard writes, hooks, or privilege changes.
    internal sealed partial class DesktopControl
    {
        [StructLayout(LayoutKind.Sequential)] struct Pt { internal int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct Rect { internal int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct GuiInfo {
            internal int Size, Flags;
            internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            internal Rect CaretRect;
        }
        delegate bool EnumProc(IntPtr hwnd, IntPtr unused);
        [DllImport("user32")] static extern bool EnumWindows(EnumProc callback, IntPtr unused);
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int capacity);
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32")] static extern bool GetClientRect(IntPtr hwnd, out Rect r);
        [DllImport("user32")] static extern bool ClientToScreen(IntPtr hwnd, ref Pt p);
        [DllImport("user32")] static extern bool ScreenToClient(IntPtr hwnd, ref Pt p);
        [DllImport("user32")] static extern IntPtr WindowFromPoint(Pt p);
        [DllImport("user32")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32",EntryPoint="SendMessageTimeoutW")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,
            uint msg, IntPtr wp, IntPtr lp, uint flags, uint milliseconds, out IntPtr result);
        [DllImport("gdi32")] static extern bool GdiFlush();
        [DllImport("user32")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
        [DllImport("user32")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32")] static extern bool GetGUIThreadInfo(uint tid, ref GuiInfo info);
        [DllImport("user32", EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32", EntryPoint="PostMessageW", SetLastError=true)] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("user32")] static extern uint MapVirtualKey(uint key, uint mode);
        [DllImport("user32")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32")] static extern bool CloseDesktop(IntPtr handle);
        [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("user32")] static extern IntPtr GetProcessWindowStation();
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr handle, int field, StringBuilder text, uint bytes, out uint needed);
        static readonly int Self = GetSelfPid();
        static int GetSelfPid() { using (var p = Process.GetCurrentProcess()) return p.Id; }
        static int printing;
        readonly object gate = new object();
        Dictionary<string,DesktopWindow> listed = new Dictionary<string,DesktopWindow>();
        string ticket;
        DesktopWindow last;
        Rectangle bounds;
        Size displayed;
        IntPtr capturedFocus;
        Stopwatch age;
        int sequence;
        const string Stale = "대상 창이나 입력 위치가 바뀌었습니다. 창을 다시 캡처하세요.";
        const string Other = "다른 창이 활성화되어 입력을 중단했습니다. 선택한 창을 앞으로 가져오고 다시 캡처하세요.";
        static IOException Fail(string text) { return new IOException(text); }

        static string ObjectName(IntPtr h) {
            var s = new StringBuilder(128); uint length;
            return h != IntPtr.Zero && GetUserObjectInformation(h, 2, s, (uint)s.Capacity*2, out length) ? s.ToString() : "";
        }
        static void DesktopCheck() {
            IntPtr input = OpenInputDesktop(0, false, 1);
            try {
                if (!String.Equals(ObjectName(GetProcessWindowStation()), "WinSta0", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(ObjectName(input), "Default", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(ObjectName(GetThreadDesktop(GetCurrentThreadId())), "Default", StringComparison.OrdinalIgnoreCase))
                    throw Fail("잠금 화면, 보안 데스크톱 또는 비대화형 세션에서는 창을 조작할 수 없습니다.");
            } finally { if (input != IntPtr.Zero) CloseDesktop(input); }
        }
        static string ClassOf(IntPtr w) { var s = new StringBuilder(256); return GetClassName(w,s,s.Capacity)>0 ? s.ToString() : ""; }
        static bool Sensitive(string n) {
            return String.Equals(n,"consent",StringComparison.OrdinalIgnoreCase) || String.Equals(n,"CredentialUIBroker",StringComparison.OrdinalIgnoreCase)
                || String.Equals(n,"LogonUI",StringComparison.OrdinalIgnoreCase) || String.Equals(n,"winlogon",StringComparison.OrdinalIgnoreCase);
        }
        static bool Basic(IntPtr w) {
            if (w == IntPtr.Zero || !IsWindowVisible(w) || IsIconic(w) || GetAncestor(w,2) != w) return false;
            uint a; return !GetWindowDisplayAffinity(w,out a) || a == 0;
        }
        static void Identity(DesktopWindow w) {
            uint p;
            if (w == null || !Basic(w.Hwnd) || GetWindowThreadProcessId(w.Hwnd,out p) != w.Tid ||
                p != (uint)w.Pid || p == (uint)Self || w.Class != ClassOf(w.Hwnd)) throw Fail(Stale);
            try { using (var proc = Process.GetProcessById(w.Pid)) {
                if (Sensitive(proc.ProcessName) || proc.StartTime.ToUniversalTime().Ticks != w.Started) throw Fail(Stale);
            }} catch (SystemException) { throw Fail(Stale); }
        }
        internal DesktopWindow[] ListWindows() {
            DesktopCheck();
            var list = new List<DesktopWindow>();
            var ids = new Dictionary<string,DesktopWindow>();
            EnumWindows(delegate(IntPtr w, IntPtr u) {
                if (!Basic(w)) return true;
                uint pid; uint tid = GetWindowThreadProcessId(w, out pid);
                if (tid == 0 || pid == (uint)Self) return true;
                var title = new StringBuilder(256);
                if (GetWindowText(w,title,title.Capacity) <= 0) return true;
                try { using (var p = Process.GetProcessById((int)pid)) {
                    string name = p.ProcessName;
                    if (Sensitive(name)) return true;
                    var item = new DesktopWindow { Id=Guid.NewGuid().ToString("N"), Pid=(int)pid, Tid=tid, Hwnd=w, Title=title.ToString(),
                        ProcessName=name, Started=p.StartTime.ToUniversalTime().Ticks, Class=ClassOf(w) };
                    list.Add(item); ids.Add(item.Id,item);
                }} catch (SystemException) { } // not accessible to the current Windows user
                return list.Count < 160;
            },IntPtr.Zero);
            lock (gate) listed=ids;
            return list.ToArray();
        }
        static Rectangle BoundsOf(DesktopWindow w) {
            Pt origin=new Pt(); Rect r;
            if (!GetClientRect(w.Hwnd,out r) || !ClientToScreen(w.Hwnd,ref origin)) throw Fail(Stale);
            int width=r.R-r.L,height=r.B-r.T;
            ChatImage.CheckSize(width,height);
            return new Rectangle(origin.X,origin.Y,width,height);
        }
        static GuiInfo Gui(DesktopWindow w) {
            var g = new GuiInfo { Size=Marshal.SizeOf(typeof(GuiInfo)) };
            if (!GetGUIThreadInfo(w.Tid,ref g)) throw Fail(Stale);
            return g;
        }
        internal static bool EmptyCapture(Bitmap bitmap) {
            int w=bitmap.Width,h=bitmap.Height;
            var first=bitmap.GetPixel(0,0);
            if (!(first.R==0 && first.G==0 && first.B==0) &&
                !(first.R==219 && first.G==17 && first.B==203)) return false;
            for (int y=0;y<9;y++) for (int x=0;x<9;x++) {
                var c=bitmap.GetPixel((w-1)*x/8,(h-1)*y/8);
                if(c.R!=first.R || c.G!=first.G || c.B!=first.B) return false;
            }
            // Error consoles can contain a single short line on black. Sampling alone would lose it.
            byte[] row=new byte[w*3];
            BitmapData bits=bitmap.LockBits(new Rectangle(0,0,w,h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try {
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for(int i=0;i<row.Length;i+=3)
                        if(row[i]!=first.B || row[i+1]!=first.G || row[i+2]!=first.R) return false;
                }
                return true;
            } finally {bitmap.UnlockBits(bits);}
        }
        static ChatImage Render(DesktopWindow w,Rectangle b) {
            if (Interlocked.CompareExchange(ref printing,1,0) != 0) throw Fail("앞선 창 캡처가 아직 끝나지 않았습니다.");
            // PrintWindow is synchronous and some windows never service WM_PRINT. Keep at most one
            // budgeted bitmap/worker alive, even if the UI is closed while a target is unresponsive.
            var task=Task.Run(delegate {
                try {
                    IntPtr result;
                    if(SendMessageTimeout(w.Hwnd,0,IntPtr.Zero,IntPtr.Zero,3,400,out result)==IntPtr.Zero)
                        throw Fail("대상 창이 응답하지 않아 캡처하지 않았습니다.");
                    using (var bitmap=new Bitmap(b.Width,b.Height,PixelFormat.Format24bppRgb)) {
                        using (var g=Graphics.FromImage(bitmap)) {
                            g.Clear(Color.FromArgb(219,17,203));
                            IntPtr dc=g.GetHdc();
                            try { if (!PrintWindow(w.Hwnd,dc,1)) throw Fail("대상 앱이 창 캡처를 허용하지 않았습니다."); GdiFlush(); }
                            finally { g.ReleaseHdc(dc); }
                        }
                        if (EmptyCapture(bitmap)) throw Fail("창이 빈 화면을 반환했습니다. 앱이 캡처를 지원하지 않을 수 있습니다.");
                        return ChatImage.FromClipboardImage(bitmap);
                    }
                } finally { Interlocked.Exchange(ref printing,0); }
            });
            var finished=Task.WhenAny(task,Task.Delay(4500)).GetAwaiter().GetResult();
            if (finished!=task) {
                task.ContinueWith(t=>{ var ignored=t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                throw Fail("대상 창이 캡처에 응답하지 않았습니다.");
            }
            return task.GetAwaiter().GetResult();
        }
        internal DesktopFrame Capture(string id) {
            DesktopWindow w;
            lock (gate) { if (id==null || !listed.TryGetValue(id,out w)) throw Fail(Stale); }
            return Capture(w);
        }
        internal DesktopFrame Capture(DesktopWindow w) {
            int seq; lock(gate) { ticket=null; seq=++sequence; }
            DesktopCheck(); Identity(w); var b=BoundsOf(w); var before=Gui(w).Focus;
            var image=Render(w,b);
            DesktopCheck(); Identity(w); if (b!=BoundsOf(w)) throw Fail(Stale);
            IntPtr after=Gui(w).Focus;
            lock(gate) {
                if(seq!=sequence) throw Fail(Stale);
                ticket=Guid.NewGuid().ToString("N"); last=w; bounds=b; displayed=new Size(image.Width,image.Height);
                capturedFocus=before==after ? after : IntPtr.Zero; age=Stopwatch.StartNew();
                return new DesktopFrame { Window=w, Token=ticket, Image=image };
            }
        }
        void Match(string token) {
            if (token==null || token!=ticket || age==null || age.ElapsedMilliseconds>120000) throw Fail(Stale);
            DesktopCheck(); Identity(last);
            if (bounds!=BoundsOf(last) || !IsWindowEnabled(last.Hwnd)) throw Fail(Stale);
        }
        static void Foreground(DesktopWindow w,bool restore) {
            IntPtr fg=GetForegroundWindow(); if (fg==w.Hwnd) return;
            uint pid; GetWindowThreadProcessId(fg,out pid);
            if (pid!=(uint)Self) throw Fail(Other);
            if (!restore) return;
            if (!SetForegroundWindow(w.Hwnd)) throw Fail(Other);
            for(int i=0;i<10 && GetForegroundWindow()!=w.Hwnd;i++) Thread.Sleep(10);
            if (GetForegroundWindow()!=w.Hwnd) throw Fail(Other);
        }
        internal void CheckInput(string token) { lock(gate) { Match(token); Foreground(last,false); } }
        static void NoHeldKeys() {
            foreach(int k in new[]{1,2,4,16,17,18,91,92}) if((GetAsyncKeyState(k)&0x8000)!=0)
                throw Fail("마우스 버튼이나 보조키가 눌려 있어 입력을 중단했습니다.");
        }
        void Begin(string token) {
            Match(token); ticket=null; Foreground(last,true); DesktopCheck(); Identity(last);
            if (GetForegroundWindow()!=last.Hwnd || bounds!=BoundsOf(last)) throw Fail(Stale);
            NoHeldKeys();
        }
        bool Belongs(IntPtr h) {
            uint p;
            return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out p)==last.Tid && p==(uint)last.Pid && GetAncestor(h,2)==last.Hwnd;
        }
        static void Send(IntPtr target,uint message,int wp,int lp) {
            if(!PostMessage(target,message,new IntPtr(wp),new IntPtr(lp)))
                throw Fail("대상 앱이 입력을 받지 않았습니다. 권한을 높이지 않고 중단했습니다.");
        }
        IntPtr PointerTarget(int x,int y,out Pt point) {
            if(x<0 || y<0 || x>=displayed.Width || y>=displayed.Height) throw Fail("좌표가 캡처 범위 밖입니다.");
            point=new Pt { X=bounds.Left+(int)(((2L*x+1)*bounds.Width)/(2L*displayed.Width)),
                Y=bounds.Top+(int)(((2L*y+1)*bounds.Height)/(2L*displayed.Height)) };
            IntPtr h=WindowFromPoint(point);
            var g=Gui(last);
            if (!Belongs(h) || !IsWindowEnabled(h) || g.Capture!=IntPtr.Zero || g.MenuOwner!=IntPtr.Zero || g.MoveSize!=IntPtr.Zero)
                throw Fail("다른 창이 이 지점을 가리고 있거나 조작할 수 없습니다. 다시 캡처하세요.");
            return h;
        }
        internal void Click(string token,int x,int y) {
            lock(gate) {
                Begin(token);
                Pt point;
                IntPtr h=PointerTarget(x,y,out point);
                var local=point;
                if (!ScreenToClient(h,ref local) || local.X<0 || local.Y<0 || local.X>32767 || local.Y>32767 ||
                    GetForegroundWindow()!=last.Hwnd || WindowFromPoint(point)!=h || !Belongs(h)) throw Fail(Stale);
                int lp=(local.Y<<16)|(local.X&65535);
                Send(h,0x201,1,lp);
                if(Belongs(h)) Send(h,0x202,0,lp);
            }
        }
        internal void Scroll(string token,int x,int y,string direction) {
            if(direction!="UP" && direction!="DOWN") throw Fail("지원하지 않는 스크롤 방향입니다.");
            lock(gate) {
                Begin(token);
                Pt point;
                IntPtr h=PointerTarget(x,y,out point);
                // WM_MOUSEWHEEL uses signed screen coordinates, unlike WM_LBUTTONDOWN.
                if(point.X<short.MinValue || point.X>short.MaxValue || point.Y<short.MinValue || point.Y>short.MaxValue ||
                    GetForegroundWindow()!=last.Hwnd || WindowFromPoint(point)!=h || !Belongs(h)) throw Fail(Stale);
                Send(h,0x20a,(direction=="UP"?120:-120)<<16,(point.Y<<16)|(point.X&65535));
            }
        }
        [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd,out Rect rectangle);
        [DllImport("user32")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
        internal void Arrange(string token,string action) {
            if(action!="ACTIVATE" && action!="CENTER" && action!="LEFT" && action!="RIGHT") throw Fail("지원하지 않는 창 동작입니다.");
            lock(gate) {
                Begin(token);
                if(action=="ACTIVATE") return;
                var g=Gui(last);
                if(g.Capture!=IntPtr.Zero || g.MenuOwner!=IntPtr.Zero || g.MoveSize!=IntPtr.Zero) throw Fail(Stale);
                Rect outer;
                if(IsZoomed(last.Hwnd) || !GetWindowRect(last.Hwnd,out outer))
                    throw Fail("최대화된 창이나 크기를 확인할 수 없는 창은 이동할 수 없습니다.");
                var area=System.Windows.Forms.Screen.FromHandle(last.Hwnd).WorkingArea;
                int dx=area.Width-(outer.R-outer.L),dy=area.Height-(outer.B-outer.T);
                if(dx<0 || dy<0) throw Fail("창이 모니터의 작업 영역보다 커서 이동하지 않았습니다.");
                int left=area.Left+(action=="LEFT" ? 0 : action=="RIGHT" ? dx : dx/2);
                DesktopCheck(); Identity(last);
                if(GetForegroundWindow()!=last.Hwnd || BoundsOf(last)!=bounds || !IsWindowEnabled(last.Hwnd)) throw Fail(Stale);
                // Do not resize, reorder, or wait synchronously for an unrelated UI thread.
                if(!SetWindowPos(last.Hwnd,IntPtr.Zero,left,area.Top+dy/2,0,0,0x4000|0x200|0x10|0x4|0x1))
                    throw Fail("선택한 창을 이동할 수 없습니다.");
            }
        }
        IntPtr Focus() {
            var g=Gui(last); var h=g.Focus;
            if (GetForegroundWindow()!=last.Hwnd || !Belongs(h) || h!=capturedFocus || !IsWindowEnabled(h) ||
                g.MenuOwner!=IntPtr.Zero || g.MoveSize!=IntPtr.Zero || g.Capture!=IntPtr.Zero) throw Fail(Stale);
            string cls=ClassOf(h);
            if (cls.IndexOf("edit",StringComparison.OrdinalIgnoreCase)>=0 && (GetWindowLong(h,-16)&0x20)!=0)
                throw Fail("암호 입력란에는 마루가 입력할 수 없습니다.");
            return h;
        }
        internal void TypeText(string token,string text) {
            if(String.IsNullOrEmpty(text) || text.Length>512) throw Fail("한 번에 1~512자의 일반 텍스트를 입력하세요.");
            foreach(char c in text) if(Char.IsControl(c)) throw Fail("텍스트에 제어 문자가 있습니다. 줄바꿈은 별도 Enter 키로 보내세요.");
            lock(gate) {
                Begin(token); var h=Focus();
                foreach(char c in text) { if(Focus()!=h) throw Fail(Stale); Send(h,0x102,c,1); }
            }
        }
        static readonly Dictionary<string,int> Keys=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase) {
            {"Enter",13},{"Tab",9},{"Escape",27},{"Backspace",8},{"Delete",46},{"Space",32},{"Left",37},{"Up",38},{"Right",39},{"Down",40},
            {"Home",36},{"End",35},{"PageUp",33},{"PageDown",34}
        };
        internal void PressKey(string token,string key) {
            int k; if(key==null || !Keys.TryGetValue(key,out k)) throw Fail("지원하지 않는 키입니다.");
            lock(gate) {
                Begin(token); var h=Focus(); int lp=1|((int)MapVirtualKey((uint)k,0)<<16);
                if(k>=33 && k<=46) lp|=1<<24;
                Send(h,0x100,k,lp);
                if(Belongs(h)) Send(h,0x101,k,unchecked(lp|(int)0xc0000000));
            }
        }
    }
}
