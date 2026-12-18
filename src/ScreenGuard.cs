using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace LocalWatch {
    // Owned by the single sampling/action thread. All native points are physical pixels.
    sealed class ScreenGuard : IDisposable {
        [StructLayout(LayoutKind.Sequential)] struct Rect {public int l,t,r,b;}
        [StructLayout(LayoutKind.Sequential)] struct Msg {
            public IntPtr hwnd; public uint msg; public UIntPtr wp; public IntPtr lp; public uint time; public Point pt; public uint privateData;
        }
        delegate bool Visitor(IntPtr h,IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor cb,IntPtr data);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder b,int n);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out Rect rect,int size);
        [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] static extern int Cloak(IntPtr h,int key,out int value,int size);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint kind);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt,uint flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex,string cls,string text,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr instance,IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
        [DllImport("user32.dll")] static extern bool PeekMessage(out Msg msg,IntPtr h,uint a,uint b,uint flags);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg m);
        readonly Target spec;
        readonly Audio.Quiet quiet=new Audio.Quiet();
        readonly Log log;
        IntPtr hwnd,mask;
        uint pid;
        HashSet<IntPtr> baseline;
        long refreshMute;
        public bool Visible {get;private set;}
        public ScreenGuard(Target t,Log logger) { spec=t; log=logger; }
        public void Dispose() {
            if(mask!=IntPtr.Zero) { DestroyWindow(mask); mask=IntPtr.Zero; }
            if(!quiet.Restore() && log!=null) log.Alert("音量恢复失败，请检查系统音量合成器");
        }
        Rectangle Bounds() {
            Rect r;
            if(DwmGetWindowAttribute(hwnd,9,out r,16)!=0 && !GetWindowRect(hwnd,out r)) throw new Blocked("window_rect");
            if(r.r<=r.l || r.b<=r.t) throw new Blocked("window_rect");
            return Rectangle.FromLTRB(r.l,r.t,r.r,r.b);
        }
        static bool VisibleNow(IntPtr h) {
            int cloaked;
            return IsWindowVisible(h) && !IsIconic(h) && Cloak(h,14,out cloaked,4)==0 && cloaked==0;
        }
        static string Title(IntPtr h) {
            var b=new StringBuilder(8192);
            return GetWindowText(h,b,b.Capacity)>0?b.ToString():"";
        }
        bool Match(IntPtr h) {
            string name=Title(h);
            return name.Length>0 && spec.Title.IsMatch(name);
        }
        public bool Observe(long now,bool calibration=false) {
            var ids=new HashSet<uint>();
            using(var self=Process.GetCurrentProcess()) {
                foreach(var p in Process.GetProcessesByName(spec.Process))
                    using(p) if(p.Id!=self.Id) ids.Add((uint)p.Id);
            }
            var windows=new HashSet<IntPtr>();
            if(!EnumWindows((h,d)=>{
                uint owner;
                GetWindowThreadProcessId(h,out owner);
                if(ids.Contains(owner) && IsWindowVisible(h)) windows.Add(h);
                return true;
            },IntPtr.Zero)) throw new Blocked("window_enum");
            var matches=windows.Where(Match).ToArray();
            if(hwnd==IntPtr.Zero) {
                if(matches.Length==0) return false;
                if(matches.Length!=1) throw new Blocked("target_ambiguous");
                hwnd=matches[0]; GetWindowThreadProcessId(hwnd,out pid);
            }
            uint current;
            if(GetWindowThreadProcessId(hwnd,out current)==0 || pid!=current || !ids.Contains(pid)) throw new Blocked("target_replaced");
            if(!Match(hwnd)) throw new Blocked("target_title_changed");
            if(matches.Any(h=>h!=hwnd)) throw new Blocked("target_ambiguous");
            windows.Remove(hwnd);
            if(baseline==null) baseline=windows;
            if(spec.Watch && !baseline.SetEquals(windows)) throw new Blocked("window_list_changed");
            if(!IsWindowEnabled(hwnd)) throw new Blocked("window_disabled");
            Visible=VisibleNow(hwnd);
            if(calibration) return true;
            if(spec.Mute && now>=refreshMute) {
                Audio.Sample(ids.ToDictionary(id=>id,id=>(Audio.Reading)null),quiet);
                refreshMute=now+500;
            }
            if(spec.Cover) Cover();
            return true;
        }
        void Cover() {
            if(!VisibleNow(hwnd)) { Uncover(); return; }
            Rectangle b=Bounds();
            if(mask==IntPtr.Zero)
                mask=CreateWindowEx(0x08000088,"STATIC","",0x80000004u,b.X,b.Y,b.Width,b.Height,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if(mask==IntPtr.Zero) throw new Blocked("cover_failed");
            bool front=GetForegroundWindow()==hwnd;
            if(!front) SetWindowPos(mask,new IntPtr(-2),0,0,0,0,0x13);
            // Move with the target in Z order when another application is in front.
            IntPtr after=front?new IntPtr(-1):GetWindow(hwnd,3);
            uint flags=after==mask?0x0054u:0x0050u;
            if(!SetWindowPos(mask,after==mask?IntPtr.Zero:after,b.X,b.Y,b.Width,b.Height,flags))
                throw new Blocked("cover_failed");
            Msg msg;
            for(int i=0;i<20 && PeekMessage(out msg,mask,0,0,1);i++) DispatchMessage(ref msg);
        }
        void Uncover() {
            if(mask!=IntPtr.Zero && IsWindowVisible(mask)) { ShowWindow(mask,0); DwmFlush(); }
        }
        public void HideCover() { Uncover(); }
        public static Point Map(Rectangle r,int width,int height,int x,int y) {
            if(x<0||y<0||x>=width||y>=height) throw new Blocked("offset_range");
            return new Point(r.Left+(int)((long)x*r.Width/width),r.Top+(int)((long)y*r.Height/height));
        }
        Point Map(Rectangle b,int x,int y) { return Map(b,spec.Width,spec.Height,x,y); }
        void Own(Point p) {
            if(MonitorFromPoint(p,0)==IntPtr.Zero || GetAncestor(WindowFromPoint(p),2)!=hwnd)
                throw new Blocked("point_occluded_or_offscreen");
        }
        static int N(XElement x,string key) { return (int)x.Element(key); }
        static Bitmap Grab(Rectangle r) {
            if(r.Width<1 || r.Height<1 || r.Width>2048 || r.Height>2048) throw new Blocked("region_size");
            var b=new Bitmap(r.Width,r.Height);
            try {
                using(var g=Graphics.FromImage(b)) g.CopyFromScreen(r.Location,Point.Empty,r.Size,CopyPixelOperation.SourceCopy);
                return b;
            } catch { b.Dispose(); throw new Blocked("capture_failed"); }
        }
        internal static string Hash(Bitmap img) {
            // Fixed sampling grid allows comparison at different physical resolutions.
            var rgb=new byte[16*16*3];
            int k=0;
            for(int y=0;y<16;y++) for(int x=0;x<16;x++) {
                Color c=img.GetPixel((2*x+1)*img.Width/32,(2*y+1)*img.Height/32);
                rgb[k++]=c.R; rgb[k++]=c.G; rgb[k++]=c.B;
            }
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(rgb)).Replace("-","");
        }
        internal static bool Within(Color a,Color b,int t) {
            return Math.Abs(a.R-b.R)<=t && Math.Abs(a.G-b.G)<=t && Math.Abs(a.B-b.B)<=t;
        }
        void Inspect(Rectangle b,bool learn) {
            foreach(var n in spec.Pixels) {
                Point p=Map(b,N(n,"x"),N(n,"y"));
                Own(p);
                using(var bitmap=Grab(new Rectangle(p,new Size(1,1)))) {
                    var c=bitmap.GetPixel(0,0);
                    if(learn) n.Element("rgb").Value="#"+(c.ToArgb()&0xffffff).ToString("X6");
                    else if(!Within(c,ColorTranslator.FromHtml(n.Element("rgb").Value),N(n,"tolerance")))
                        throw new Blocked("pixel_mismatch");
                }
            }
            foreach(var n in spec.Regions) {
                Point p=Map(b,N(n,"x"),N(n,"y"));
                Point last=Map(b,N(n,"x")+N(n,"width")-1,N(n,"y")+N(n,"height")-1);
                Own(p); Own(last); Own(new Point(last.X,p.Y)); Own(new Point(p.X,last.Y));
                Own(new Point((last.X+p.X)/2,(last.Y+p.Y)/2));
                using(var bitmap=Grab(Rectangle.FromLTRB(p.X,p.Y,last.X+1,last.Y+1))) {
                    string hash=Hash(bitmap);
                    if(learn) n.Element("sha256").Value=hash;
                    else if(!String.Equals(n.Element("sha256").Value,hash,StringComparison.OrdinalIgnoreCase))
                        throw new Blocked("region_mismatch");
                }
            }
        }
        public void Learn() {
            Desktop.Require();
            if(!Observe(0,true) || !Visible) throw new Blocked("请在倒计时内切到唯一匹配的目标窗口");
            var b=Bounds(); Inspect(b,true);
            if(Bounds()!=b) throw new Blocked("window_moved");
        }
        public Point Prepare(Step a,CancellationToken token) {
            Desktop.Require();
            if(!Observe(0,true)) throw new Blocked("window_missing");
            Uncover();
            if(!Visible) ShowWindowAsync(hwnd,IsIconic(hwnd)?9:5);
            if(GetForegroundWindow()!=hwnd) SetForegroundWindow(hwnd);
            for(int i=0;i<20 && (!VisibleNow(hwnd) || GetForegroundWindow()!=hwnd);i++) {
                if(token.WaitHandle.WaitOne(30)) token.ThrowIfCancellationRequested();
                if(i==5) SetForegroundWindow(hwnd);
            }
            if(!VisibleNow(hwnd) || GetForegroundWindow()!=hwnd) throw new Blocked("not_foreground");
            DwmFlush();
            return InspectTarget(a);
        }
        internal Point InspectTarget(Step a) {
            if(!VisibleNow(hwnd)) throw new Blocked("not_visible");
            var b=Bounds();
            Point p=Map(b,a.X,a.Y);
            if(a.Type=="click") Own(p);
            Inspect(b,false);
            if(b!=Bounds()) throw new Blocked("window_moved");
            return p;
        }
        public void FinalCheck(Step a,Point p) {
            Desktop.Require();
            if(!Observe(0,true) || !Visible || GetForegroundWindow()!=hwnd) throw new Blocked("focus_lost");
            var b=Bounds();
            if(a.Type=="click") {
                if(p!=Map(b,a.X,a.Y)) throw new Blocked("window_moved");
                Own(p);
            }
            Inspect(b,false);
            if(Bounds()!=b || GetForegroundWindow()!=hwnd) throw new Blocked("window_moved");
            if(a.Type=="click") Own(p);
        }
    }
}
