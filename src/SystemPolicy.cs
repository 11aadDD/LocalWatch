using System;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalWatch {
    static class Desktop {
        [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h,int index,StringBuilder name,int bytes,out int needed);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("wtsapi32.dll")] public static extern bool WTSRegisterSessionNotification(IntPtr hwnd,uint flags);
        [DllImport("wtsapi32.dll")] public static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr key,out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr k,ref Guid s,ref Guid group,ref Guid item,out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr k,ref Guid s,ref Guid group,ref Guid item,out uint value);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
        static string Name(IntPtr d) {
            int n;
            var b=new StringBuilder(256);
            return GetUserObjectInformation(d,2,b,512,out n)?b.ToString():"";
        }
        public static volatile bool Locked;
        public static bool Ready() {
            if(Locked) return false;
            IntPtr d=OpenInputDesktop(0,false,1);
            if(d==IntPtr.Zero) return false;
            try {
                string name=Name(d);
                return String.Equals(name,"Default",StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(name,Name(GetThreadDesktop(GetCurrentThreadId())),StringComparison.OrdinalIgnoreCase);
            } finally { CloseDesktop(d); }
        }
        public static void Require() {
            if(!Ready()) throw new Blocked("desktop_unavailable");
        }
        // Set and clear on the same GUI thread.
        public static bool KeepAwake(bool on) {
            return SetThreadExecutionState(on?0x80000001u:0x80000000u)!=0;
        }
        static string Timeout(uint n) { return n==0?"从不":n+" 秒"; }
        public static void CheckPower(Log log) {
            IntPtr ptr=IntPtr.Zero;
            try {
                if(PowerGetActiveScheme(IntPtr.Zero,out ptr)!=0) throw new InvalidOperationException();
                var s=(Guid)Marshal.PtrToStructure(ptr,typeof(Guid));
                var group=new Guid("238C9FA8-0AAD-41ED-83F4-97BE242C8F20");
                var item=new Guid("29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA");
                uint ac,dc;
                if(PowerReadACValueIndex(IntPtr.Zero,ref s,ref group,ref item,out ac)!=0 ||
                   PowerReadDCValueIndex(IntPtr.Zero,ref s,ref group,ref item,out dc)!=0) throw new InvalidOperationException();
                string message="空闲睡眠 · 接电 "+Timeout(ac)+"，电池 "+Timeout(dc);
                if(ac!=0 || dc!=0) log.Alert(message+"。可在运行时阻止空闲睡眠");
                else log.Write(message);
            } catch(Exception) { log.Alert("无法读取当前睡眠策略，请检查电源设置"); }
            finally { if(ptr!=IntPtr.Zero) LocalFree(ptr); }
        }
    }
    sealed class Blocked : Exception {
        public Blocked(string reason) : base(reason) {}
    }
}
