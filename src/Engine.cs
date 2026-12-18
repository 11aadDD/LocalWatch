using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Drawing;

namespace LocalWatch {
    sealed class Log {
        readonly Queue<string> lines=new Queue<string>();
        readonly string folder;
        readonly ConcurrentQueue<string> alerts=new ConcurrentQueue<string>();
        public bool TakeAlert(out string text) { return alerts.TryDequeue(out text); }
        public void Alert(string text) { Write(text); alerts.Enqueue(text); }
        public volatile bool TraceError;
        public void Trace(object data) {
            try {
                Directory.CreateDirectory(folder);
                string file=Path.Combine(folder,"decisions-"+DateTime.Now.ToString("yyyy-MM-dd")+".jsonl");
                File.AppendAllText(file,new JavaScriptSerializer().Serialize(data)+Environment.NewLine,new UTF8Encoding(false));
                TraceError=false;
            } catch(Exception) { TraceError=true; }
        }
        public volatile bool DiskError;
        public Log(string directory) { folder=directory; }
        public string[] Snapshot() { lock(lines) return lines.Reverse().ToArray(); }
        public void Write(string text) {
            string line=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"   "+text;
            lock(lines) {
                if(lines.Count==20) lines.Dequeue();
                lines.Enqueue(line);
                try {
                    string path=Path.Combine(folder,"activity-"+DateTime.Now.ToString("yyyy-MM-dd")+".log");
                    Directory.CreateDirectory(folder);
                    if(File.Exists(path) && new FileInfo(path).Length>=1024*1024) {
                        if(File.Exists(path+".3")) File.Delete(path+".3");
                        for(int i=2;i>=0;i--) {
                            string old=path+(i==0?"":"."+i);
                            if(File.Exists(old)) File.Move(old,path+"."+(i+1));
                        }
                    }
                    File.AppendAllText(path,line+Environment.NewLine,new UTF8Encoding(false));
                    DiskError=false;
                } catch(Exception) { DiskError=true; }
            }
        }
    }

    interface IRun {
        Task Completion {get;}
        void Start();
        void Stop();
        void Release();
        string Detail(Rule rule);
    }


    sealed class Engine : IRun {
        sealed class Job {
            public Rule R;
            public int Id,Count,Step,Key;
            public string Why,Problem;
            public string Identity;
            public long Next,Until,Verify;
            public double? SeenPosition;
            public bool Queued,Ready,Consumed,Started,Sent;
            public Fusion Fusion;
            public ScreenGuard Guard;
            public Signals Raw=new Signals();
            public volatile string Detail="等待采样";
            public int Score {get {return Fusion==null?(Ready?100:0):Fusion.Score;} }
        }
        readonly Job[] jobs;
        readonly Rule[] rules;
        readonly int poll;
        readonly Log log;
        readonly IInput input;
        readonly bool preview;
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly Queue<Job> queue=new Queue<Job>();
        CancellationTokenSource cancel;
        public Task Completion {get;private set;}
        public Engine(Config cfg,Log logger,IInput output,bool dryRun=false) {
            preview=dryRun;
            log=logger; input=output; poll=cfg.Poll;
            rules=cfg.Rules.Where(cfg.Armed).ToArray();
            jobs=rules.Select(r=>new Job{R=r,Id=cfg.Rules.IndexOf(r)+1}).ToArray();
        }
        public string Detail(Rule r) {
            var j=jobs.FirstOrDefault(x=>x.R==r);
            return j==null?"已禁用":j.Detail;
        }
        public void Start() {
            cancel=new CancellationTokenSource();
            Completion=Task.Factory.StartNew(()=>Run(cancel.Token),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        }
        public void Stop() { cancel.Cancel(); }
        public void Release() { cancel.Dispose(); }
        void Record(Job j,string result,string reason,bool acted=false,Point? at=null,string step=null) {
            log.Trace(new {
                time=DateTimeOffset.Now.ToString("o"), rule=j.Id, trigger=j.R.Trigger,
                signals=j.Raw, confidence=j.Score, votes=j.Fusion==null?0:j.Fusion.Yes,
                silenceMs=j.Fusion==null?0:j.Fusion.SilenceMs, triggers=j.Count,
                visible=j.Guard==null?(bool?)null:j.Guard.Visible,
                dryRun=preview, action=acted, actionType=step, x=at.HasValue?(int?)at.Value.X:null,y=at.HasValue?(int?)at.Value.Y:null,
                result=result, skipReason=reason
            });
        }
        void Halt(Job j,string why,Point? at=null,string type=null) {
            if(j.Problem!=null) return;
            j.Problem=why; j.Detail="暂停 · "+why;
            log.Alert("规则 "+j.Id+" 已暂停 · "+why+"。请检查后停止并重新启动");
            Record(j,"suspended",why,false,at,type);
            if(j.Guard!=null) { j.Guard.Dispose(); j.Guard=null; }
        }
        static string Failure(Exception e) {
            return e is Blocked?e.Message:e.GetType().Name+"_"+e.GetBaseException().HResult.ToString("X8");
        }
        void Run(CancellationToken token) {
            try {
                foreach(var j in jobs) {
                    if(j.R.Trigger=="audio") j.Fusion=new Fusion(j.R,poll);
                    if(j.R.Target!=null && j.Problem==null) j.Guard=new ScreenGuard(j.R.Target,log);
                }
                using(var sensors=new Sensors()) {
                    while(!token.IsCancellationRequested) {
                        long start=clock.ElapsedMilliseconds;
                        if(input is Input && !Desktop.Ready()) {
                            foreach(var j in jobs) { if(j.Fusion!=null) j.Fusion.Reset(); Record(j,"skip","desktop_unavailable"); }
                            if(token.WaitHandle.WaitOne(100)) break;
                            continue;
                        }
                        sensors.Refresh(jobs.Where(x=>x.Problem==null).Select(x=>x.R).ToArray(),start,token);
                        foreach(var j in jobs) {
                            token.ThrowIfCancellationRequested();
                            try { Evaluate(j,sensors,token); }
                            catch(OperationCanceledException) { throw; }
                            catch(Exception ex) { Halt(j,Failure(ex)); }
                        }
                        Dispatch(token);
                        int left=(int)Math.Max(1,poll-(clock.ElapsedMilliseconds-start));
                        while(left>0 && !token.IsCancellationRequested) {
                            int wait=Math.Min(left,100);
                            if(token.WaitHandle.WaitOne(wait)) break;
                            left-=wait;
                        }
                    }
                }
            } catch(OperationCanceledException) { }
            catch(Exception e) { log.Alert("监测线程已停止 · "+Failure(e)); }
            finally {
                foreach(var j in jobs) {
                    if(j.Queued || j.Verify>0) {
                        Record(j,"cancelled","run_interrupted");
                        if(j.Sent && j.Fusion!=null && j.Problem==null) Halt(j,"verification_interrupted");
                    }
                    if(j.Guard!=null) { j.Guard.Dispose(); j.Guard=null; }
                    j.Queued=j.Ready=j.Started=j.Sent=false;
                    j.Verify=0; j.Step=j.Key=0; j.SeenPosition=null; j.Until=0;
                }
                queue.Clear();
            }
        }
        void Skip(Job j,string reason) {
            j.Why=reason;
            string state=reason=="playing"?"播放中":reason=="cooldown"?"冷却中":reason=="max_triggers"?"已达上限":
                reason=="waiting_silence"?"静默 "+(j.Fusion.SilenceMs/1000.0).ToString("0.0")+" 秒":
                reason=="watching"?"等待条件":reason=="waiting_votes"?"采样投票":
                reason=="verifying"?"验证播放":reason=="queued"?"排队中":reason=="waiting_window"?"等待目标窗口":
                reason=="already_handled"?"已处理":"不可判定";
            j.Detail=state+(j.Fusion!=null?" · "+j.Score+" 分":"");
            Record(j,"skip",reason);
        }
        void Evaluate(Job j,Sensors sensors,CancellationToken token) {
            long now=clock.ElapsedMilliseconds;
            j.Ready=false;
            if(j.Problem!=null) return;
            Observation obs;
            try { obs=sensors.Read(j.R,token); }
            catch(OperationCanceledException) { throw; }
            catch(Exception e) {
                j.Raw=sensors.Capture(j.R,null);
                if(j.Fusion!=null) j.Fusion.Reset();
                if(j.Verify>0 && now>=j.Verify) { Halt(j,"verification_timeout"); return; }
                Skip(j,"sensor_error_"+Failure(e)); return;
            }
            j.Raw=sensors.Capture(j.R,obs);
            j.Identity=obs.Identity;
            if(j.Guard!=null && !j.Guard.Observe(now)) {
                if(j.Fusion!=null) j.Fusion.Reset();
                Skip(j,"waiting_window"); return;
            }
            if(j.Verify>0) {
                if(now>=j.Verify) { Halt(j,"verification_timeout"); return; }
                if(j.Raw.media=="playing" && j.Raw.sourceMatch==true && j.Raw.position.HasValue &&
                   j.Raw.duration>0 && j.Raw.position>=0 && !j.Raw.AtEnd()) {
                    if(j.SeenPosition.HasValue && j.Raw.position>j.SeenPosition+0.02) {
                        j.Verify=0; j.Consumed=false; j.Sent=j.Queued;
                        j.Fusion.Reset(); j.Fusion.Check(j.Raw,j.Identity,now);
                        j.Detail="播放已恢复";
                        Record(j,"verified",null);
                        log.Write("规则 "+j.Id+" · 已确认播放进度推进");
                        return;
                    }
                    if(!j.SeenPosition.HasValue || j.Raw.position<j.SeenPosition) j.SeenPosition=j.Raw.position;
                } else j.SeenPosition=null;
                Skip(j,"verifying"); return;
            }
            if(j.Fusion!=null) {
                j.Ready=j.Fusion.Check(j.Raw,j.Identity,now);
                if(j.Raw.media=="playing" && j.Raw.sourceMatch==true && !j.Raw.AtEnd()) j.Consumed=false;
                j.Why=j.Fusion.Why;
            } else {
                j.Ready=obs.Match;
                if(!obs.Match) j.Consumed=false;
                j.Why="watching";
            }
            if(j.Queued) { Skip(j,"queued"); return; }
            if(j.Count>=j.R.Limit) { Skip(j,"max_triggers"); return; }
            if(!j.Ready) { Skip(j,j.Why); return; }
            if(j.Consumed) { Skip(j,"already_handled"); return; }
            j.Consumed=true;
            if(now<j.Next) { Skip(j,"cooldown"); return; }
            j.Queued=true; j.Step=j.Key=0; j.Until=0; j.Sent=j.Started=false;
            queue.Enqueue(j); j.Detail="已确认 · "+j.Score+" 分";
            Record(j,"queued",null);
        }

        // No worker sleeps inside a wait action. Every tick rechecks the source and target.
        void Dispatch(CancellationToken token) {
            while(queue.Count>0) {
                var j=queue.Peek();
                token.ThrowIfCancellationRequested();
                if(j.Problem!=null) { Finish(j,false); continue; }
                if(j.Until>clock.ElapsedMilliseconds || j.Verify>0) return;
                if(j.Step==j.R.Actions.Count) { Finish(j,true); continue; }
                Step a=j.R.Actions[j.Step];
                Point? destination=null;
                try {
                    if(!j.Sent && !j.Ready) { Halt(j,"condition_changed"); Finish(j,false); continue; }
                    if(!j.Started) { j.Started=true; j.Count++; }
                    if(a.Type=="wait") {
                        j.Until=clock.ElapsedMilliseconds+a.Ms; j.Step++;
                        Record(j,"wait",null,true,null,a.Type); return;
                    }
                    var real=input as Input;
                    if(real!=null) {
                        if(j.Guard==null) throw new Blocked("no_target");
                        Point p=j.Guard.Prepare(a,token);
                        if(a.Type=="click") destination=p;
                        if(!j.Sent) Recheck(j,token);
                        real.BeforeDown=()=>j.Guard.FinalCheck(a,p);
                    } else if(a.Type=="click") destination=new Point(a.X,a.Y);
                    token.ThrowIfCancellationRequested();
                    if(preview) {
                        if(real!=null) real.BeforeDown();
                        log.Write("规则 "+j.Id+" · 试运行检查通过 · "+a.Type+(destination.HasValue?" ("+destination.Value.X+", "+destination.Value.Y+")":""));
                        Record(j,"preview",null,false,destination,a.Type);
                        j.Step++;
                        if(j.Step==j.R.Actions.Count) Finish(j,true);
                        return;
                    }
                    if(a.Type=="click") {
                        input.Click(destination.Value.X,destination.Value.Y,token);
                        j.Step++;
                    } else {
                        input.Chord(a.Keys[j.Key],token);
                        if(++j.Key==a.Keys.Count) { j.Key=0; j.Step++; }
                    }
                    j.Sent=true;
                    if(j.Fusion!=null && j.Key==0) {
                        j.Verify=clock.ElapsedMilliseconds+j.R.VerifyMs;
                        j.SeenPosition=null;
                    }
                    Record(j,"sent",null,true,destination,a.Type);
                    if(j.Step==j.R.Actions.Count) Finish(j,true);
                    // Never deliver two physical inputs in the same sampling cycle.
                    return;
                } catch(OperationCanceledException) { throw; }
                catch(Exception e) { Halt(j,Failure(e),destination,a.Type); Finish(j,false); }
                finally { var real=input as Input; if(real!=null) real.BeforeDown=null; }
            }
        }
        void Recheck(Job j,CancellationToken token) {
            using(var fresh=new Sensors()) {
                fresh.Refresh(new[]{j.R},clock.ElapsedMilliseconds,token);
                var obs=fresh.Read(j.R,token);
                var f=fresh.Capture(j.R,obs);
                // Instantaneous preflight has no new utilization interval.
                // Reuse only the most recent same-session load sample within the gap limit.
                f.cpu=j.Raw.cpu; f.gpu=j.Raw.gpu;
                j.Raw=f;
                if(j.Fusion==null ? !obs.Match : !j.Fusion.StillValid(f,obs.Identity,clock.ElapsedMilliseconds))
                    throw new Blocked("preflight_changed");
            }
        }
        void Finish(Job j,bool ok) {
            queue.Dequeue(); j.Queued=false;
            long now=clock.ElapsedMilliseconds;
            j.Next=now+j.R.Cooldown;
            if(ok) {
                if(j.Verify==0) j.Sent=false;
                Record(j,"sequence_complete",null);
                log.Write("规则 "+j.Id+(j.Verify>0?" · 等待播放验证":" · 执行完成"));
            }
        }
    }
}
