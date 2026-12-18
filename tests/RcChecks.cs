using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;
using LocalWatch;
using LocalWatch.Site;

// Runs only in Checks.exe. Every child uses a fresh data directory and a test-only mutex.
internal static class RcChecks {

    static void Check(bool ok,string why) { if(!ok)throw new Exception(why); }
    public static int Child(string[] args) {
        var dir=args[1];var test=args[2];var mutex=args[3];
        var config=Path.Combine(dir,"site.json");
        File.WriteAllText(config,Options.Example());
        var input=dir;
        if(test=="bad")config=Path.Combine(dir,"bad.json");
        if(test=="missing")input=Path.Combine(dir,"missing");
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        Program.Run(test=="args"?new[]{"site"}:new[]{"site",config,input},dir,mutex);
        return Environment.ExitCode;
    }
    static void Case(string root,string name,string result,int code,string reason) {
        var dir=Path.Combine(root,name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"bad.json"),"{");
        const string empty="<input id='courseId' value='11'><input id='clazzid' value='12'><a href='?chapterId=30'>done</a>";
        string html=name=="verify"?"【9010】":name=="login"?"<input type='password'>":empty;
        if(name!="no-file")File.WriteAllText(Path.Combine(dir,"studentcourse.html"),html);
        string mutex=@"Local\LW_Test_"+Guid.NewGuid().ToString("N");
        var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "rc-child \""+dir+"\" "+name+" "+mutex){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        using(var sentinel=name=="duplicate"?new Mutex(true,mutex):null)
        using(var child=Process.Start(info)){
            if(!child.WaitForExit(12000)) {
                child.Kill();child.WaitForExit();throw new Exception("Blocked CLI: "+name);
            }
            Check(child.ExitCode==code,name+" exit "+child.ExitCode+" vs "+code);
        }
        string folder=Path.Combine(dir,"site");
        var reports=Directory.GetFiles(folder,"summary-*.json");
        Check(reports.Length==1,name+" summaries "+reports.Length);
        var record=Json.Parse(File.ReadAllText(reports[0]));
        Check(Json.Str(record,"result")==result && Json.Str(record,"stopReason")==reason,name+" outcome "+Json.Pack(record));
        Check(Json.Str(record,"appVersion")==RunReport.Version && Json.Str(record,"runId").Length==32,"identity");
        Check(!File.Exists(Path.Combine(folder,"video-done.json")),"unexpected completion record");
        Console.WriteLine("PASS CLI "+name+" -> "+result+" / "+code+" / "+reason);
    }
    sealed class Probe:IPlayer {
        public int AfterStop,Pages;
        public bool Stopped;
        public readonly TaskCompletionSource<bool> Entered=new TaskCompletionSource<bool>();
        public readonly TaskCompletionSource<bool> Blocking=new TaskCompletionSource<bool>();
        public Task Navigate(Uri u,CancellationToken t) {if(Stopped)AfterStop++;return Task.FromResult(true);}
        public Task ScrollDown(CancellationToken t) {if(Stopped)AfterStop++;return Task.FromResult(true);}
        public Task Play(string id,CancellationToken t){throw new Exception("Unexpected playback");}
        public Task GoPage(string a,string b,string c,int d,CancellationToken t) {Pages++;return Task.FromResult(true);}
        public async Task<Batch> Read(Options o,Card c,CancellationToken t) {
            if(Stopped)AfterStop++;
            if(c.Id=="hold") {Entered.TrySetResult(true);await Pending.Wait(Blocking.Task,t);}
            var b=new Batch();
            if(c.Id!="empty") b.Items.Add(new VideoSample{id=c.Id,ended=true});
            return b;
        }
    }
    static Card Item(string id) {return new Card{Id=id,Name=id,Chapter=new Chapter{Id="1",Name="test"}};}
    static async Task RunnerChecks(string dir){
        var o=Options.Parse(Options.Example());
        o.courseId="100";o.clazzId="110";o.loadSeconds=0;
        var gate=new ControlGate(text=>{});
        var probe=new Probe();
        var log=new Journal(dir,"100");
        var r=new Runner(o,probe,log,gate,text=>{},text=>{});
        var a=Item("done");var b=Item("empty");
        var result=await r.Run(new List<Card>{a,b},CancellationToken.None);
        Check(result=="PARTIAL_SUCCESS" && log.Completed==1 && log.Failed==1,"partial");
        var report=new RunReport(dir){Total=2};
        Check(report.Complete(result,"ITEM_FAILURES",Console.WriteLine,o,log)==1,"partial code");
        var data=Json.Parse(File.ReadAllText(report.FileName));
        Check(Json.Str(data,"remaining")=="0" && Json.Str(data,"failed")=="1","partial counts");
        var failed=new Runner(o,probe,new Journal(dir,"102"),gate,text=>{},text=>{});
        Check(await failed.Run(new List<Card>{b},CancellationToken.None)=="FAILED","all failed");
        var skipped=new Runner(o,probe,new Journal(dir,"100"),gate,text=>{},text=>{});
        Check(await skipped.Run(new List<Card>{a},CancellationToken.None)=="NO_TASKS","all skipped");
        var another=new RunReport(dir);
        another.Complete("NO_TASKS","EMPTY_QUEUE",Console.WriteLine);
        Check(report.FileName!=another.FileName && File.Exists(report.FileName),"summary collision");
        var invalid=new RunReport(report.FileName);bool warned=false;
        Check(invalid.Complete("SUCCESS","QUEUE_COMPLETE",text=>warned=true)==2 && warned,"write failure");
        using(var cts=new CancellationTokenSource()){
            var hold=new Journal(dir,"103");
            var active=new Runner(o,probe,hold,gate,text=>{},text=>{});
            var task=active.Run(new List<Card>{Item("hold"),a},cts.Token);
            Check(await Task.WhenAny(probe.Entered.Task,Task.Delay(1000))==probe.Entered.Task,"no sample");
            var elapsed=Stopwatch.StartNew();probe.Stopped=true;cts.Cancel();
            try {await task;throw new Exception("cancel ignored");}catch(OperationCanceledException){}
            elapsed.Stop();
            probe.Blocking.SetResult(true);
            await Task.Delay(1050);
            Check(elapsed.ElapsedMilliseconds<=3000 && probe.AfterStop==0 && hold.Completed==0,"late work");
            Console.WriteLine("Blocked sample cancellation: "+elapsed.Elapsed.TotalMilliseconds.ToString("F2")+" ms, late dispatches in 1050 ms: "+probe.AfterStop);
        }
        using(var cts=new CancellationTokenSource()){
            var card=Item("hold");card.Page=1;
            var active=new Runner(o,probe,new Journal(dir,"104"),gate,text=>{},text=>{});
            var task=active.Run(new List<Card>{card},cts.Token);
            gate.Pause("test");await Task.Delay(3250);
            Check(probe.Pages==0 && !task.IsCompleted,"pause during waiting");
            cts.Cancel();
            try{await task;throw new Exception("pause cancel ignored");}catch(OperationCanceledException){}
        }
        var old=Json.Parse(Options.Example());old.Remove("enc");
        Check(Options.Parse(Json.Pack(old)).enc=="","legacy config");
        // 完整成功路径（原 CLI success 场景）：SUCCESS / QUEUE_COMPLETE、退出码 0、video-done.json 落盘。
        var openGate=new ControlGate(text=>{});   // 上面的暂停测试把 gate 留在 Paused 了，这里用新的
        var winProbe=new Probe();
        var winJournal=new Journal(dir,"105");
        var winRunner=new Runner(o,winProbe,winJournal,openGate,text=>{},text=>{});
        var winReport=new RunReport(dir){Total=1};
        var winResult=await winRunner.Run(new List<Card>{Item("done")},CancellationToken.None);
        Check(winResult=="SUCCESS" && winJournal.Completed==1 && winJournal.Failed==0,"success outcome");
        Check(winReport.Complete(winResult,"QUEUE_COMPLETE",Console.WriteLine,o,winJournal)==0,"success code");
        Check(winJournal.Has("done"),"done journal entry");
        Check(File.Exists(Path.Combine(dir,"video-done.json")),"done file");
        // 急停/取消的终态与退出码（原 CLI stop 场景的语义）：STOPPED / USER_STOP → 3。
        using(var stopCts=new CancellationTokenSource()){
            var stopProbe=new Probe();
            var stopJournal=new Journal(dir,"106");
            var stopRunner=new Runner(o,stopProbe,stopJournal,openGate,text=>{},text=>{});
            var stopTask=stopRunner.Run(new List<Card>{Item("hold")},stopCts.Token);
            Check(await Task.WhenAny(stopProbe.Entered.Task,Task.Delay(2000))==stopProbe.Entered.Task,"stop sample");
            stopCts.Cancel();
            try{await stopTask;throw new Exception("stop ignored");}catch(OperationCanceledException){}
            var stopReport=new RunReport(dir){Total=1};
            Check(stopReport.Complete("STOPPED","USER_STOP",Console.WriteLine,o,stopJournal)==3 && stopJournal.Completed==0,"stop code");
        }
        Console.WriteLine("PASS runner outcomes, pause, reports, write errors, legacy config");
    }
    public static int Run(){
        var root=Path.Combine(Path.GetTempPath(),"LocalWatch-RC-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Console.WriteLine("RC test evidence: "+root);
            RunnerChecks(root).GetAwaiter().GetResult();
            Case(root,"args","FAILED",2,"INVALID_CONFIG");
            Case(root,"bad","FAILED",2,"INVALID_CONFIG");
            Case(root,"missing","FAILED",2,"INVALID_CONFIG");
            Case(root,"no-file","FAILED",2,"CATALOG_FILE");
            Case(root,"duplicate","FAILED",2,"ALREADY_RUNNING");
            Case(root,"empty","NO_TASKS",0,"EMPTY_QUEUE");
            Case(root,"verify","NEEDS_ATTENTION",4,"VERIFICATION");
            Case(root,"login","NEEDS_ATTENTION",4,"LOGIN");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
