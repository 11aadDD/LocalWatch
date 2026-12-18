using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace LocalWatch.Site {
    using Map=Dictionary<string,object>;

    internal sealed class VideoSample {
        public string id {get;set;}
        public bool ambiguous {get;set;}
        public double? t {get;set;}
        public double? d {get;set;}
        public bool paused {get;set;}
        public bool ended {get;set;}
        public int readyState {get;set;}
        public bool seeking {get;set;}
        public double rate {get;set;}
        public bool muted {get;set;}
        public string visibilityState {get;set;}
    }

    internal sealed class Batch {
        public readonly List<VideoSample> Items=new List<VideoSample>();
        public bool Incomplete;
    }

    internal interface IPlayer {
        Task Navigate(Uri page,CancellationToken ct);
        Task<Batch> Read(Options o,Card card,CancellationToken ct);
        Task ScrollDown(CancellationToken ct);
        Task Play(string id,CancellationToken ct);
        Task GoPage(string chapterId,string courseId,string clazzId,int page,CancellationToken ct);
    }

    // Scope all browser callbacks to the run that created the view.
    internal sealed class SiteBrowser : IPlayer {
        const string ReadOnly=@"Array.from(document.getElementsByTagName('video'),v=>({
            id:((v.currentSrc||v.src||'').split(/[?#]/,1)[0].match(/[0-9a-f]{32}/i)||[''])[0].toLowerCase(),
            ambiguous:new Set(((v.currentSrc||v.src||'').split(/[?#]/,1)[0].toLowerCase().match(/[0-9a-f]{32}/g)||[])).size>1,
            t:Number.isFinite(v.currentTime)?v.currentTime:null,
            d:Number.isFinite(v.duration)?v.duration:null,
            paused:v.paused,ended:v.ended,readyState:v.readyState,seeking:v.seeking,
            rate:v.playbackRate,muted:v.muted,visibilityState:document.visibilityState
        }))";
        const string VerificationText=@"(()=>{var t=(document.body&&document.body.innerText)||'';if(/processVerify|antispider|【9010】/i.test(t))return 'VERIFY';if(/enc校验失败/.test(t))return 'ENC';if(/登录已失效|^\s*(?:请登录|用户登录)\s*$/.test(t))return 'LOGIN';return '';})()";
        readonly CoreWebView2 core;
        readonly List<CoreWebView2DevToolsProtocolEventReceiver> events=new List<CoreWebView2DevToolsProtocolEventReceiver>();
        readonly Dictionary<string,Dictionary<string,int>> worlds=new Dictionary<string,Dictionary<string,int>>();
        readonly HashSet<string> pending=new HashSet<string>();
        readonly HashSet<string> unavailable=new HashSet<string>();
        int generation;
        CancellationToken lifetime;
        readonly ControlGate gate;

        public SiteBrowser(CoreWebView2 view,ControlGate control=null) { core=view;gate=control; }
        void Listen(string name,Action<string,Map> sink) {
            var r=core.GetDevToolsProtocolEventReceiver(name);
            r.DevToolsProtocolEventReceived+=(s,e)=>{
                if(lifetime.IsCancellationRequested)return;
                try { sink(e.SessionId??"",Json.Parse(e.ParameterObjectAsJson)); }
                catch(Exception) { unavailable.Add(e.SessionId??""); }
            };
            events.Add(r);
        }
        async Task<Map> Call(string sid,string method,object args,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if(gate!=null)await gate.Wait(ct);
            var op=core.CallDevToolsProtocolMethodForSessionAsync(sid,method,Json.Pack(args));
            await Pending.Wait(op,ct);
            return Json.Parse(await op);
        }
        public async Task Start(CancellationToken ct) {
            lifetime=ct;ct.ThrowIfCancellationRequested();
            Listen("Runtime.executionContextCreated",(sid,data)=>{
                var ctx=Json.Get(data,"context") as Map;
                var aux=Json.Get(ctx,"auxData") as Map;
                string frame=Json.Str(aux,"frameId");
                if(!worlds.ContainsKey(sid) || frame=="" || !Object.Equals(Json.Get(aux,"isDefault"),true)) return;
                worlds[sid][frame]=Convert.ToInt32(Json.Get(ctx,"id"));
            });
            Listen("Runtime.executionContextDestroyed",(sid,data)=>{
                if(!worlds.ContainsKey(sid)) return;
                int id=Convert.ToInt32(Json.Get(data,"executionContextId"));
                foreach(var p in worlds[sid].Where(p=>p.Value==id).ToArray()) worlds[sid].Remove(p.Key);
            });
            Listen("Runtime.executionContextsCleared",(sid,data)=>{ if(worlds.ContainsKey(sid)) worlds[sid].Clear(); });
            Listen("Target.attachedToTarget",(sid,data)=>{
                string child=Json.Str(data,"sessionId");
                if(Json.Str(Json.Get(data,"targetInfo") as Map,"type")=="iframe" && child!="") Join(child);
            });
            Listen("Target.detachedFromTarget",(sid,data)=>{
                string child=Json.Str(data,"sessionId");
                worlds.Remove(child); pending.Remove(child); unavailable.Remove(child);
            });
            core.NavigationStarting+=(s,e)=>generation++;
            await Enable("",ct);
        }
        async void Join(string sid) {
            pending.Add(sid);
            try { await Enable(sid,lifetime); }
            catch(OperationCanceledException) { }
            catch(Exception) { if(worlds.ContainsKey(sid)) unavailable.Add(sid); }
            finally { pending.Remove(sid); }
        }
        async Task Enable(string sid,CancellationToken ct) {
            worlds[sid]=new Dictionary<string,int>();
            await Call(sid,"Page.enable",new{},ct);
            await Call(sid,"Runtime.enable",new{},ct);
            await Call(sid,"Target.setAutoAttach",new { autoAttach=true,waitForDebuggerOnStart=false,flatten=true,
                filter=new object[]{new {type="iframe",exclude=false},new {exclude=true}} },ct);
        }
        public async Task Navigate(Uri page,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            var signal=new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler=(s,e)=>signal.TrySetResult(e.IsSuccess);
            core.NavigationCompleted+=handler;
            try {
                OnlineTrace.Nav(page.AbsoluteUri);
                var result=await Call("","Page.navigate",new {url=page.AbsoluteUri},ct);
                if(Json.Str(result,"errorText")!="") throw new SiteProblem("章节导航失败","NAVIGATION_ERROR");
                var delay=Task.Delay(30000,ct);
                var op=await Task.WhenAny(signal.Task,delay);
                ct.ThrowIfCancellationRequested();
                if(Catalog.Blocked(core.Source)) {
                    OnlineTrace.Write("RUN-BLOCKED-NAV source="+(core.Source??""));
                    throw new Verification();
                }
                if(op!=signal.Task || !await signal.Task) throw new SiteProblem("章节未能加载，请检查浏览窗口","NAVIGATION_ERROR");
            } finally { core.NavigationCompleted-=handler; }
        }
        static void Frames(Map node,HashSet<string> frames) {
            if(node==null) return;
            var f=Json.Get(node,"frame") as Map;
            string frameUrl=Json.Str(f,"url");
            if(Catalog.Blocked(frameUrl)) {
                OnlineTrace.Write("RUN-BLOCKED-FRAME url="+frameUrl);
                throw new Verification();
            }
            frames.Add(Json.Str(f,"id"));
            foreach(var child in Json.Get(node,"childFrames") as object[]??new object[0]) Frames(child as Map,frames);
        }
        async Task<object> Inspect(string sid,int context,string expression,CancellationToken ct) {
            var data=await Call(sid,"Runtime.evaluate",new{expression=expression,contextId=context,returnByValue=true,
                silent=true,userGesture=false,awaitPromise=false,timeout=2500},ct);
            if(data.ContainsKey("exceptionDetails")) throw new SiteProblem("视频字段不可读","FIELD_UNREADABLE");
            return Json.Get(Json.Get(data,"result") as Map,"value");
        }
        const string ScrollScript=@"(()=>{let b=null;document.querySelectorAll('*').forEach(function(el){if(el.scrollHeight>el.clientHeight+50&&el.clientHeight>150){if(!b||el.scrollHeight>b.scrollHeight)b=el}});if(!b){window.scrollTo(0,document.body?document.body.scrollHeight:0);return 1}b.scrollTop=Math.min(b.scrollTop+b.clientHeight*1.5,b.scrollHeight);try{b.dispatchEvent(new Event('scroll',{bubbles:true}))}catch(e){}return 1})()";
        const string PlayScript=@"(()=>{var id=__ID__;var l=document.getElementsByTagName('video');for(var i=0;i<l.length;i++){var v=l[i];var m=((v.currentSrc||v.src||'').split(/[?#]/,1)[0].match(/[0-9a-f]{32}/i)||[''])[0];if(m&&m.toLowerCase()===id){if(v.paused){try{v.play()}catch(e){}}return 1}}return 0})()";
        const string PageScript=@"(()=>{if(typeof PCount==='undefined')return 0;PCount.next(__N__,'__CH__','__CO__','__CL__','');return 1})()";
        // 播放倍速（界面「播放窗口」页的倍速下拉选）：跟学习通自带倍速按钮改的是同一个 video.playbackRate，不改页面别的逻辑。
        // 每次 Read 前对目标视频设一次（页面自己的脚本若重置了倍速，下一轮轮询会重新设回来）。
        public double Rate=1.0;
        const string RateScript=@"(()=>{var id=__ID__;var r=__R__;var l=document.getElementsByTagName('video');var n=0;for(var i=0;i<l.length;i++){var v=l[i];var m=((v.currentSrc||v.src||'').split(/[?#]/,1)[0].match(/[0-9a-f]{32}/i)||[''])[0];if(m&&m.toLowerCase()===id){if(Math.abs(v.playbackRate-r)>0.001){try{v.playbackRate=r}catch(e){}}n++}}return n})()";
        async Task ApplyRate(string id,double rate,CancellationToken ct) {
            string expr=RateScript.Replace("__ID__","'"+id+"'").Replace("__R__",rate.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture));
            foreach(var sid in worlds.Keys.ToArray()) {
                ct.ThrowIfCancellationRequested();
                Dictionary<string,int> w;
                if(!worlds.TryGetValue(sid,out w)) continue;
                foreach(var cid in w.Values.ToArray()) {
                    ct.ThrowIfCancellationRequested();
                    try { await Inspect(sid,cid,expr,ct); } catch(Exception) { }
                }
            }
        }
        async Task RunOverContexts(string expr,CancellationToken ct) {
            foreach(var sid in worlds.Keys.ToArray()) {
                ct.ThrowIfCancellationRequested();
                Dictionary<string,int> w;
                if(!worlds.TryGetValue(sid,out w)) continue;
                foreach(var cid in w.Values.ToArray()) {
                    ct.ThrowIfCancellationRequested();
                    try { await Inspect(sid,cid,expr,ct); }
                    catch(OperationCanceledException) { throw; }
                    catch(SiteProblem) { throw; }
                    catch(Exception) { throw new SiteProblem("页面操作未完成，请检查当前窗口。","FRAME_UNAVAILABLE"); }
                }
            }
        }
        public Task ScrollDown(CancellationToken ct) {
            return RunOverContexts(ScrollScript,ct);
        }
        public Task Play(string id,CancellationToken ct) {
            return RunOverContexts(PlayScript.Replace("__ID__","'"+id+"'"),ct);
        }
        public Task GoPage(string chapterId,string courseId,string clazzId,int page,CancellationToken ct) {
            return RunOverContexts(PageScript.Replace("__N__","'"+page+"'").Replace("__CH__",chapterId).Replace("__CO__",courseId).Replace("__CL__",clazzId),ct);
        }
        public async Task<Batch> Read(Options o,Card card,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if(Catalog.Blocked(core.Source)) {
                OnlineTrace.Write("RUN-BLOCKED-READ source="+(core.Source??""));
                throw new Verification();
            }
            if(!o.IsStudy(core.Source,card.Chapter.Id)) {
                string u=core.Source??"";
                if(u.IndexOf("passport",StringComparison.OrdinalIgnoreCase)>=0 || u.IndexOf("/login",StringComparison.OrdinalIgnoreCase)>=0)
                    throw new SiteProblem("登录已失效：请在本窗口重新登录后，停止并重新读取清单。","LOGIN");
                if(u.IndexOf("chrome-error",StringComparison.OrdinalIgnoreCase)>=0)
                    throw new SiteProblem("网络异常，请检查网络连接后重试。","NETWORK");
                throw new SiteProblem("页面已变化：当前页面不是目标章节，请人工确认后继续。","PAGE_CHANGED");
            }
            if(Rate>0.001 && Math.Abs(Rate-1.0)>0.001) await ApplyRate(card.Id,Rate,ct);
            int start=generation;
            var batch=new Batch();
            int scanned=0;
            foreach(var sid in worlds.Keys.ToArray()) {
                ct.ThrowIfCancellationRequested();
                try {
                    var tree=Json.Get(await Call(sid,"Page.getFrameTree",new{},ct),"frameTree") as Map;
                    var frames=new HashSet<string>();
                    Frames(tree,frames);
                    string root=Json.Str(Json.Get(tree,"frame") as Map,"id");
                    if(!worlds.ContainsKey(sid)) { batch.Incomplete=true; continue; }
                    foreach(var row in worlds[sid].ToArray()) {
                        if(!frames.Contains(row.Key)) continue;
                        ct.ThrowIfCancellationRequested();
                        if(sid=="" && row.Key==root) {
                            string mark=Convert.ToString(await Inspect(sid,row.Value,VerificationText,ct))??"";
                            if(mark=="VERIFY") {
                                string snippet="";
                                try { snippet=Convert.ToString(await Inspect(sid,row.Value,"(document.body&&document.body.innerText||'').replace(/\\s+/g,' ').slice(0,80)",ct))??""; } catch { }
                                OnlineTrace.Write("RUN-BLOCKED-TEXT url="+(core.Source??"")+" body="+snippet);
                                throw new Verification();
                            }
                            if(mark=="ENC") throw new SiteProblem("课程访问校验失败，请在官方页面确认。","ENC");
                            if(mark=="LOGIN") throw new SiteProblem("登录已失效：请在本窗口重新登录后，停止并重新读取清单。","LOGIN");
                        }
                        var raw=await Inspect(sid,row.Value,ReadOnly,ct) as object[];
                        if(raw==null) { batch.Incomplete=true; continue; }
                        scanned++;
                        foreach(var item in raw) {
                            var sample=Json.Codec().ConvertToType<VideoSample>(item);
                            if(sample.id==null || !System.Text.RegularExpressions.Regex.IsMatch(sample.id,@"\A[a-f0-9]{32}\z")) sample.id="";
                            batch.Items.Add(sample);
                        }
                    }
                    foreach(var id in frames)
                        if(!worlds.Values.Any(w=>w.ContainsKey(id))) batch.Incomplete=true;
                } catch(OperationCanceledException) { throw; }
                catch(Verification) { throw; }
                catch(SiteProblem) { throw; }
                catch(Exception) { batch.Incomplete=true; }
            }
            ct.ThrowIfCancellationRequested();
            if(start!=generation || !o.IsStudy(core.Source,card.Chapter.Id)) throw new SiteProblem("采样时页面已切换，停止自动推进","PAGE_CHANGED");
            if(pending.Count!=0 || unavailable.Count!=0 || scanned==0) batch.Incomplete=true;
            return batch;
        }
    }
}
