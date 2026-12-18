using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalWatch.Site {
    // 诊断：所有在线导航与风控现场统一写入 online-trace.log。
    // 每行格式：HH:mm:ss.fff [nav#序号 距上次导航] 内容；nav# 是进程内累计导航序号，用行首序号相减即得「本轮导航次数」。
    internal static class OnlineTrace {
        static readonly object Sync=new object();
        static int navs;
        static DateTime lastNav=DateTime.MinValue;
        static readonly List<double> gaps=new List<double>();
        public static volatile bool Enabled=true;   // 工作区在临时目录（测试/命令行夹具）时关掉，别把测试行写进用户日志
        public static string FilePath {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalWatch","online-trace.log"); }
        }
        static string Num(double v) { return v.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture); }
        static void Append(string line) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.AppendAllText(FilePath,line+Environment.NewLine,new System.Text.UTF8Encoding(false));
            } catch { }
        }
        public static void Nav(string url) {
            if(!Enabled) return;
            lock(Sync) {
                var now=DateTime.Now;
                string gap="-";
                if(lastNav!=DateTime.MinValue) {
                    double g=(now-lastNav).TotalSeconds;
                    gaps.Add(g);
                    if(gaps.Count>5000) gaps.RemoveAt(0);
                    gap="+"+Num(g)+"s";
                }
                navs++; lastNav=now;
                Append(now.ToString("HH:mm:ss.fff")+" [nav#"+navs+" "+gap+"] "+url);
            }
        }
        public static void Write(string msg) {
            if(!Enabled) return;
            lock(Sync) {
                var now=DateTime.Now;
                string gap=lastNav==DateTime.MinValue?"sinceNav none":"sinceNav "+Num((now-lastNav).TotalSeconds)+"s";
                Append(now.ToString("HH:mm:ss.fff")+" [nav#"+navs+" "+gap+"] "+msg);
            }
        }
        public static string Stats() {
            lock(Sync) {
                if(gaps.Count==0) return "navs="+navs+" gaps=none";
                double min=double.MaxValue,max=0,sum=0;
                foreach(var g in gaps) { if(g<min)min=g; if(g>max)max=g; sum+=g; }
                return "navs="+navs+" gaps n="+gaps.Count+" min="+Num(min)+"s avg="+Num(sum/gaps.Count)+"s max="+Num(max)+"s";
            }
        }
    }

    // 通过已确认登录的本地 WebView2 配置文件读取课程页面。
    // 只在页面上下文里读取页面 HTML；不导入、不导出、不缓存登录 Cookie。
    internal sealed class OnlineSession : IDisposable {
        readonly WebView2 view;
        readonly CoreWebView2 core;
        readonly Control host;

        OnlineSession(Control host,WebView2 view,CoreWebView2 core) { this.host=host; this.view=view; this.core=core; }

        public static async Task<OnlineSession> Open(Control host,string profile,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            var view=new WebView2{Dock=DockStyle.Fill};
            host.Controls.Add(view);
            try {
                var envTask=CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions());
                await Pending.Wait(envTask,ct,15000);
                await Pending.Wait(view.EnsureCoreWebView2Async(await envTask),ct,15000);
                var core=view.CoreWebView2;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.DownloadStarting+=(s,e)=>e.Cancel=true;
                return new OnlineSession(host,view,core);
            } catch { try { host.Controls.Remove(view); } catch { } view.Dispose(); throw; }
        }

        public async Task<bool> Goto(string url,CancellationToken ct,int milliseconds=20000) {
            ct.ThrowIfCancellationRequested();
            var signal=new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler=(s,e)=>signal.TrySetResult(e.IsSuccess);
            core.NavigationCompleted+=handler;
            try {
                OnlineTrace.Nav(url);
                core.Navigate(url);
                var wait=Task.Delay(milliseconds,ct);
                if(await Task.WhenAny(signal.Task,wait)!=signal.Task) { ct.ThrowIfCancellationRequested(); throw new SiteProblem("学习通页面加载超时。","NETWORK_TIMEOUT"); }
                return await signal.Task;
            } finally { core.NavigationCompleted-=handler; }
        }

        public async Task<string> Eval(string script,CancellationToken ct) {
            var op=core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                Json.Pack(new { expression=script,returnByValue=true,awaitPromise=true,silent=true }));
            await Pending.Wait(op,ct,15000);
            var map=Json.Parse(await op);
            if(map.ContainsKey("exceptionDetails")) throw new SiteProblem("学习通页面返回异常。","ONLINE_FAILED");
            var res=Json.Get(map,"result") as Dictionary<string,object>;
            var value=res==null?null:Json.Get(res,"value");
            return value==null?"":Convert.ToString(value);
        }

        public Task<string> Html(CancellationToken ct) { return Eval("document.documentElement.outerHTML",ct); }

        // 验证页的判据：页面上真的有一个验证码输入框。
        // （antispider 的 404 页也在同一个 URL 上，不能用 URL 判。）
        public async Task<bool> IsCaptchaPage(CancellationToken ct) {
            try {
                string r=await Eval("(document.querySelector('input[name=\"ucode\"],#ucode,input[placeholder*=\"验证码\"]'))?'1':'0'",ct);
                return r=="1";
            } catch { return false; }
        }
        static void Trace(string msg) { OnlineTrace.Write(msg); }
        // 把验证页留在屏幕上，等用户把图片里的 4 位字符填完；验证码输入框消失就算完成。
        public async Task WaitHuman(CancellationToken ct,Action<string> say) {
            for(int i=0;i<400;i++) {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1500,ct);
                if(await IsCaptchaPage(ct)) continue;
                Trace("captcha cleared -> "+(core.Source??""));
                if(say!=null) say("验证完成，继续。");
                return;
            }
            throw new SiteProblem("等待验证超时，请重新点「读取我的课程」。","VERIFICATION");
        }
        // 走一个 URL：页面上有验证码输入框 → 留屏等用户填 → 填完重新访问这个 URL。
        public async Task GotoThroughVerify(string url,CancellationToken ct,Action<string> say) {
            for(int attempt=0;attempt<3;attempt++) {
                await Goto(url,ct);
                string landed=core.Source??"";
                bool captcha=await IsCaptchaPage(ct);
                string body="";
                try { body=await Eval("(document.body&&document.body.innerText||'').replace(/\\s+/g,' ').slice(0,60)",ct); } catch { }
                Trace("goto "+url+" -> "+landed+" captcha="+(captcha?"1":"0")+" body="+body);
                if(captcha) Trace("CAPTCHA "+OnlineTrace.Stats()+" url="+url+" landed="+landed+" body="+body);
                if(!captcha) return;
                if(say!=null) say("学习通要求完成一次验证：请在下面的页面输入图片里的 4 位字符，完成后会自动继续。");
                await WaitHuman(ct,say);
            }
            throw new SiteProblem("学习通页面未能打开，请稍后重试。","ONLINE_FAILED");
        }

        public void Dispose() {
            try { host.Controls.Remove(view); } catch { }
            try { view.Dispose(); } catch { }
        }
    }

    // 读取「我的课程」列表：在 mooc2-ans 页面上下文里 POST courselistdata。
    internal sealed class OnlineCourses : ICourseSource {
        readonly Control host;
        readonly string profile;
        readonly Action<string> say;
        public OnlineCourses(Control host,string profile,Action<string> say=null) { this.host=host; this.profile=profile; this.say=say; }

        const string CourseListScript=@"(async()=>{
            const body='courseType=1&courseFolderId=0&baseEducation=0&superstarClass=0&courseFolderSize=0';
            const r=await fetch('https://mooc2-ans.chaoxing.com/mooc2-ans/visit/courselistdata',{
                method:'POST',credentials:'include',
                headers:{'Content-Type':'application/x-www-form-urlencoded'},body});
            return await r.text();
        })()";

        public async Task<List<Course>> List(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            using(var s=await OnlineSession.Open(host,profile,token)) {
                OnlineTrace.Write("--- 读取我的课程 ---");
                await s.GotoThroughVerify("https://mooc2-ans.chaoxing.com/visit/interaction",token,say);
                string html=await s.Eval(CourseListScript,token);
                // 判据与页面路径一致：只认 【9010】 / processVerify / antispider（列表 HTML 里本身会出现无关的「9010」）。
                if(Catalog.Blocked(html)) {
                    OnlineTrace.Write("courselist BLOCKED "+OnlineTrace.Stats());
                    await s.GotoThroughVerify("https://mooc1.chaoxing.com/antispiderShowVerify.ac",token,say);
                    await s.GotoThroughVerify("https://mooc2-ans.chaoxing.com/visit/interaction",token,say);
                    html=await s.Eval(CourseListScript,token);
                }
                var list=Parse(html);
                if(list.Count==0) throw new SiteProblem("没有读到课程。请先在官方页面登录学习通，再点「读取我的课程」。","LOGIN");
                return list;
            }
        }

        static readonly Regex CourseIdRx=new Regex(@"class=""courseId""[^>]*value=""(\d+)""",RegexOptions.IgnoreCase);
        static readonly Regex ClazzIdRx=new Regex(@"class=""clazzId""[^>]*value=""(\d+)""",RegexOptions.IgnoreCase);
        static readonly Regex CpiRx=new Regex(@"class=""curPersonId""[^>]*value=""(\d+)""",RegexOptions.IgnoreCase);
        static readonly Regex NameRx=new Regex(@"class=""course-name[^""]*""[^>]*>([^<]+)<",RegexOptions.IgnoreCase);
        static readonly Regex TitleRx=new Regex(@"class=""course-name[^""]*""[^>]*title=""([^""]+)""",RegexOptions.IgnoreCase);

        static List<Course> Parse(string html) {
            var list=new List<Course>();
            if(String.IsNullOrEmpty(html)) return list;
            var parts=html.Split(new[]{"class=\"course clearfix"},StringSplitOptions.RemoveEmptyEntries);
            for(int i=1;i<parts.Length;i++) {
                var chunk=parts[i];
                var m1=CourseIdRx.Match(chunk);
                var m2=ClazzIdRx.Match(chunk);
                if(!m1.Success || !m2.Success) continue;
                var m3=CpiRx.Match(chunk);
                var m4=NameRx.Match(chunk);
                string name=m4.Success?WebUtility.HtmlDecode(m4.Groups[1].Value).Trim():TitleRx.Match(chunk).Success?WebUtility.HtmlDecode(TitleRx.Match(chunk).Groups[1].Value).Trim():m1.Groups[1].Value;
                var course=new Course("online:"+m1.Groups[1].Value+":"+m2.Groups[1].Value,name,"学习通  ·  已登录",null);
                course.Online=true;
                course.CourseId=m1.Groups[1].Value;
                course.ClazzId=m2.Groups[1].Value;
                course.Cpi=m3.Success?m3.Groups[1].Value:"";
                list.Add(course);
            }
            return list;
        }
    }
}

