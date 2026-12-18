using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using LocalWatch;
using System.Drawing;

class Tests {
    static int assertions;
    static void Assert(bool value,string what) {
        if(!value) throw new Exception(what);
        assertions++;
    }
    sealed class Fake : IInput {
        public readonly List<int> Events=new List<int>();
        public readonly ManualResetEventSlim Ready=new ManualResetEventSlim();
        public void Click(int x,int y,CancellationToken t) { Events.Add(x); Ready.Set(); }
        public void Chord(ushort[] keys,CancellationToken t) { Events.Add(keys.Last()); }
    }
    static void Reject(string json) {
        bool thrown=false;
        try { Config.Parse(json); } catch(Exception) { thrown=true; }
        Assert(thrown,"invalid JSON accepted");
    }
    static void Settings(string dir) {
        var cfg=Config.Sample();
        var json=cfg.Json();
        Assert(cfg.Rules.Count==4 && cfg.Rules.Count(cfg.Armed)==1,"sample");
        Assert(Config.Parse(json).Rules[3].Pattern.IsMatch("任务  完成"),"regex");
        Reject(json.Replace("0.01","0"));
        Reject(json.Replace("200,","1,"));
        Reject(json.Replace("threshold","typo"));
        Reject(json.Replace("CTRL+SHIFT+A","CTRL+ALT+F9"));
        Reject(json.Replace("TAB","XYZ"));
        Reject(json.Replace("paused","unknown"));
        Reject(json.Replace("1000,","1000.5,"));
        Reject(json.Replace("400,","1001,"));
        Reject(json.Replace("\"votes\": 4","\"votes\": 10"));
        Reject(json.Replace("306090","ZZ6090"));
        Reject(json.Replace("\"pollMs\"","\"pollMs\": 100,\"pollMs\""));
        Reject(json.Replace("sample.exe","a/b.exe"));
        Reject(json.Replace("0.01","\"0.01\""));
        cfg.Rules.Reverse();
        cfg.SetActive("window",true); cfg.Rules[0].Enabled=true;
        cfg.Poll=155;
        var file=Path.Combine(dir,"test.json");
        cfg.Save(file);
        cfg.Save(file);
        var restored=Config.Read(file);
        Assert(restored.Rules[0].Trigger=="window" && restored.Armed(restored.Rules[0]) && restored.Poll==155,"persistence");
        Assert(Input.PacketSize==(IntPtr.Size==8?40:28),"SendInput size");
        Assert(Input.Parse("CTRL+SHIFT+A").SequenceEqual(new ushort[]{17,16,65}),"chord");
    }
    static void Edges() {
        var rule=Config.Sample().Rules[0];
        var gate=new Fusion(rule,200);
        var play=new Signals {media="playing",duration=100,position=96,sourceMatch=true,peak=0,audio="active",cpu=3,gpu=4};
        var end=new Signals {media="paused",duration=100,position=100,sourceMatch=true,peak=0,audio="inactive",cpu=0.1,gpu=1};
        for(int t=0;t<=6000;t+=200) Assert(!gate.Check(play,"A",t),"muted playback");
        Assert(!gate.Check(new Signals{media="paused",duration=100,position=60,sourceMatch=true,peak=0},"A",6200),"mid-video pause");
        Assert(!gate.Check(end,"A",6400) && gate.Score==0,"no prior playing after pause");
        gate.Check(play,"A",6600);
        for(int t=6800;t<11800;t+=200) Assert(!gate.Check(end,"A",t),"five second hold");
        Assert(gate.Check(end,"A",11800) && gate.Score==87 && gate.Yes==5,"muted terminal vote");
        Assert(!gate.StillValid(play,"A",11900),"new playback before action");
        Assert(!gate.Check(end,"A",13000),"sampling gap");
        gate.Check(play,"A",13200);
        Assert(!gate.Check(end,"B",13400),"different session");
        Assert(!gate.Check(new Signals(),"B",13600) && gate.Why=="unknown_no_media","no media");
        rule.HoldMs=200;
        gate.Check(play,"A",14000);
        end.audio="active"; end.cpu=null; end.gpu=null;
        for(int t=14200;t<=15200;t+=200) Assert(!gate.Check(end,"A",t) && gate.Score==65,"insufficient evidence");
        end.audio="inactive";
        for(int t=15400;t<16000;t+=200) Assert(!gate.Check(end,"A",t),"votes");
        Assert(gate.Check(end,"A",16000) && gate.Yes==4,"four of five");
        end.sourceMatch=false;
        Assert(!gate.Check(end,"A",16200),"wrong media source");
        Assert(ScreenGuard.Map(new Rectangle(-1920,50,1500,1050),1000,700,400,300)==new Point(-1320,500),"cross-monitor map");
        Assert(ScreenGuard.Within(Color.Black,Color.FromArgb(2,4,6),6) && !ScreenGuard.Within(Color.Black,Color.FromArgb(2,4,7),6),"pixel tolerance");
        using(var b=new Bitmap(16,16)) {
            string h=ScreenGuard.Hash(b);
            b.SetPixel(10,11,Color.Red);
            Assert(ScreenGuard.Hash(b)!=h && h.Length==64,"region hash");
        }
    }
    static void Run(string dir) {
        var cfg=Config.Sample();
        var dummy=new Fake();
        var r=cfg.Rules[2];
        r.Actions[0].Ms=1;
        string self;
        using(var p=Process.GetCurrentProcess()) self=p.ProcessName;
        r.Target=null; r.Enabled=true; r.Process=self;
        cfg.SetActive("audio",false); cfg.SetActive("process",true); cfg.Poll=40;
        var keys=new Engine(cfg,new Log(dir),dummy);
        keys.Start();
        var deadline=Environment.TickCount+5000;
        while(dummy.Events.Count<3 && Environment.TickCount<deadline) Thread.Sleep(20);
        Thread.Sleep(60);
        keys.Stop(); keys.Completion.Wait(); keys.Release();
        Assert(dummy.Events.SequenceEqual(new[]{65,9,13}),"sequence");
        cfg.Poll=40;
        cfg.SetActive("process",true);
        cfg.Rules.Clear();
        for(int i=0;i<3;i++) {
            var job=new Rule{Node=Config.Sample().Rules[0].Node,Trigger="process",Process=self,Exists=true,Limit=2};
            job.Actions.Add(new Step {Type="click",X=i});
            if(i==1) job.Actions.Add(new Step {Type="wait",Ms=60000});
            cfg.Rules.Add(job);
        }
        var log=new Log(dir);
        dummy=new Fake();
        var engine=new Engine(cfg,log,dummy);
        engine.Start();
        Assert(dummy.Ready.Wait(3000),"process detected");
        Thread.Sleep(180);
        engine.Stop();
        Assert(engine.Completion.Wait(2000),"cancel pending");
        engine.Release();
        Assert(dummy.Events.SequenceEqual(new[]{0,1}),"order and drop");
        engine.Start(); Thread.Sleep(180); engine.Stop();
        Assert(engine.Completion.Wait(2000),"resume");
        engine.Release();
        Assert(dummy.Events.Count==2,"resume duplicate");
        var lines=File.ReadAllLines(Directory.GetFiles(dir,"decisions-*.jsonl")[0]);
        var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
        Assert(lines.Length>4 && lines.All(l=>serializer.DeserializeObject(l)!=null),"JSONL format");
        Assert(lines.Any(l=>l.Contains("\"action\":true")) && lines.Any(l=>l.Contains("already_handled")),"decision reasons");
        var dry=new Fake();
        var preview=new Engine(cfg,log,dry,true);
        preview.Start(); Thread.Sleep(320); preview.Stop(); preview.Completion.Wait(); preview.Release();
        Assert(dry.Events.Count==0 && log.Snapshot().Any(x=>x.Contains("试运行检查通过")),"dry run");
        string file=Path.Combine(dir,"activity-"+DateTime.Now.ToString("yyyy-MM-dd")+".log");
        for(int i=0;i<5;i++) {
            using(var stream=File.OpenWrite(file)) stream.SetLength(1048576);
            log.Write("roll");
        }
        for(int i=0;i<25;i++) log.Write("event"+i);
        Assert(!log.DiskError && File.Exists(file+".3") && !File.Exists(file+".4"),"rolling");
        Assert(log.Snapshot().Length==20 && log.Snapshot()[0].EndsWith("event24"),"log limit");
    }
    static void VideoEdges() {
        var end=new EndDetector();
        Func<string,double,long,bool> tick=(s,p,t)=>end.Check(new Playback {State=s,Duration=100,Position=p,CanNext=true},t);
        Assert(!tick("Paused",100,0) && !tick("Paused",100,2000),"no prior playback");
        Assert(!tick("Playing",52,2200) && !tick("Paused",54,2500) && !tick("Paused",54,4300),"manual pause");
        Assert(!tick("Playing",99.8,4600) && !tick("Paused",100,5000),"grace period");
        Assert(!tick("Playing",0,6200) && !tick("Playing",5,8200),"native autoplay");
        Assert(!tick("Playing",99.7,9000) && !tick("Stopped",0,9200),"reset to zero");
        Assert(tick("Stopped",0,10800) && !tick("Stopped",0,14800),"once per end");
        Assert(!tick("Playing",15,17000) && !tick("Paused",100,19000) && tick("Paused",100,20600),"another item");
        Assert(!tick("Playing",32,21000) && !tick("Stopped",0,21400) && !tick("Stopped",0,24000),"midway stop");
        Assert(!new Playback {Duration=0,Position=0}.AtEnd,"unknown duration");
        Assert(!new Playback {Duration=10,Position=9}.AtEnd,"short video");
        Assert(new Playback {Duration=10,Position=9.98}.AtEnd,"short end");
    }
    static void ProbeAudio() {
        // Check only this test process. No media content is captured.
        using(var p=Process.GetCurrentProcess()) {
            var reading=new Audio.Reading();
            var targets=new Dictionary<uint,Audio.Reading>{{(uint)p.Id,reading}};
            Console.WriteLine("Render endpoints: "+Audio.Sample(targets));
            Console.WriteLine("Session(s) of the test process: "+reading.Sessions.Count);
        }
    }
    [STAThread] static int Main(string[] args) {
        if(args.Length==4 && args[0]=="rc-child") return RcChecks.Child(args);
        if(args.Length==1 && args[0]=="rc") return RcChecks.Run();
        if(args.Length==1 && args[0]=="browser") return SiteTests.Window();
        if(args.Length==1 && args[0]=="silence") {
            try { Silence.Run(); return 0; }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LocalWatchChecks-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            if(args.Length==1 && args[0]=="fusion") {
                Silence.Run(()=>MediaIntegration.Test(dir));
                return 0;
            }
            Settings(dir); Edges(); Run(dir); VideoEdges(); assertions+=SiteTests.Run(dir);
            Console.WriteLine("Passed: "+assertions+" assertions. No mouse or keyboard injection.");
            if(args.Length==1 && args[0]=="probe") {
                ProbeAudio();
                Console.WriteLine("SMTC available: "+(new Media().Read(CancellationToken.None)!=null));
            }
            return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally {
            foreach(var path in Directory.GetFiles(dir)) File.Delete(path);
            Directory.Delete(dir);
        }
    }
}
