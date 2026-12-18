using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using LocalWatch;

// Optional integration check. Stream only zero-filled PCM samples to the default output.
static class Silence {
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public ushort tag,channels;
        public uint rate,bytesPerSecond;
        public ushort align,bits,extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr data;
        public uint length,recorded;
        public UIntPtr user;
        public uint flags,loops;
        public IntPtr next;
        public UIntPtr reserved;
    }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h,uint id,ref Format f,IntPtr cb,IntPtr ctx,uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h,IntPtr hdr,int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h,IntPtr hdr,int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h,IntPtr hdr,int size);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
    static void Check(int result) {
        if(result!=0) throw new Exception("waveOut error "+result);
    }
    public static void Run(Action integration=null) {
        var f=new Format{tag=1,channels=2,rate=48000,bytesPerSecond=192000,align=4,bits=16};
        var bytes=new byte[192000*12];
        int size=Marshal.SizeOf(typeof(Header));
        IntPtr buffer=Marshal.AllocHGlobal(bytes.Length);
        IntPtr header=Marshal.AllocHGlobal(size);
        try {
            Marshal.Copy(bytes,0,buffer,bytes.Length);
            Marshal.StructureToPtr(new Header{data=buffer,length=(uint)bytes.Length},header,false);
            IntPtr h;
            Check(waveOutOpen(out h,UInt32.MaxValue,ref f,IntPtr.Zero,IntPtr.Zero,0));
            try {
                Check(waveOutPrepareHeader(h,header,size));
                try {
                    Check(waveOutWrite(h,header,size));
                    if(integration==null) Verify(); else integration();
                } finally { waveOutReset(h); waveOutUnprepareHeader(h,header,size); }
            } finally { waveOutClose(h); }
        } finally { Marshal.FreeHGlobal(header); Marshal.FreeHGlobal(buffer); }
    }
    static void Verify() {
        var sensors=new Sensors();
        var cfg=Config.Sample();
        var rule=cfg.Rules[0];
        using(var p=Process.GetCurrentProcess()) rule.Process=p.ProcessName;
        long since=-1;
        var clock=Stopwatch.StartNew();
        string previous=null;
        while(clock.ElapsedMilliseconds<10000) {
            Thread.Sleep(190);
            sensors.Refresh(new[]{rule},clock.ElapsedMilliseconds,CancellationToken.None);
            var o=sensors.Read(rule,CancellationToken.None);
            if(previous!=o.Detail) { previous=o.Detail; Console.WriteLine(previous); }
            if(!o.Match) since=-1;
            else if(since<0) since=clock.ElapsedMilliseconds;
            if(since>=0 && clock.ElapsedMilliseconds-since>=rule.HoldMs) {
                if(clock.ElapsedMilliseconds<5000) throw new Exception("Early trigger");
                var quiet=new Audio.Quiet();
                try {
                    using(var p=Process.GetCurrentProcess()) {
                        var targets=new Dictionary<uint,Audio.Reading>{{(uint)p.Id,null}};
                        Audio.Sample(targets,quiet);
                        if(quiet.Seen==0) throw new Exception("Missing session for mute check");
                        Audio.Sample(targets,quiet);
                    }
                } finally {
                    if(!quiet.Restore()) throw new Exception("Mute restore failed");
                }
                Console.WriteLine("PASS: session mute and restore");
                Console.WriteLine("PASS: 5 seconds of silence on the test process. No input sent.");
                return;
            }
        }
        throw new Exception("No stable silent session for this process.");
    }
}
