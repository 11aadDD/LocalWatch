using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Text;

namespace LocalWatch.Site {
    using Map=Dictionary<string,object>;
    internal sealed class Journal {
        readonly string dir,course;
        readonly Map all,done;
        readonly List<object> failures=new List<object>();
        public int Completed,Skipped;
        public int Failed { get {return failures.Count;} }
        string DonePath {get {return Path.Combine(dir,"video-done.json");}}
        public Journal(string folder,string courseId) {
            dir=folder; course=courseId; Directory.CreateDirectory(dir);
            all=File.Exists(DonePath)?Json.Parse(File.ReadAllText(DonePath)):new Map();
            done=Json.Get(all,course) as Map;
            if(done==null && all.ContainsKey(course)) throw new SiteProblem("跳过表格式错误，未覆盖文件");
            if(done==null) done=new Map();
            all[course]=done;
        }
        public bool Has(string id) { return done.ContainsKey(id); }
        public void Complete(Card c) {
            done[c.Id]=DateTimeOffset.Now.ToString("o");
            Json.Save(DonePath,all);
            Completed++;
        }
        public void Fail(Card c,string reason) {
            failures.Add(new {chapterId=c.Chapter.Id,objectid=c.Id,reason=reason});
            Json.Save(Path.Combine(dir,"video-failures-"+course+".json"),failures);
        }
        public void Record(Card c,Batch b,VideoSample sample,string state,bool next,int attempt) {
            Line(new {time=DateTimeOffset.Now.ToString("o"),courseId=course,chapter=c.Chapter.Name,chapterId=c.Chapter.Id,
                page=c.Page,objectid=c.Id,n=b.Items.Count,t=sample==null?null:sample.t,d=sample==null?null:sample.d,
                paused=sample==null?(bool?)null:sample.paused,ended=sample==null?(bool?)null:sample.ended,
                readyState=sample==null?(int?)null:sample.readyState,visibilityState=sample==null?null:sample.visibilityState,
                seeking=sample==null?(bool?)null:sample.seeking,rate=sample==null?(double?)null:sample.rate,
                muted=sample==null?(bool?)null:sample.muted,otherVideoIds=b.Items.Where(v=>v.id!=c.Id).Select(v=>v.id).ToArray(),
                incomplete=b.Incomplete,state=state,advance=next,attempt=attempt});
        }
        public object[] Failures {get{return failures.ToArray();}}
        public void Summary(string reason) {
            Line(new {time=DateTimeOffset.Now.ToString("o"),courseId=course,state=reason,completed=Completed,
                skipped=Skipped,failed=Failed});
            Json.Save(Path.Combine(dir,"video-failures-"+course+".json"),failures);
        }
        void Line(object entry) {
            string file=Path.Combine(dir,"video-"+DateTime.Now.ToString("yyyy-MM-dd")+".jsonl");
            File.AppendAllText(file,Json.Pack(entry)+Environment.NewLine,new UTF8Encoding(false));
        }
    }

    internal sealed class ControlGate {
        readonly Action<string> notify;
        public bool Paused {get;private set;}
        public bool Risk {get;private set;}
        public string PauseCode {get;private set;}
        public ControlGate(Action<string> alert) { notify=alert; }
        public void Pause(string why,bool risk=false,string code="USER_PAUSE") {
            PauseCode=code;
            Paused=true; Risk=risk;
            notify(why);
        }
        public void Resume() { Paused=false; Risk=false; }
        public async Task Wait(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            while(Paused) await Task.Delay(80,token);
            token.ThrowIfCancellationRequested();
        }
    }

    internal sealed class Runner {
        readonly Options o;
        readonly IPlayer player;
        readonly Journal journal;
        readonly ControlGate gate;
        readonly Action<string> status,alert;
        public event Action<int,Card,VideoSample,string> Update;
        void Report(int index,Card item,VideoSample sample,string state) {
            var handler=Update; if(handler!=null) handler(index,item,sample,state);
        }
        public string StopReason {get;private set;}
        int errors;
        // 播放节奏：只在真实浏览器（SiteBrowser）上生效，测试桩不受影响。
        // 视频播完到下一个开播之间随机停 2–6 秒，避免「一个接一个 1 秒内切完」的机器节奏。
        static readonly Random Pace=new Random();
        static int NextWait(int min,int max) { lock(Pace) { return min+Pace.Next(max-min+1); } }
        static string Td(VideoSample v) {
            if(v==null || !v.t.HasValue || !v.d.HasValue) return "-";
            return v.t.Value.ToString("0.0",CultureInfo.InvariantCulture)+"/"+v.d.Value.ToString("0.0",CultureInfo.InvariantCulture);
        }
        public Runner(Options settings,IPlayer browser,Journal history,ControlGate control,Action<string> update,Action<string> alarm) {
            o=settings; player=browser; journal=history; gate=control; status=update; alert=alarm;
        }
        internal static string Decide(Batch batch,string id,bool loaded,out VideoSample v) {
            var matches=batch.Items.Where(x=>String.Equals(x.id,id,StringComparison.OrdinalIgnoreCase)).ToArray();
            v=matches.Length==1?matches[0]:null;
            if(matches.Length>1 || (v!=null && v.ambiguous)) return "AMBIGUOUS";
            if(batch.Incomplete) return loaded?"FRAME_UNAVAILABLE":"LOADING";
            if(v==null) return !loaded?"LOADING":batch.Items.Count==0?"NO_MEDIA":"NO_MATCH";
            if(v.seeking) return "SEEKING";
            if(v.ended) return "COMPLETED";
            if(!v.t.HasValue || !v.d.HasValue || v.d<=0 || v.t<0 || v.readyState==0) return "WAIT_METADATA";
            if(v.t>=v.d-0.4 && v.t>0) return "COMPLETED";
            if(v.paused && v.t<v.d-1) return "STALLED";
            return v.paused?"NEAR_END":"PLAYING";
        }
        public async Task<string> Run(List<Card> plan,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(plan.Count==0) return "NO_TASKS";
            VideoSample seen=null; string seenState="-";   // 撞风控前最后一次观察到的采样与状态（写进诊断日志）
            for(int i=0;i<plan.Count;i++) {
                if(i>0 && i%16==0)await Task.Yield();
                var c=plan[i];
                await gate.Wait(token);
                if(journal.Has(c.Id)) {
                    journal.Skipped++; Report(i,c,null,"ALREADY_DONE");
                    journal.Record(c,new Batch(),null,"ALREADY_DONE",true,0);
                    continue;
                }
                string label=(i+1)+" / "+plan.Count+"   "+c.Chapter.Name+"   "+c.Name;
                if(i>0 && player is SiteBrowser) await Task.Delay(NextWait(2000,6000),token);
                for(int attempt=0;attempt<=o.retries;attempt++) {
                    await gate.Wait(token);
                    status(label+"   ·   导航"); Report(i,c,null,"NAVIGATE");
                    await gate.Wait(token);
                    try { await player.Navigate(o.Study(c.Chapter.Id),token); }
                    catch(Verification) {
                        journal.Record(c,new Batch(),null,"VERIFICATION",false,attempt);
                        OnlineTrace.Write("RUN-VERIFICATION stage=navigate item="+(i+1)+"/"+plan.Count+" chapter="+c.Chapter.Id+" objectid="+c.Id+" lastState="+seenState+" lastTd="+Td(seen)+" "+OnlineTrace.Stats());
                        throw;
                    }
                    catch(SiteProblem) {
                        journal.Record(c,new Batch(),null,"NAVIGATION_ERROR",false,attempt);
                        journal.Fail(c,"NAVIGATION_ERROR"); throw;
                    }
                    if(c.Page>0) {
                        await gate.Wait(token);
                        await Task.Delay(3000,token);
                        for(int pg=1; pg<=c.Page; pg++) {
                            await gate.Wait(token);
                            await player.GoPage(c.Chapter.Id,o.courseId,o.clazzId,c.Page+1,token);
                            await Task.Delay(2500,token);
                        }
                    }
                    var watch=Stopwatch.StartNew();
                    bool retry=false;
                    int scrolled=0;
                    while(true) {
                        watch.Stop(); await gate.Wait(token); watch.Start();
                        if(scrolled<8) { await player.ScrollDown(token); scrolled++; }
                        await WaitWhilePaused(watch,token);
                        Batch b;
                        try { b=await player.Read(o,c,token); }
                        catch(Verification) {
                            journal.Record(c,new Batch(),null,"VERIFICATION",false,attempt);
                            OnlineTrace.Write("RUN-VERIFICATION stage=read item="+(i+1)+"/"+plan.Count+" chapter="+c.Chapter.Id+" objectid="+c.Id+" lastState="+seenState+" lastTd="+Td(seen)+" "+OnlineTrace.Stats());
                            throw;
                        }
                        catch(SiteProblem ex) {
                            journal.Record(c,new Batch(),null,ex.Code,false,attempt);
                            gate.Pause(ex.Message,false,ex.Code);
                            continue;
                        }
                        if(gate.Paused) { await WaitWhilePaused(watch,token); continue; }
                        token.ThrowIfCancellationRequested();
                        VideoSample v;
                        string state=Decide(b,c.Id,watch.Elapsed.TotalSeconds>=o.loadSeconds,out v);
                        seen=v; seenState=state;
                        if(state!="COMPLETED" && watch.Elapsed.TotalMinutes>=o.timeoutMinutes) state="TIMEOUT";
                        status(label+"   ·   "+state+(v==null?"":String.Format("   {0:0.0} / {1:0.0} 秒",v.t,v.d)));
                        token.ThrowIfCancellationRequested();
                        if(state=="COMPLETED") {
                            journal.Complete(c); Report(i,c,v,state);
                            journal.Record(c,b,v,state,true,attempt);
                            errors=0;
                            break;
                        }
                        if(state=="NO_MEDIA" || state=="TIMEOUT") {
                            retry=state=="TIMEOUT" && attempt<o.retries;
                            if(!retry) {
                                journal.Fail(c,state);
                                errors++;
                            }
                            Report(i,c,v,retry?"RETRY":state);
                            bool stop=errors>=o.maxConsecutiveErrors;
                            journal.Record(c,b,v,state,!stop,attempt);
                            if(retry) status(label+" · 超时重试 "+(attempt+1)+" / "+o.retries);
                            else alert(state+" · 章节 "+c.Chapter.Id+" · 已列入未完成清单");
                            if(stop) {StopReason="CONSECUTIVE_ERRORS";return "NEEDS_ATTENTION";}
                            break;
                        }
                        Report(i,c,v,state);
                        journal.Record(c,b,v,state,false,attempt);
                        await WaitWhilePaused(watch,token);
                        if(state=="STALLED" || state=="WAIT_METADATA") { await player.Play(c.Id,token); }
                        else if(state=="NO_MATCH" || state=="AMBIGUOUS" || state=="FRAME_UNAVAILABLE")
                            gate.Pause(state+" · 请检查目标媒体、手动滚动或恢复播放后继续",false,state);
                        await WaitWhilePaused(watch,token);
                        await Task.Delay(o.pollSeconds*1000,token);
                    }
                    if(!retry) break;
                }
            }
            if(journal.Failed==0) return journal.Completed==0 && journal.Skipped>0 ? "NO_TASKS" : "SUCCESS";
            return journal.Completed+journal.Skipped>0 ? "PARTIAL_SUCCESS" : "FAILED";
        }
        async Task WaitWhilePaused(Stopwatch clock,CancellationToken token) {
            clock.Stop(); await gate.Wait(token); clock.Start();
        }
    }
}
