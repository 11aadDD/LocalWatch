using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace LocalWatch {
    interface IInput {
        void Click(int x, int y, CancellationToken token);
        void Chord(ushort[] keys, CancellationToken token);
    }

    sealed class Input : IInput {
        internal Action BeforeDown {get;set;}
        static readonly Dictionary<string,ushort> codes = new Dictionary<string,ushort> {
            {"CTRL",17},{"ALT",18},{"SHIFT",16},{"WIN",91},{"TAB",9},{"ENTER",13},{"ESC",27},
            {"BACKSPACE",8},{"SPACE",32},{"PAGEUP",33},{"PAGEDOWN",34},{"END",35},{"HOME",36},
            {"LEFT",37},{"UP",38},{"RIGHT",39},{"DOWN",40},{"INSERT",45},{"DELETE",46}
        };
        public static ushort[] Parse(string chord) {
            var parts=chord.ToUpperInvariant().Split('+');
            if(parts.Length>5) throw new FormatException("按键组合过长");
            var result = new List<ushort>();
            for(int i=0;i<parts.Length;i++) {
                string s=parts[i].Trim();
                ushort k;
                if(s.Length==1 && ((s[0]>='A' && s[0]<='Z') || (s[0]>='0' && s[0]<='9'))) k=s[0];
                else if(!codes.TryGetValue(s,out k)) {
                    int f;
                    if(s.Length<2 || s[0]!='F' || !Int32.TryParse(s.Substring(1),out f) || f<1 || f>24)
                        throw new FormatException("sequence 有不支持的按键");
                    k=(ushort)(111+f);
                }
                bool modifier=k==16 || k==17 || k==18 || k==91;
                if(result.Contains(k) || modifier!=(i<parts.Length-1)) throw new FormatException("修饰键放在前面，最后填写一个普通键");
                result.Add(k);
            }
            if(result.Contains(17) && result.Contains(18) && result.Contains(120))
                throw new FormatException("Ctrl+Alt+F9 已保留给急停");
            return result.ToArray();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Mouse { public int x,y; public uint data,flags,time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Keyboard { public ushort vk,scan; public uint flags,time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Payload {
            [FieldOffset(0)] public Mouse mouse;
            [FieldOffset(0)] public Keyboard key;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Packet { public uint type; public Payload value; }
        [StructLayout(LayoutKind.Sequential)]
        struct Point { public int x,y; }
        [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint n,ref Packet p,int size);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p,uint flags);
        internal static readonly int PacketSize=Marshal.SizeOf(typeof(Packet));
        static bool Down(int key) { return (GetAsyncKeyState(key)&0x8000)!=0; }
        static void Send(Packet p) {
            if(SendInput(1,ref p,PacketSize)!=1)
                throw new InvalidOperationException("输入失败。请检查桌面及目标权限，向管理员窗口输入可能需要管理员权限");
        }
        static void MouseEvent(uint flags) {
            var p=new Packet();
            p.value.mouse.flags=flags;
            Send(p);
        }
        static void Key(ushort vk,bool up) {
            var p=new Packet { type=1 };
            p.value.key.vk=vk;
            bool extended=(vk>=33 && vk<=40) || vk==45 || vk==46 || vk==91;
            p.value.key.flags=(up?2u:0u)|(extended?1u:0u);
            Send(p);
        }
        public void Click(int x,int y,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(MonitorFromPoint(new Point{x=x,y=y},0)==IntPtr.Zero)
                throw new InvalidOperationException("坐标不在任何屏幕内，已跳过");
            if(Down(1)) throw new InvalidOperationException("左键正被按住，已跳过");
            Point actual;
            if(!SetCursorPos(x,y) || !GetCursorPos(out actual) || actual.x!=x || actual.y!=y)
                throw new InvalidOperationException("无法定位鼠标，请检查桌面及权限");
            if(BeforeDown==null) throw new Blocked("no_target");
            BeforeDown();
            if(!GetCursorPos(out actual) || actual.x!=x || actual.y!=y || Down(1)) throw new Blocked("cursor_changed");
            Desktop.Require();
            token.ThrowIfCancellationRequested();
            MouseEvent(2);
            try {
                // State may update after SendInput returns. Always release, even on cancellation.
                for(int i=0;i<10 && !Down(1);i++)
                    if(token.WaitHandle.WaitOne(2)) break;
            } finally { MouseEvent(4); }
        }
        public void Chord(ushort[] keys,CancellationToken token) {
            if(BeforeDown==null) throw new Blocked("no_target");
            BeforeDown();
            if(Down(16)||Down(17)||Down(18)||Down(91)||Down(92)||Down(keys.Last()))
                throw new InvalidOperationException("修饰键或目标键正被按住，已跳过");
            int count=0;
            try {
                foreach(var k in keys) {
                    Desktop.Require();
                    token.ThrowIfCancellationRequested();
                    Key(k,false);
                    count++;
                }
            } finally {
                Exception failure=null;
                while(count>0) {
                    try { Key(keys[--count],true); }
                    catch(InvalidOperationException ex) { failure=ex; }
                }
                if(failure!=null) throw failure;
            }
        }
    }
}
