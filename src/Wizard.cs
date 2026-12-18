using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalWatch.Site {
    internal sealed partial class SiteWindow {
        CourseSpace space;
        Course selected,recent;
        List<Course> library=new List<Course>();
        bool arranging,noticeDismissed,prepared;
        string hint="";
        bool allowPersonal;
        internal static HomeMode ResolveHome(bool interrupted,bool hasRecent,IdentityState identity) {
            return interrupted?HomeMode.Interrupted:hasRecent?HomeMode.Recent:
                identity==IdentityState.UserConfirmed?HomeMode.Choose:HomeMode.Welcome;
        }
        void UpdateHome(){
            recent=space.Recent(allowPersonal);
            HomeState=ResolveHome(space.Interrupted && !noticeDismissed,recent!=null,Identity);
            homeTag.Text="LocalWatch   /   课程助手";
            primary.Glyph="\uE77B";primary.Text="登录学习通";
            homeTitle.Text="欢迎使用 LocalWatch";
            homeBody.Text="在官方页面登录后读取你的学习通课程。\n也可以打开本地课程文件夹。";
            if(HomeState==HomeMode.Choose){
                homeTitle.Text="选择一门课程";primary.Text="选择课程";primary.Glyph="\uE8F1";
                homeBody.Text="你已自行确认登录。点「读取我的课程」查看学习通课程，\n或打开本地课程。";
            } else if(HomeState==HomeMode.Recent){
                homeTag.Text="最近使用   /   "+(recent.Online?"学习通":"本地课程");
                homeTitle.Text=recent.Name;homeBody.Text="重新查看课程内容，核对视频后再开始。\n你也可以从「我的课程」切换到其他课程。";
                primary.Text="继续上次任务";primary.Glyph="\uE768";
            } else if(HomeState==HomeMode.Interrupted){
                homeTag.Text="上次未正常结束";homeTitle.Text="上次任务意外中断";
                homeBody.Text="没有自动重启任务。请先核对本地记录和课程内容，\n再决定是否继续。";
                primary.Text="查看并处理";primary.Glyph="\uE8F1";
            }
            if(hint.Length>0)homeBody.Text=hint;
            AccountText();
        }
        void HomeAction(){
            if(Busy)return;
            hint="";
            if(HomeState==HomeMode.Welcome)Login();
            else if(HomeState==HomeMode.Recent)SelectCourse(recent);
            else if(HomeState==HomeMode.Interrupted) {
                noticeDismissed=true;
                if(recent!=null)SelectCourse(recent);else ShowCourses();
            } else ShowCourses();
        }
        void AccountText(){
            account.Text=Identity==IdentityState.Checking?"确认中":Identity==IdentityState.UserConfirmed?"本人已确认登录":
                Identity==IdentityState.Unconfirmed?"无法确认登录":"未登录";
        }
        void OpenAccount(){
            if(!Busy)Go(10);
        }
        void NavigateUi(int page){
            if(arranging)return;
            if(Busy && page!=0 && page!=1 && page!=3)return;
            if(page==6)ShowCourses();
            else if(page==0 && !Busy && prepared)Go(7);
            else if(page==0 && !Busy && Outcome!=null)Go(8);
            else Go(page);
        }
        void ShowCourses(){
            if(Busy)return;
            hint="";
            if(library.Count==0 && recent!=null)library.Add(recent);
            DrawCourses();Go(6);
        }
        void DrawCourses(){
            courseList.SuspendLayout();
            while(courseList.Controls.Count!=0)courseList.Controls[0].Dispose();
            courseList.AutoScrollPosition=Point.Empty;
            courseIntro.Text=library.Count==0?"登录后读取学习通课程，或打开本地课程。":
                library.Count+" 门课程   ·   点击卡片查看视频及其他内容";
            if(library.Count==0) {
                var empty=Place(courseList,new Surface(),0,0,courseList.ClientSize.Width,255,Wide);
                L(empty,"这里还没有课程",26,39,650,44,15,true);
                L(empty,"打开已准备好的本地课程。",27,90,700,32,10,false,PaintKit.Gray);
            }
            int w=Math.Max(240,(courseList.ClientSize.Width-53)/3);
            int h=Math.Max(292,(int)(courseList.Font.Height*14.5));
            for(int i=0;i<library.Count;i++){
                var course=library[i];
                var surface=Place(courseList,new Surface(),i%3*(w+14),i/3*(h+14),w,h);
                Place(surface,new Cover(i%3),12,11,w-24,h-176);
                var cap=L(surface,(course.Online?"学习通":"本地课程")+"    /    "+(i+1).ToString("00"),18,h-157,w-36,23,9,true,PaintKit.Green);
                cap.TextAlign=ContentAlignment.MiddleLeft;
                L(surface,course.Name,17,h-134,w-34,36,12,true);
                L(surface,course.Caption,18,h-99,w-36,29,9.5f,false,PaintKit.Gray);
                var btn=B(surface,"查看课程  ›","",17,h-58,w-34,()=>SelectCourse(course),0,39);
                btn.AccessibleName="查看课程 "+course.Name;
                foreach(Control c in surface.Controls)if(c!=btn){c.Cursor=Cursors.Hand;c.Click+=(sender,e)=>SelectCourse(course);}
                surface.Cursor=Cursors.Hand;surface.Click+=(sender,e)=>SelectCourse(course);
            }
            courseList.ResumeLayout(true);
        }
        void PickLocal() {
            if(Busy)return;
            using(var picker=new FolderBrowserDialog{Description="选择一门课程的文件夹，或包含多门课程的上级文件夹",ShowNewFolderButton=false}){
                if(picker.ShowDialog(this)==DialogResult.OK)OpenLibrary(new FileCourses(picker.SelectedPath));
            }
        }
        CancellationToken Arrange(string title,int milliseconds){
            arranging=true;waitTitle.Text=title;Go(11);
            var token=Begin();cancel.CancelAfter(milliseconds);return token;
        }
        void CompleteArrangement(){
            arranging=false;Finish();
        }
        async void OpenLibrary(ICourseSource source){
            if(Busy)return;
            prepared=false;selected=null;Outcome=null;plan=null;Counts=null;
            ResetView();summary.Text="请选择课程";detail.Text="核对课程内容后再开始。";
            var token=Arrange("正在查看课程…",15000);
            try {
                var items=source.List(token);
                await Pending.Wait(items,token,15000);
                token.ThrowIfCancellationRequested();
                library=await items;
                if(source is FileCourses && recent==null && !File.Exists(space.RecentFile))allowPersonal=true;
                DrawCourses();Go(6);
                if(library.Count==0)courseIntro.Text="没有找到课程，请重新选择课程文件夹。";
            }catch(OperationCanceledException){hint="已取消或等待超时。可以重新打开课程。";Go(5);}
            catch(Exception){hint="未能打开课程。请检查文件夹是否可读取，然后重试。";Go(5);}
            finally {CompleteArrangement();}
        }
        void SelectCourse(Course value){
            if(Busy || value==null)return;
            selected=value;prepared=false;Outcome=null;hint="";
            allowPersonal=true;
            if(value.Online){ PrepareOnline(value); return; }
            onlineEnc=null;
            input=value.Path;
            LoadPlan();
        }
        // ---------------- 在线课程（4.2.0 补齐：登录态下读取学习通课程） ----------------
        string onlineEnc;
        // 抓目录的导航间隔：每次 cards 翻页前随机等 1.2–2.5 秒，避免 58 秒 78 次导航的机器节奏。
        static readonly Random NavRnd=new Random();
        static int NavGap(int min,int max) { lock(NavRnd) { return min+NavRnd.Next(max-min+1); } }
        async void SyncOnline(){
            if(Busy)return;
            if(Identity!=IdentityState.UserConfirmed){ hint="请先登录学习通。"; Go(5); return; }
            hint="";
            // 读取期间按「读取中」处理：禁用导航/暂停（否则用户切走页面就看不到第 9 页的「取消」，暂停还会把 gate 卡住而 SyncOnline 根本不看 gate）。
            reading=true;
            prepared=false;selected=null;Outcome=null;plan=null;Counts=null;
            ResetView();summary.Text="请选择课程";detail.Text="核对课程内容后再开始。";
            loginHint.Text="正在读取学习通课程…";Go(9);
            var token=Begin();cancel.CancelAfter(TimeSpan.FromMinutes(3));
            string failure=null;
            try {
                var list=new OnlineCourses(loginHost,space.Browser,msg=>loginHint.Text=msg).List(token);
                await Pending.Wait(list,token,180000);
                token.ThrowIfCancellationRequested();
                library=await list;
                // 课程都能读出来了 = 登录态确实有效：把身份和首页状态一起同步成「已确认登录」。
                if(Identity!=IdentityState.UserConfirmed || !ConfirmedRecently()) {
                    Identity=IdentityState.UserConfirmed; allowPersonal=true; RememberConfirmed();
                }
                AccountText(); UpdateHome();
            } catch(OperationCanceledException) { failure="已取消或等待超时。可以重新读取课程。"; }
            catch(Exception ex) {
                failure=ex is SiteProblem?ex.Message:"没有读到课程。请先在官方页面登录学习通。";
                var problem=ex as SiteProblem;
                if(problem!=null && problem.Code=="LOGIN") { ForgetConfirmed(); Identity=IdentityState.Unconfirmed; AccountText(); }
            }
            finally { reading=false; Finish(); }
            DrawCourses();Go(6);
            if(failure!=null){ hint=failure; courseIntro.Text=failure; }
        }
        // 遇到 9010 验证页：把页面留在屏幕上等用户填验证码，填完继续这一步。
        async Task GotoChecked(OnlineSession s,string url,CancellationToken token) {
            await s.GotoThroughVerify(url,token,msg=>loginHint.Text=msg);
        }
        // 单次导航超时（20s）后重试一次：实测有整章加载到一半因一次超时就整轮退回列表的情况。
        async Task GotoRetry(OnlineSession s,string url,CancellationToken token) {
            for(int a=0;a<2;a++) {
                SiteProblem fail=null;
                try { await GotoChecked(s,url,token); return; }
                catch(SiteProblem ex) { fail=ex; }
                if(a==1 || fail.Code=="VERIFICATION" || fail.Code=="LOGIN") throw fail;
                OnlineTrace.Write("GotoRetry after "+fail.Code+" url="+url);
                await Task.Delay(1500,token);
            }
        }
        internal static Dictionary<string,string> LoadChapterProgress(string file) {
            var map=new Dictionary<string,string>();
            try {
                if(!File.Exists(file)) return map;
                foreach(var kv in Json.Parse(File.ReadAllText(file))) {
                    string v=Convert.ToString(kv.Value);
                    if(!String.IsNullOrEmpty(v)) map[kv.Key]=v;
                }
            } catch { }
            return map;
        }
        // 24 小时内、文件齐全且以「无任务点页」收尾的章节 → 直接复用本地 cards 文件，不再重新导航。
        internal static bool ChapterCached(string dir,Chapter ch,Dictionary<string,string> done) {
            string stamp;
            if(!done.TryGetValue(ch.Id,out stamp)) return false;
            DateTimeOffset at;
            if(!DateTimeOffset.TryParse(stamp,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out at)) return false;
            if(DateTimeOffset.Now-at>TimeSpan.FromHours(24) || at-DateTimeOffset.Now>TimeSpan.FromMinutes(5)) return false;
            for(int n=0;n<20;n++) {
                string f=Path.Combine(dir,"cards-"+ch.Id+"-"+n+".html");
                if(!File.Exists(f)) return false;
                try {
                    string html=File.ReadAllText(f,new System.Text.UTF8Encoding(false,true));
                    if(Catalog.Cards(ch,n,html).Count==0) return true;
                } catch { return false; }
            }
            return false;
        }
        async void PrepareOnline(Course value){
            if(Busy || value==null)return;
            selected=value;prepared=false;Outcome=null;hint="";
            reading=true;   // 读取章节期间同「读取中」：禁导航/暂停，只留第 9 页的「取消」
            loginHint.Text="正在读取课程内容…";Go(9);
            var token=Begin();cancel.CancelAfter(TimeSpan.FromMinutes(25));
            string failure=null;bool ok=false;string gotEnc="";
            string dir=Path.Combine(folder,"online",value.CourseId+"-"+value.ClazzId);
            Directory.CreateDirectory(dir);
            string progressFile=Path.Combine(dir,"cards-progress.json");
            string stage="start";
            try {
                OnlineTrace.Write("--- PrepareOnline start course="+value.CourseId+" clazz="+value.ClazzId+" ---");
                var done=LoadChapterProgress(progressFile);
                using(var s=await OnlineSession.Open(loginHost,space.Browser,token)) {
                    stage="middle";
                    await GotoRetry(s,"https://mooc1.chaoxing.com/visit/stucoursemiddle?courseid="+value.CourseId+"&clazzid="+value.ClazzId+"&vc=1&cpi="+value.Cpi,token);
                    string shell=await s.Html(token);
                    gotEnc=Regex.Match(shell,@"enc=([0-9a-f]{20,})",RegexOptions.IgnoreCase).Groups[1].Value;
                    string openc=Regex.Match(shell,@"openc=([0-9a-f]{20,})",RegexOptions.IgnoreCase).Groups[1].Value;
                    string cpi=value.Cpi;
                    var cpiMatch=Regex.Match(shell,@"cpi=(\d+)");
                    if(cpiMatch.Success) cpi=cpiMatch.Groups[1].Value;
                    if(gotEnc=="") throw new SiteProblem("没有取到课程校验参数，请重新登录后再试。","ENC");
                    string url="https://mooc1.chaoxing.com/mooc-ans/mycourse/studentcourse?courseId="+value.CourseId
                        +"&clazzid="+value.ClazzId+"&ut=s&enc="+gotEnc+"&cpi="+cpi+"&openc="+openc+"&fromMiddle=1";
                    stage="studentcourse";
                    await GotoRetry(s,url,token);
                    string sc=await s.Html(token);
                    File.WriteAllText(Path.Combine(dir,"studentcourse.html"),sc);
                    var o=Options.Parse(Options.Example()); o.source="files";
                    var chapters=Catalog.Chapters(o,sc);
                    int chapterIndex=0;
                    foreach(var ch in chapters) {
                        chapterIndex++;
                        loginHint.Text="正在读取课程内容  "+chapterIndex+" / "+chapters.Count+"  ·  "+ch.Name;
                        if(ChapterCached(dir,ch,done)) { OnlineTrace.Write("PrepareOnline 复用已下载章节 "+ch.Id+" ("+chapterIndex+"/"+chapters.Count+")"); continue; }
                        for(int n=0;n<20;n++) {
                            token.ThrowIfCancellationRequested();
                            await Task.Delay(NavGap(1200,2500),token);
                            stage="chapter "+chapterIndex+"/"+chapters.Count+" id="+ch.Id+" page="+n;
                            string cu="https://mooc1.chaoxing.com/mooc-ans/knowledge/cards?clazzid="+value.ClazzId+"&courseid="+value.CourseId
                                +"&knowledgeid="+ch.Id+"&num="+n+"&ut=s&cpi="+cpi+"&mooc2=0&isMicroCourse=false&editorPreview=0";
                            await GotoRetry(s,cu,token);
                            stage="chapter "+chapterIndex+"/"+chapters.Count+" id="+ch.Id+" page="+n+" read";
                            string h=await s.Html(token);
                            File.WriteAllText(Path.Combine(dir,"cards-"+ch.Id+"-"+n+".html"),h);
                            // 与 Catalog.Plan 的翻页判据一致：这一页已经没有任何任务点 → 该章结束。
                            if(Catalog.Cards(ch,n,h).Count==0) break;
                            if(n==19) throw new SiteProblem("章节分页过多，未能确认视频清单 · "+ch.Name,"PAGES");
                        }
                        done[ch.Id]=DateTimeOffset.Now.ToString("o");
                        try { Json.Save(progressFile,done); } catch { }
                    }
                }
                OnlineTrace.Write("--- PrepareOnline done "+OnlineTrace.Stats()+" ---");
                onlineEnc=gotEnc; input=dir; ok=true;
            } catch(OperationCanceledException) { failure="已取消或等待超时。可以重新选择课程。"; OnlineTrace.Write("PrepareOnline CANCELED at "+stage); }
            catch(Exception ex) {
                failure=ex is SiteProblem?ex.Message:"读取课程内容失败，请检查网络后重试。";
                OnlineTrace.Write("PrepareOnline FAILED at "+stage+" :: "+ex.GetType().Name+": "+ex.Message);
            }
            finally { reading=false; Finish(); }
            if(ok) LoadPlan(); else { if(failure!=null) Note("课程内容读取中断 · "+failure); DrawCourses();Go(6); hint=failure; courseIntro.Text=failure; }
        }
        void ShowReview() {
            prepared=true;Outcome=null;
            reviewName.Text=selected==null?"课程 "+options.courseId:selected.Name;
            reviewDetail.Text="播放主机  "+options.baseHost+"   ·   请核对后再开始";
            int[] n={plan.Count,Counts.Documents,Counts.Exercises,Counts.Other};
            for(int i=0;i<n.Length;i++)reviewValues[i].Text=n[i].ToString();
            reviewItems.Items.Clear();
            for(int i=0;i<plan.Count;i++)reviewItems.Items.Add((i+1).ToString("00")+"      "+plan[i].Chapter.Name+"    /    "+plan[i].Name);
            if(plan.Count==0)reviewItems.Items.Add("这门课程没有可处理的视频，请更换课程。");
            if(!registered)reviewDetail.Text="急停热键被占用，请解除占用后重新启动。";
            confirm.Text="开始任务";
            Go(7);
        }
        void ShowOutcome(Journal history,bool wasReading){
            Outcome=report.Result;prepared=false;
            resultName.Text=selected==null?"本地任务":selected.Name;
            resultTitle.Text=Outcome=="SUCCESS"?"本轮视频已处理" : StatusText(Outcome);
            resultTitle.ForeColor=warning?PaintKit.Amber:PaintKit.Green;
            int done=history==null?0:history.Completed;
            int skipped=history==null?0:history.Skipped,failed=history==null?0:history.Failed;
            int? remaining=report.Total-done-skipped-failed;
            resultValues[0].Text=done.ToString();
            resultValues[1].Text=skipped.ToString();
            resultValues[2].Text=failed.ToString();
            resultValues[3].Text=remaining.HasValue?Math.Max(0,remaining.Value).ToString():"—";
            resultNote.Text=warning?detail.Text:Outcome=="STOPPED"?"本轮已停止。需要时可以重新选择课程。":
                "本地进度仅表示观察到视频片尾，平台结果请在官方页面确认。";
            if(Counts!=null && !wasReading)resultNote.Text+="\n未处理内容    文档 "+Counts.Documents+"    测验与作业 "+Counts.Exercises+"    其他 "+Counts.Other;
            Go(8);
        }
    }
}
