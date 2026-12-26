using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Maru
{
    internal static class DesktopNativeChecks
    {
        [DllImport("user32")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32")] static extern bool AttachThreadInput(uint a,uint b,bool attach);
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner);
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        internal static void ActivateFixture(DesktopWindow w,Process fixture) {
            if(w==null || fixture==null || fixture.HasExited || w.Pid!=fixture.Id) throw new IOException("Missing owned fixture");
            string path=Path.GetFullPath(fixture.MainModule.FileName);
            string dir=Path.GetDirectoryName(path), name=Path.GetFileName(dir);
            Guid guid;
            bool localSample = Path.GetFileName(path)=="ExampleWindow.exe" && w.Title=="Maru Desktop Fixture" &&
                String.Equals(Path.GetDirectoryName(dir).TrimEnd('\\'),Path.GetTempPath().TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith("MaruDesktop-",StringComparison.Ordinal) && Guid.TryParseExact(name.Substring(12),"N",out guid);
            bool liveSample = String.Equals(path,Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase) &&
                w.Title.StartsWith("Maru UI test ",StringComparison.Ordinal) && w.Title.Length==19 &&
                w.Title.Substring(13).All(c=>Uri.IsHexDigit(c));
            if(!localSample && !liveSample)throw new IOException("Not a test fixture");
            if(GetForegroundWindow()!=w.Hwnd) {
                uint pid,from=GetWindowThreadProcessId(GetForegroundWindow(),out pid),me=GetCurrentThreadId();
                bool attached=from!=0 && from!=me && AttachThreadInput(me,from,true);
                try { BringWindowToTop(w.Hwnd);SetForegroundWindow(w.Hwnd); }
                finally { if(attached) AttachThreadInput(me,from,false); }
            }
            Wait(()=>GetForegroundWindow()==w.Hwnd);
        }
        static void Wait(Func<bool> condition) {
            var time=Stopwatch.StartNew(); while(time.ElapsedMilliseconds<6000) {
                try { if(condition()) return; } catch(IOException) { }
                Thread.Sleep(45);
            }
            throw new TimeoutException("Fixture state did not arrive");
        }
        static void Block(Action test,string label) { try {test();} catch(IOException) { Checks.Assert(true,label); return; } throw new Exception(label+" was allowed"); }
        internal static int Run() {
            string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"MaruDesktop-"+Guid.NewGuid().ToString("N"))).FullName;
            string exe=Path.Combine(root,"ExampleWindow.exe");
            Process fixture=null;
            try {
                using(var sparse=new Bitmap(512,240,System.Drawing.Imaging.PixelFormat.Format24bppRgb)){
                    Checks.Assert(DesktopControl.EmptyCapture(sparse),"a completely black unsupported capture is reported");
                    sparse.SetPixel(11,11,Color.White);
                    Checks.Assert(!DesktopControl.EmptyCapture(sparse),"tiny console output on black is kept even between sample points");
                }
                File.WriteAllText(Path.Combine(root,"Example.cs"),@"
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
class Overlay:Form {
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000000;return p;}}
}
class TestEdit:TextBox {
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x20a) File.WriteAllText(""wheel"",(m.WParam.ToInt32()>>16).ToString());
        base.WndProc(ref m);
    }
}
class Example {
 [STAThread] static void Main() {
   using(var f=new Form { Text=""Maru Desktop Fixture"", ClientSize=new Size(460,240), StartPosition=FormStartPosition.Manual,
       Location=new Point(105,105), TopMost=true, BackColor=Color.FromArgb(31,91,163), AutoScaleMode=AutoScaleMode.None })
   using(var t=new System.Windows.Forms.Timer{Interval=50})
   using(var cover=new Overlay{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,TopMost=true,BackColor=Color.Magenta}) {
     f.Menu=new MainMenu(new[]{new MenuItem(""View"",new[]{new MenuItem(""private-history"")})});
     f.ClientSize=new Size(460,240);
     var edit=new TestEdit { Bounds=new Rectangle(35,32,256,30),TabIndex=0 };
     var button=new Button { Text=""Apply"", Bounds=new Rectangle(35,92,160,45),TabIndex=1 };
     var pass=new TextBox { Bounds=new Rectangle(35,163,200,30),PasswordChar='*',Text=""do-not-copy-this-value"",TabIndex=2 };
     var check=new CheckBox { Bounds=new Rectangle(265,92,150,45),Text=""Active"",FlatStyle=FlatStyle.System,Checked=true,TabIndex=3 };
     var hidden=new Button { Text=""hidden-action"",Visible=false };
     f.Controls.AddRange(new Control[]{edit,button,pass,check,hidden});
     edit.TextChanged+=delegate {File.WriteAllText(""text"",edit.Text);};
     edit.KeyDown+=delegate(object s,KeyEventArgs e){File.WriteAllText(""key"",e.KeyCode.ToString());};
     button.Click+=delegate {File.WriteAllText(""clicked"",""ok"");};
     f.Shown+=delegate {f.Activate();edit.Focus();File.WriteAllText(""ready"",""ok"");};
     f.LocationChanged+=delegate {if(File.Exists(""arrange""))File.WriteAllText(""arranged"",""ok"");};
     DateTime end=DateTime.UtcNow.AddSeconds(55);
     t.Tick+=delegate {
       if(File.Exists(""done"")||DateTime.UtcNow>=end){f.Close();return;}
       if(File.Exists(""move"")){File.Delete(""move""); f.Left+=22;File.WriteAllText(""moved"",""ok"");}
       if(File.Exists(""show-cover"")){File.Delete(""show-cover"");cover.Bounds=new Rectangle(f.PointToScreen(new Point(3,3)),new Size(200,140));cover.Show(f);File.WriteAllText(""covered"",""ok"");}
       if(File.Exists(""hide-cover"")){File.Delete(""hide-cover"");cover.Hide();f.Activate();edit.Focus();File.WriteAllText(""uncovered"",""ok"");}
     };
     t.Start();Application.Run(f);
   }
 }
}");
                using(var compile=Process.Start(new ProcessStartInfo {
                    FileName=Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),"csc.exe"), WorkingDirectory=root,
                    Arguments="/nologo /target:winexe /platform:x86 /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:ExampleWindow.exe Example.cs",
                    UseShellExecute=false,CreateNoWindow=true })) {
                    if(!compile.WaitForExit(15000)||compile.ExitCode!=0) throw new IOException("Fixture build failed");
                }
                fixture=Process.Start(new ProcessStartInfo { FileName=exe,WorkingDirectory=root,UseShellExecute=false });
                Wait(()=>File.Exists(Path.Combine(root,"ready")));
                var d=new DesktopControl();
                var w=d.ListWindows().Single(o=>o.Pid==fixture.Id && o.Title=="Maru Desktop Fixture");
                // Test harness only. Give focus directly to the fixture just launched, without sending
                // any keyboard or mouse events to the user's previously foreground application.
                ActivateFixture(w,fixture);
                var f=d.Capture(w);
                using(var ms=new MemoryStream(f.Image.Bytes)) using(var img=new Bitmap(ms)) {
                    var c=img.GetPixel(8,8);
                    Checks.Assert(img.Width==460 && img.Height==240 && c.B>140 && c.R<50,"capture returns the actual external window client pixels");
                }
                Block(()=>d.Click("invalid-token",12,12),"unrecognized capture token refuses input");
                d.Click(f.Token,100,43);
                Block(()=>d.Click(f.Token,100,43),"capture token cannot be replayed after a click");
                Thread.Sleep(160);
                d.TypeText(d.Capture(w).Token,"한글 ABC 108");
                Wait(()=>File.Exists(Path.Combine(root,"text")) && File.ReadAllText(Path.Combine(root,"text"))=="한글 ABC 108");
                Checks.Assert(true,"targeted text reaches the external WinForms text field, including Korean");
                var oldOverview=d.Capture(w);
                string controls=d.ReadControls(w,CancellationToken.None);
                var overview=Json.Parse(controls);
                Checks.Assert(overview.Items("controls").Any(c=>c.Text("name")=="Apply") &&
                    overview.Items("controls").Any(c=>c.Text("name")=="Active" && c.Text("state")=="on"),
                    "Win32 overview reads button captions and checkbox state");
                Checks.Assert(overview.Items("menuBar").Any(c=>c.Text("name")=="View") &&
                    !controls.Contains("private-history") && !controls.Contains("hidden-action") &&
                    !controls.Contains("do-not-copy-this-value") && !controls.Contains("ABC 108"),
                    "overview excludes typed values, hidden controls and submenu history");
                Block(()=>d.Scroll(oldOverview.Token,100,43,"DOWN"),"text overview invalidates old input frame");
                var wheel=d.Capture(w);
                d.Scroll(wheel.Token,100,43,"DOWN");
                Wait(()=>File.Exists(Path.Combine(root,"wheel")) && File.ReadAllText(Path.Combine(root,"wheel"))=="-120");
                Checks.Assert(true,"one wheel step reaches the observed fixture control");
                Block(()=>d.Scroll(wheel.Token,100,43,"DOWN"),"spent wheel token cannot be replayed");
                d.PressKey(d.Capture(w).Token,"End");
                Wait(()=>File.Exists(Path.Combine(root,"key")) && File.ReadAllText(Path.Combine(root,"key"))=="End");
                Checks.Assert(true,"named key arrives through the native GUI message loop");
                d.Click(d.Capture(w).Token,100,110); Wait(()=>File.Exists(Path.Combine(root,"clicked")));
                Checks.Assert(true,"a screenshot-coordinate click activates a real external button");
                d.Click(d.Capture(w).Token,100,172); Thread.Sleep(160);
                Block(()=>d.TypeText(d.Capture(w).Token,"no"),"known native password field refuses text");
                var old=d.Capture(w);
                File.WriteAllText(Path.Combine(root,"move"),"");Wait(()=>File.Exists(Path.Combine(root,"moved")));
                Block(()=>d.Click(old.Token,100,110),"a moved target refuses the old coordinates");
                File.WriteAllText(Path.Combine(root,"show-cover"),"");Wait(()=>File.Exists(Path.Combine(root,"covered")));
                var obscured=d.Capture(w);
                using(var ms=new MemoryStream(obscured.Image.Bytes)) using(var img=new Bitmap(ms)) {
                    var c=img.GetPixel(8,8);Checks.Assert(c.B>140 && c.R<50,"overlapping window pixels do not leak into the target capture");
                }
                Block(()=>d.Click(obscured.Token,100,110),"an overlapping window cannot receive the click");
                Block(()=>d.Scroll(d.Capture(w).Token,100,110,"UP"),"an overlapping window cannot receive the scroll");
                File.WriteAllText(Path.Combine(root,"hide-cover"),"");Wait(()=>File.Exists(Path.Combine(root,"uncovered")));
                var oldFrame=d.Capture(w);
                d.Capture(w);
                Block(()=>d.PressKey(oldFrame.Token,"Enter"),"a replaced capture token cannot send keys");
                var active=d.Capture(w);
                d.Arrange(active.Token,"ACTIVATE");
                Block(()=>d.Arrange(active.Token,"RIGHT"),"activation spends the frame");
                File.WriteAllText(Path.Combine(root,"arrange"),"");
                d.Arrange(d.Capture(w).Token,"RIGHT");
                Wait(()=>File.Exists(Path.Combine(root,"arranged")));
                var movedFrame=d.Capture(w);
                Checks.Assert(movedFrame.Image.Width==460 && movedFrame.Image.Height==240,
                    "selected fixture moves without resizing");
                File.WriteAllText(Path.Combine(root,"done"),"");fixture.WaitForExit(6000);
                Block(()=>d.Capture(w),"closed target is rejected");
                return 0;
            } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
            finally {
                if(fixture!=null){File.WriteAllText(Path.Combine(root,"done"),"");if(!fixture.WaitForExit(3000))fixture.Kill();fixture.WaitForExit(3000);fixture.Dispose();}
                Directory.Delete(root,true);
            }
        }
    }
}
