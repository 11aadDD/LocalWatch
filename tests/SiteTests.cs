using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using LocalWatch.Site;

internal static class SiteTests {
    const string A="11111111111111111111111111111111";
    const string B="22222222222222222222222222222222";
    static int checks;
    static void Expect(bool ok,string message) {
        if(!ok) throw new Exception(message); checks++;
    }
    static string Tag(string kind,string id) {
        return "<iframe data='{"+"&quot;objectid&quot;:&quot;"+id+"&quot;,&quot;name&quot;:&quot;甲 &amp; 乙&quot;}' module=\""+kind+"\"></iframe>";
    }
    sealed class Fake : IPlayer {
        public int Visits;
        public Task Navigate(Uri u,CancellationToken t) { Visits++; return Task.FromResult(true); }
        public Task<Batch> Read(Options o,Card c,CancellationToken t) {
            var b=new Batch();
            b.Items.Add(new VideoSample{id=c.Id,ended=true,t=15,d=15,paused=true,readyState=4});
            return Task.FromResult(b);
        }
        public Task ScrollDown(CancellationToken t) { return Task.FromResult(true); }
        public Task Play(string id,CancellationToken t) { return Task.FromResult(true); }
        public Task GoPage(string a,string b,string c,int d,CancellationToken t) { return Task.FromResult(true); }
    }
    static string State(Batch b,bool loaded=true) {
        VideoSample v; return Runner.Decide(b,A,loaded,out v);
    }
    public static int Run(string dir) {
        checks=0;
        string html="<input id='courseId' value='910'><input value='920' name='clazzid'>"+
            "<input id='cpi' value='30'><a href='?chapterId=1'>无任务</a>"+
            "<a href='?chapterId=22'><b>第 2 章</b><span>3</span></a><a href='?chapterId=33'>第三章 *2*</a>";
        var opt=Options.Parse(Options.Example());
        var chapters=Catalog.Chapters(opt,html);
        Expect(chapters.Count==2 && chapters[0].Name=="第 2 章" && chapters[1].Left==2,"chapter names and left");
        Expect(opt.courseId=="910" && opt.clazzId=="920" && opt.cpi=="30","numeric identifiers");
        var notes=new List<string>();
        int calls=0;
        string page=Tag("insertdoc",B)+Tag("insertvideo",A)+Tag("test",B);
        var plan=Catalog.Plan(opt,(id,n)=>{
            calls++;
            if(id==null) return Task.FromResult(html);
            if(id=="33") return Task.FromResult(n==0?Tag("insertvideo",B):"");
            return Task.FromResult(n==0?page:Tag("insertvideo",B));
        },notes.Add,CancellationToken.None).GetAwaiter().GetResult();
        Expect(calls==6 && plan.Count==2 && plan[1].Page==1,"pagination until duplicates");
        Expect(notes.Any(x=>x.Contains("insertdoc")) && notes.Any(x=>x.Contains("test")),"nonvideo log");
        Expect(plan[0].Name=="甲 & 乙" && plan[0].Id==A,"entity decode");
        foreach(string marker in new[]{"processVerify","【9010】"}) {
            bool blocked=false;
            try { Catalog.Cards(chapters[0],1,marker+page); } catch(Verification) { blocked=true; }
            Expect(blocked,"verification barrier");
        }
        // 课程列表 HTML 里会出现无关的「9010」（如课程编号）→ 不算风控；只认 【9010】/processVerify/antispider。
        Expect(!Catalog.Blocked(page+"<a href='?courseId=9010'>课程</a>"),"bare 9010 is not verification");
        Expect(Catalog.Blocked(page+"antispiderShowVerify"),"antispider url is verification");
        var b=new Batch();
        Expect(State(b,false)=="LOADING" && State(b)=="NO_MEDIA","grace");
        b.Incomplete=true;
        Expect(State(b)=="FRAME_UNAVAILABLE","unreadable frame");
        b.Incomplete=false;
        b.Items.Add(new VideoSample{id=B,ended=true});
        Expect(State(b)=="NO_MATCH","wrong id");
        var target=new VideoSample{id=A,t=2,d=10,paused=true,readyState=4};
        b.Items.Add(target);
        Expect(State(b)=="STALLED","paused");
        target.paused=false;
        Expect(State(b)=="PLAYING","playing");
        target.seeking=true; target.t=9.8;
        Expect(State(b)=="SEEKING","seek guard");
        target.seeking=false;
        Expect(State(b)=="COMPLETED","near end");
        target.t=0;target.d=null;
        Expect(State(b)=="WAIT_METADATA","no duration");
        target.ended=true;
        Expect(State(b)=="COMPLETED","ended");
        target.ambiguous=true;
        Expect(State(b)=="AMBIGUOUS","multiple ids in one source");
        target.ambiguous=false;
        b.Items.Add(target);
        Expect(State(b)=="AMBIGUOUS","duplicates");
        Expect(opt.IsStudy(opt.Study("22").AbsoluteUri,"22") && !opt.IsStudy(opt.Study("33").AbsoluteUri,"22"),"navigation bound");
        var view=new Fake(); var j=new Journal(dir,opt.courseId);
        var runner=new Runner(opt,view,j,new ControlGate(notes.Add),notes.Add,notes.Add);
        Expect(runner.Run(plan,CancellationToken.None).GetAwaiter().GetResult()=="SUCCESS" && view.Visits==2,"queue");
        var restored=new Journal(dir,opt.courseId);
        Expect(restored.Has(A)&&restored.Has(B)&& !new Journal(dir,"999").Has(A),"durable per-course skip");
        new Runner(opt,view,restored,new ControlGate(notes.Add),notes.Add,notes.Add).Run(plan,CancellationToken.None).GetAwaiter().GetResult();
        Expect(view.Visits==2 && restored.Skipped==2,"restart");
        var rows=File.ReadAllLines(Directory.GetFiles(dir,"video-*.jsonl")[0]);
        Expect(rows.Length==4 && rows.All(x=>Json.Parse(x).ContainsKey("visibilityState")),"sample fields");
        var empty=new Empty();
        opt.loadSeconds=0; opt.maxConsecutiveErrors=2;
        var failed=new Journal(dir,"919");
        string result=new Runner(opt,empty,failed,new ControlGate(notes.Add),notes.Add,notes.Add).Run(plan,CancellationToken.None).GetAwaiter().GetResult();
        Expect(result=="NEEDS_ATTENTION" && failed.Failed==2 && !failed.Has(A),"no media not completed");
        opt.loadSeconds=25; opt.timeoutMinutes=0; opt.retries=6; opt.maxConsecutiveErrors=1;
        empty.Count=0;
        new Runner(opt,empty,new Journal(dir,"929"),new ControlGate(notes.Add),notes.Add,notes.Add).Run(plan,CancellationToken.None).GetAwaiter().GetResult();
        Expect(empty.Count==7,"one navigation plus six retries");
        // 目录续抓：以「无任务点页」收尾的章节 24 小时内直接复用本地文件；过期或缺终止页都不复用。
        string cache=Path.Combine(dir,"cached"); Directory.CreateDirectory(cache);
        var cached=new Chapter{Id="77",Name="c",Left=1};
        File.WriteAllText(Path.Combine(cache,"cards-77-0.html"),Tag("insertvideo",A));
        File.WriteAllText(Path.Combine(cache,"cards-77-1.html"),"");
        var doneMap=new Dictionary<string,string>(); doneMap["77"]=DateTimeOffset.Now.ToString("o");
        Expect(SiteWindow.ChapterCached(cache,cached,doneMap),"chapter cache reuse");
        doneMap["77"]=DateTimeOffset.Now.AddHours(-25).ToString("o");
        Expect(!SiteWindow.ChapterCached(cache,cached,doneMap),"chapter cache expiry");
        doneMap["77"]=DateTimeOffset.Now.ToString("o"); File.Delete(Path.Combine(cache,"cards-77-1.html"));
        Expect(!SiteWindow.ChapterCached(cache,cached,doneMap),"chapter cache requires terminal page");
        Expect(SiteWindow.LoadChapterProgress(Path.Combine(dir,"no-such-progress.json")).Count==0,"missing progress file");
        Directory.Delete(cache,true);   // Tests.Main 的 finally 只删 dir 下的文件，子目录要自己清
        // 登录页可信判定：扫码成功后学习通会跳 http://i.mooc.chaoxing.com/（明文 http）也要放行；别的域照旧拒绝。
        Expect(SiteWindow.TrustedLoginPage("https://passport2.chaoxing.com/login"),"trusted https login page");
        Expect(SiteWindow.TrustedLoginPage("http://i.mooc.chaoxing.com/"),"trusted http post-login redirect");
        Expect(!SiteWindow.TrustedLoginPage("http://evil.example/"),"untrusted http host");
        Expect(!SiteWindow.TrustedLoginPage("https://chaoxing.com.evil.example/"),"untrusted suffix host");
        return checks;
    }
    sealed class Empty : IPlayer {
        public int Count;
        public Task Navigate(Uri u,CancellationToken t) {Count++;return Task.FromResult(true);}
        public Task<Batch> Read(Options o,Card c,CancellationToken t) {return Task.FromResult(new Batch());}
        public Task ScrollDown(CancellationToken t) { return Task.FromResult(true); }
        public Task Play(string id,CancellationToken t) { return Task.FromResult(true); }
        public Task GoPage(string a,string b,string c,int d,CancellationToken t) { return Task.FromResult(true); }
    }

    // Offline integration fixture. No course site, playback, keyboard or mouse input.
    public static int Window() {
        Application.EnableVisualStyles();
        int result=1;
        string root=Path.Combine(Path.GetTempPath(),"LocalWatch-Browser-"+Guid.NewGuid().ToString("N"));
        string assets=Path.Combine(root,"static");
        Directory.CreateDirectory(assets);
        string childHost="f"+Guid.NewGuid().ToString("N").Substring(0,12)+".invalid";
        File.WriteAllText(Path.Combine(assets,"study.html"),"<video preload='none' src='"+B+".mp4'></video><iframe src='frame.html'></iframe><iframe src='https://"+childHost+"/child.html'></iframe>");
        File.WriteAllText(Path.Combine(assets,"child.html"),"<video preload='none' src='aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.mp4'></video>");
        File.WriteAllText(Path.Combine(assets,"frame.html"),"<video preload='none' src='"+A+".mp4'></video>");
        using(var f=new Form {Text="本地采样检查",Width=600,Height=360,ShowInTaskbar=false,Opacity=0}) {
            var view=new WebView2{Dock=DockStyle.Fill}; f.Controls.Add(view);
            f.Shown+=async (sender,e)=>{
                try {
                    var browser=await SiteWindow.Initialize(view,Path.Combine(root,"view"),CancellationToken.None);
                    var o=Options.Parse(Options.Example());
                    o.baseHost="t"+Guid.NewGuid().ToString("N").Substring(0,12)+".invalid";
                    o.studyPath="/study.html"; o.courseId="1"; o.clazzId="2";
                    view.CoreWebView2.SetVirtualHostNameToFolderMapping(o.baseHost,assets,CoreWebView2HostResourceAccessKind.DenyCors);
                    view.CoreWebView2.SetVirtualHostNameToFolderMapping(childHost,assets,CoreWebView2HostResourceAccessKind.DenyCors);
                    var card=new Card{Id=A,Chapter=new Chapter{Id="3"}};
                    await browser.Navigate(o.Study("3"),CancellationToken.None);
                    await Task.Delay(450);
                    var b=await browser.Read(o,card,CancellationToken.None);
                    Console.WriteLine("Frames: "+b.Items.Count+" videos; partial="+b.Incomplete);
                    Expect(b.Items.Count==3 && !b.Incomplete && b.Items.Any(x=>x.id==A) && b.Items.Any(x=>x.id==B) && b.Items.Any(x=>x.id==new string('a',32)),"video discovery");
                    Expect(b.Items.All(x=>x.paused && !x.muted && !x.ended && x.rate==1),"media unchanged");
                    Console.WriteLine("PASS: top and child video inspection");
                    using(var stop=new CancellationTokenSource()) {
                        var sampling=browser.Read(o,card,stop.Token);
                        Expect(!sampling.IsCompleted,"expected pending browser read");
                        var stopwatch=System.Diagnostics.Stopwatch.StartNew();
                        stop.Cancel();
                        try{await sampling;throw new Exception("pending browser read accepted after stop");}
                        catch(OperationCanceledException){}
                        stopwatch.Stop();
                        Expect(stopwatch.ElapsedMilliseconds<=3000,"browser read cancellation exceeded target");
                        Console.WriteLine("Local WebView2 pending read cancelled in "+stopwatch.Elapsed.TotalMilliseconds.ToString("F2")+" ms");
                    }
                    foreach(var pair in new[]{new[]{"login","登录已失效","LOGIN"},new[]{"invalid","enc校验失败","ENC"},new[]{"blocked","【9010】","VERIFICATION"}}) {
                        o.studyPath="/"+pair[0]+".html";
                        File.WriteAllText(Path.Combine(assets,pair[0]+".html"),"<meta charset='utf-8'><p>"+pair[1]+"</p>");
                        string code="";
                        try {
                            await browser.Navigate(o.Study("3"),CancellationToken.None);
                            await Task.Delay(180);
                            await browser.Read(o,card,CancellationToken.None);
                        } catch(SiteProblem error){code=error.Code;}
                          catch(Verification){code="VERIFICATION";}
                        Expect(code==pair[2],"category lost: "+pair[2]+" got "+code);
                        Console.WriteLine("PASS local classification "+code);
                    }
                    using(var cancel=new CancellationTokenSource()){
                        cancel.Cancel();
                        try{await browser.Read(o,card,cancel.Token);throw new Exception("read ignored cancellation");}
                        catch(OperationCanceledException){}
                    }
                    string user=Path.Combine(root,"offline-account");
                    string local=Path.Combine(user,"site");Directory.CreateDirectory(local);
                    var space=new CourseSpace(local);
                    Directory.CreateDirectory(space.Browser);
                    using(var window=new SiteWindow(user,new LocalWatch.Log(user))){
                        window.Opacity=0;window.ShowInTaskbar=false;window.Show(f);
                        Expect(window.Identity==IdentityState.Unconfirmed,"persisted browser was trusted");
                        await window.ClearAccount(false);
                        Expect(!window.Busy && window.Identity==IdentityState.SignedOut && new CourseSpace(local).Id!=space.Id,"clear from temp browser");
                        window.RequestClose();
                    }
                    Console.WriteLine("PASS isolated WebView2 profile clear and workspace rotation");
                    result=0;
                } catch(Exception ex) { Console.WriteLine(ex.ToString()); }
                finally { f.Close(); }
            };
            Application.Run(f);
        }
        return result;
    }
}
