using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LocalWatch;
using LocalWatch.Site;

// 4.2 GUI 回归（预览测试）：夹具在运行时写到 %TEMP%\LocalWatch-Preview-<guid>\，不进产品目录；
// 播放层由 IPlayer 测试桩经 SiteWindow.PlayerFactory 注入，不碰 WebView2 生命周期。
class Preview {
    sealed class DoneProbe : IPlayer {
        public int Reads;
        public Task Navigate(Uri page,CancellationToken ct){ return Task.FromResult(true); }
        public Task ScrollDown(CancellationToken ct){ return Task.FromResult(true); }
        public Task Play(string id,CancellationToken ct){ return Task.FromResult(true); }
        public Task GoPage(string chapterId,string courseId,string clazzId,int page,CancellationToken ct){ return Task.FromResult(true); }
        public Task<Batch> Read(Options o,Card card,CancellationToken ct){
            Reads++;
            var batch=new Batch();
            batch.Items.Add(new VideoSample{id=card.Id,ended=true,t=1,d=1,readyState=4,visibilityState="visible",rate=1});
            return Task.FromResult(batch);
        }
    }
    sealed class BlockingProbe : IPlayer {
        public readonly TaskCompletionSource<bool> Entered=new TaskCompletionSource<bool>();
        readonly TaskCompletionSource<bool> release=new TaskCompletionSource<bool>();
        public Task Navigate(Uri page,CancellationToken ct){ return Task.FromResult(true); }
        public Task ScrollDown(CancellationToken ct){ return Task.FromResult(true); }
        public Task Play(string id,CancellationToken ct){ return Task.FromResult(true); }
        public Task GoPage(string chapterId,string courseId,string clazzId,int page,CancellationToken ct){ return Task.FromResult(true); }
        public async Task<Batch> Read(Options o,Card card,CancellationToken ct){
            Entered.TrySetResult(true);
            await Pending.Wait(release.Task,ct,120000);
            var batch=new Batch();
            batch.Items.Add(new VideoSample{id=card.Id,ended=true,t=1,d=1,readyState=4,visibilityState="visible",rate=1});
            return batch;
        }
    }
    sealed class SlowSource : ICourseSource {
        public async Task<List<Course>> List(CancellationToken ct){ await Task.Delay(30000,ct); throw new Exception("should be cancelled"); }
    }

    const string CourseId="11", ClazzId="12", Cpi="13", ChapterId="30";
    const string VideoId1="11111111111111111111111111111111";
    const string VideoId2="44444444444444444444444444444444";

    static SiteWindow view;
    static string capture;
    static object Get(string key){ return typeof(SiteWindow).GetField(key,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(view); }
    static void Invoke(string method,params object[] args){ typeof(SiteWindow).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(view,args); }
    static void Expect(bool ok,string why){ if(!ok)throw new Exception(why); }
    static void Snap(string name){
        using(var b=new Bitmap(view.Width,view.Height)){
            view.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
            b.Save(Path.Combine(capture,name+".png"));
        }
    }
    static async Task Until(Func<bool> condition,string name,int ms=5000){
        for(int i=0;i<ms/50&&!condition();i++)await Task.Delay(50);
        if(!condition())throw new Exception("timeout: "+name);
    }
    static void Click(string key){ ((Button)Get(key)).PerformClick(); }
    static void Pick(int index){
        var list=(Panel)Get("courseList");
        foreach(Control c in list.Controls[index].Controls)if(c is Button){((Button)c).PerformClick();return;}
        throw new Exception("missing card button");
    }

    // ---- 文案扫描：Control.Text + AccessibleName + 全部子控件 ----
    static void Collect(Control c,StringBuilder sb){
        sb.Append(' ').Append(c.Text).Append(' ').Append(c.AccessibleName);
        foreach(Control child in c.Controls)Collect(child,sb);
    }
    static string AllText(Control root){
        var sb=new StringBuilder();Collect(root,sb);return sb.ToString();
    }
    static void CheckPage(Control page,string name){
        string text=AllText(page);
        Expect(text.IndexOf("演示",StringComparison.Ordinal)<0,"demo text remains on "+name);
        Expect(text.IndexOf("示例",StringComparison.Ordinal)<0,"sample text remains on "+name);
        Expect(text.IndexOf("体验",StringComparison.Ordinal)<0,"experience text remains on "+name);
        Expect(text.IndexOf("桌面规则",StringComparison.Ordinal)<0,"desktop rules entry remains on "+name);
    }

    // ---- 临时本地课程夹具（只写 %TEMP%\LocalWatch-Preview-<guid>\；不进 release\tests\fixture 或安装目录） ----
    static string CreateFixtureRoot(string root){
        string dir=Path.Combine(root,"fixture");
        if(Directory.Exists(dir))Directory.Delete(dir,true);
        Directory.CreateDirectory(dir);
        return dir;
    }
    static string CoursePage(string courseId,string chapterId){
        return "<html><body><input id='courseId' value='"+courseId+"'><input id='clazzid' value='"+ClazzId+"'><input id='cpi' value='"+Cpi+"'>"+
            "<a href=\"?chapterId="+chapterId+"\">第一章<span>1</span></a></body></html>";
    }
    // 第 0 页：1 insertvideo（入队）+ 1 insertdoc（文档）+ 1 insertwork（测验与作业）+ 1 insertflash（其他）
    static string CardsPageWithTasks(string videoId){
        string video="<iframe class=\"ans-attach-online ans-insertvideo-online\" data=\""+
            WebUtility.HtmlEncode("{\"objectid\":\""+videoId+"\",\"name\":\"视频甲\",\"jobid\":\"job-video\",\"type\":\".mp4\"}")+"\"></iframe>";
        string doc="<iframe class=\"ans-attach-online ans-insertdoc-online\" data=\""+
            WebUtility.HtmlEncode("{\"objectid\":\"22222222222222222222222222222222\",\"name\":\"文档甲\",\"jobid\":\"job-doc\"}")+"\"></iframe>";
        string work="<iframe module=\"insertwork\" data=\""+
            WebUtility.HtmlEncode("{\"objectid\":\"33333333333333333333333333333333\",\"name\":\"测验甲\",\"jobid\":\"job-work\"}")+"\"></iframe>";
        string flash="<iframe module=\"insertflash\" data=\""+
            WebUtility.HtmlEncode("{\"objectid\":\"55555555555555555555555555555555\",\"name\":\"其他甲\",\"jobid\":\"job-flash\"}")+"\"></iframe>";
        return "<html><body>"+video+doc+work+flash+"</body></html>";
    }
    static string EmptyCardsPage(){ return "<html><body></body></html>"; }
    static void WriteCourseFixture(string directory,string courseId,string chapterId,string videoId=VideoId1){
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"studentcourse.html"),CoursePage(courseId,chapterId));
        File.WriteAllText(Path.Combine(directory,"cards-"+chapterId+"-0.html"),CardsPageWithTasks(videoId));
        File.WriteAllText(Path.Combine(directory,"cards-"+chapterId+"-1.html"),EmptyCardsPage());
    }

    [STAThread] static int Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        int result=1;
        var dir=capture=Path.Combine(Path.GetTempPath(),"LocalWatch-Preview-"+Guid.NewGuid().ToString("N"));
        Console.WriteLine("Preview evidence: "+dir);
        Directory.CreateDirectory(dir);
        string fixtures=CreateFixtureRoot(dir);
        string course1=Path.Combine(fixtures,"course-one"),course2=Path.Combine(fixtures,"course-two");
        WriteCourseFixture(course1,CourseId,ChapterId,VideoId1);
        WriteCourseFixture(course2,CourseId,ChapterId,VideoId2);
        using(view=new SiteWindow(dir,new Log(dir))){
            view.ShowInTaskbar=false;view.Opacity=0;view.StartPosition=FormStartPosition.CenterScreen;
            view.Shown+=async(s,e)=>{
                try{
                    await Task.Delay(220);Snap("start");
                    // 1) 首页：两个入口（登录学习通 / 打开本地课程），无演示文案
                    if(view.HomeState!=HomeMode.Welcome||view.CurrentPage!=5)throw new Exception("first home");
                    var pages=(Panel[])Get("pages");
                    string home=AllText(pages[5]);
                    if(home.IndexOf("登录学习通",StringComparison.Ordinal)<0)throw new Exception("home login entry");
                    if(home.IndexOf("打开本地课程",StringComparison.Ordinal)<0)throw new Exception("home local entry");
                    CheckPage(pages[5],"首页");CheckPage(pages[6],"我的课程");CheckPage(pages[10],"设置");CheckPage(pages[4],"使用帮助");
                    Expect(AllText(pages[10]).IndexOf("读取我的课程",StringComparison.Ordinal)>=0,"settings online entry");
                    if(SiteWindow.ResolveHome(false,false,IdentityState.UserConfirmed)!=HomeMode.Choose ||
                       SiteWindow.ResolveHome(false,false,IdentityState.Unconfirmed)!=HomeMode.Welcome ||
                       SiteWindow.ResolveHome(true,true,IdentityState.UserConfirmed)!=HomeMode.Interrupted)throw new Exception("home priority");
                    var invalid=Options.Parse(Options.Example());invalid.pollSeconds=0;
                    try {invalid.Validate();throw new Exception("unvalidated");}catch(SiteProblem){}
                    Invoke("Go",10);Snap("settings");
                    Invoke("Go",4);Snap("help");
                    Invoke("Go",5);
                    // 2) 本地课程夹具：导入 → 确认页计数 视频1 / 文档1 / 测验与作业1 / 其他1
                    Invoke("OpenLibrary",new FileCourses(course1));
                    await Until(()=>view.CourseCount==1 && !view.Busy,"local course list");
                    Pick(0);
                    await Until(()=>view.CanConfirm && !view.Busy && view.CurrentPage==7,"local review");
                    Expect(view.VideoCount==1 && view.Counts.Documents==1 && view.Counts.Exercises==1 && view.Counts.Other==1,
                        "local counts "+view.VideoCount+"/"+view.Counts.Documents+"/"+view.Counts.Exercises+"/"+view.Counts.Other);
                    Snap("confirm");
                    // 3) 开始任务：PlayerFactory 注入 DoneProbe → SUCCESS → 结果页 + video-done.json
                    var done=new DoneProbe();
                    view.PlayerFactory=()=>done;
                    Click("confirm");
                    await Until(()=>view.Outcome=="SUCCESS" && !view.Busy,"run success",15000);
                    Expect(view.CurrentPage==8 && view.LampState==ActivityState.Finished && done.Reads>0,"result page");
                    var ws=(CourseSpace)Get("space");
                    string doneFile=Path.Combine(ws.ClassFolder((Options)Get("options")),"video-done.json");
                    Expect(File.Exists(doneFile) && File.ReadAllText(doneFile).IndexOf(VideoId1,StringComparison.OrdinalIgnoreCase)>=0,"video-done.json");
                    Snap("result");
                    // 4) 运行中停止：BlockingProbe → STOPPED / USER_STOP → 结果页
                    Invoke("OpenLibrary",new FileCourses(course2));
                    await Until(()=>view.CourseCount==1 && !view.Busy,"second course list");
                    Pick(0);
                    await Until(()=>view.CanConfirm && !view.Busy && view.CurrentPage==7,"second review");
                    var blocking=new BlockingProbe();
                    view.PlayerFactory=()=>blocking;
                    Click("confirm");
                    await Until(()=>blocking.Entered.Task.IsCompleted && view.Busy,"blocking read",10000);
                    view.Stop();
                    await Until(()=>!view.Busy && view.Outcome=="STOPPED","stopped result",10000);
                    Expect(view.CurrentPage==8,"stop result page");
                    Snap("stopped");
                    // 5) 锁屏回归：Desktop.Locked=true 仍能跑通本地课程（旧 Desktop.Ready 门禁不应回来）
                    try{
                        Desktop.Locked=true;
                        Invoke("OpenLibrary",new FileCourses(course2));
                        await Until(()=>view.CourseCount==1 && !view.Busy,"locked course list");
                        Pick(0);
                        await Until(()=>view.CanConfirm && !view.Busy && view.CurrentPage==7,"locked review");
                        view.PlayerFactory=()=>new DoneProbe();
                        Click("confirm");
                        await Until(()=>view.Outcome=="SUCCESS" && !view.Busy,"locked run",15000);
                        var lockedReport=(RunReport)Get("report");
                        Expect(lockedReport.Reason=="QUEUE_COMPLETE","locked stop reason "+lockedReport.Reason);
                        string lockedDone=Path.Combine(ws.ClassFolder((Options)Get("options")),"video-done.json");
                        Expect(File.Exists(lockedDone) && File.ReadAllText(lockedDone).IndexOf(VideoId2,StringComparison.OrdinalIgnoreCase)>=0,"locked done file");
                        Snap("locked-result");
                    } finally { Desktop.Locked=false; }
                    // 6) 中断标记（running.lock）
                    ws.Start("interrupted",null);Invoke("Go",5);
                    Expect(view.HomeState==HomeMode.Interrupted,"crash marker");
                    Snap("interrupted");ws.End("interrupted");
                    // 7) profile 隔离：换空间后清掉最近课程/跳过记录，其他文件保留
                    string before=ws.Id;
                    var one=Options.Parse(Options.Example());one.courseId="301";one.clazzId="51";
                    string root=ws.ClassFolder(one),evidence=Path.Combine(root,"video-done.json");
                    var journal=new Journal(root,one.courseId);
                    journal.Complete(new Card{Id="synthetic"});
                    File.WriteAllText(Path.Combine(root,"keep.txt"),"keep");
                    one.clazzId="52";
                    Expect(!new Journal(ws.ClassFolder(one),one.courseId).Has("synthetic"),"class leak");
                    one.clazzId="51";
                    ws.Start("new",new Course("local","fake","",dir));
                    string previous=ws.RecentFile;
                    Expect(ws.Recent(false)==null && ws.Recent(true)!=null && File.Exists(evidence),"recent disclosure");
                    Invoke("ForgetProfile");Invoke("Go",5);
                    Expect(ws.Id!=before && view.CourseCount==0 && view.HomeState==HomeMode.Welcome && view.VideoCount==0,"switch");
                    Expect(!File.Exists(previous) && !File.Exists(evidence) && File.Exists(Path.Combine(root,"keep.txt")) &&
                        !new Journal(ws.ClassFolder(one),one.courseId).Has("synthetic"),"profile isolation");
                    // 8) 取消读取后不保留旧队列
                    Invoke("OpenLibrary",new SlowSource());
                    view.Stop();
                    await Until(()=>!view.Busy,"cancel scan",1500);
                    Expect(!view.CanStart && !view.CanConfirm && view.VideoCount==0 && view.CurrentPage==5,"stale queue");
                    Console.WriteLine("PASS 4.2 GUI: home entries, local import, counts 1/1/1/1, result, stop, locked, interruption, profile isolation");
                    Console.WriteLine("PASS class isolation, current profile cleanup, cancel and stale queue invalidation");
                    result=0;Console.WriteLine("Preview workflow passed");
                }catch(Exception ex){Console.WriteLine(ex);}
                finally{view.RequestClose();}
            };
            Application.Run(view);
        }
        return result;
    }
}
