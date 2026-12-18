using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using LocalWatch;

// Optional test: local synthetic system session and silent PCM. No input injection.
static class MediaIntegration {
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    sealed class Sink : IInput {
        public int Count;
        public void Click(int x,int y,CancellationToken token) { Interlocked.Increment(ref Count); }
        public void Chord(ushort[] keys,CancellationToken token) { throw new NotSupportedException(); }
    }
    static void Put(Type t,object item,string field,object value) {
        t.GetMethod("put_"+field).Invoke(item,new[]{value});
    }
    public static void Test(string dir) {
        var token=CancellationToken.None;
        if(new Media().Current(token)!=null) throw new Exception("Another session is active. Test skipped.");
        SetCurrentProcessExplicitAppUserModelID("Test.LocalWatch.Media");
        var playerType=Media.WinType("Windows.Media.Playback","MediaPlayer");
        var player=Activator.CreateInstance(playerType);
        var cmd=playerType.GetProperty("CommandManager");
        Put(cmd.PropertyType,cmd.GetValue(player,null),"IsEnabled",false);
        var prop=playerType.GetProperty("SystemMediaTransportControls");
        var t=prop.PropertyType;
        var sm=prop.GetValue(player,null);
        var timelineType=Media.WinType("Windows.Media","SystemMediaTransportControlsTimelineProperties");
        var timeline=Activator.CreateInstance(timelineType);
        var length=TimeSpan.FromMilliseconds(12342100);
        Put(timelineType,timeline,"StartTime",TimeSpan.Zero);
        Put(timelineType,timeline,"EndTime",length);
        Put(timelineType,timeline,"MaxSeekTime",length);
        Action<TimeSpan> setPosition=point=>{
            Put(timelineType,timeline,"Position",point);
            t.GetMethod("UpdateTimelineProperties").Invoke(sm,new[]{timeline});
        };
        var statusType=Media.WinType("Windows.Media","MediaPlaybackStatus");
        Action<string> state=value=>Put(t,sm,"PlaybackStatus",Enum.Parse(statusType,value));
        Put(t,sm,"IsEnabled",true);
        try {
            Put(t,sm,"IsPlayEnabled",true);
            Put(t,sm,"IsPauseEnabled",true);
            state("Playing");
            setPosition(length-TimeSpan.FromSeconds(2));
            Thread.Sleep(900);
            var session=new VideoSession(token);
            var first=session.Sample();
            if(Math.Abs(first.Duration-length.TotalSeconds)>0.001 || Math.Abs(first.Position-length.TotalSeconds+2)>0.001)
                throw new Exception("Test session not current");
            var c=Config.Sample();
            c.Rules.Add(Config.Sample().Rules[0]);
            foreach(var rule in c.Rules.Where(x=>x.Trigger=="audio")) {
                using(var process=Process.GetCurrentProcess()) rule.Process=process.ProcessName;
                rule.Source=session.Source;
                rule.MinScore=65; // Test stream deliberately remains Active and silent after pausing.
                rule.Target=null; // The injected Sink never talks to a real desktop.
                rule.VerifyMs=5000;
            }
            c.Rules[0].VerifyMs=1000;
            var sink=new Sink();
            var log=new Log(dir);
            var run=new Engine(c,log,sink);
            run.Start();
            try {
                Thread.Sleep(700);
                if(sink.Count!=0) throw new Exception("Triggered while playing");
                setPosition(length); state("Paused");
                if(!SpinWait.SpinUntil(()=>Volatile.Read(ref sink.Count)==2,6900))
                    throw new Exception("Both mock events expected");
                Thread.Sleep(1350);
                state("Playing");
                for(int i=1;i<=4;i++) { setPosition(TimeSpan.FromSeconds(i)); Thread.Sleep(320); }
                if(!run.Detail(c.Rules[0]).Contains("verification_timeout") ||
                    !log.Snapshot().Any(x=>x.Contains("已确认播放进度推进")) || sink.Count!=2)
                    throw new Exception("Feedback test failed");
                Console.WriteLine("PASS: two mock events, one timeout, one verified playback, no repeats.");
            } finally { run.Stop(); run.Completion.Wait(); run.Release(); }
        } finally {
            Put(t,sm,"IsEnabled",false);
            GC.KeepAlive(player);
        }
    }
}
