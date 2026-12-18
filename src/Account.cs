using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalWatch.Site {
    internal sealed partial class SiteWindow {
        // Official sign-in is interactive. This view never attaches an inspector or reads page data.
        const string SignInUrl="https://passport2.chaoxing.com/login";
        TaskCompletionSource<bool> confirmation;
        bool loginPageLoaded;
        internal static bool TrustedLoginPage(string value) {
            Uri url;
            if(!Uri.TryCreate(value,UriKind.Absolute,out url)) return false;
            // 学习通扫码登录成功后会跳 http://i.mooc.chaoxing.com/（明文 http）——只按主机判可信，
            // 协议 http/https 都放行（早先只认 https 会把登录成功后的跳转取消掉，confirm 按钮随即变灰）。
            if(url.Scheme!="https" && url.Scheme!="http") return false;
            if(!url.IsDefaultPort || !String.IsNullOrEmpty(url.UserInfo)) return false;
            return url.Host=="chaoxing.com" || url.Host.EndsWith(".chaoxing.com",StringComparison.OrdinalIgnoreCase);
        }
        // 「本人已确认登录」的持久记录：写在工作区当前目录（换空间/退出登录会旋转工作区，自然失效），12 小时有效。
        // 和 PersistLoginCookies 的 12 小时对齐——不再每次重启都要重新点一遍登录。
        internal bool ConfirmedRecently() {
            try {
                if(!File.Exists(space.ConfirmFile)) return false;
                var obj=Json.Parse(File.ReadAllText(space.ConfirmFile));
                DateTimeOffset at;
                if(!DateTimeOffset.TryParse(Json.Str(obj,"at"),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out at)) return false;
                var age=DateTimeOffset.Now-at;
                return age>=TimeSpan.FromMinutes(-5) && age<=TimeSpan.FromHours(12);
            } catch { return false; }
        }
        void RememberConfirmed() {
            try { Json.Save(space.ConfirmFile,new {at=DateTimeOffset.Now.ToString("o")}); } catch { }
        }
        void ForgetConfirmed() {
            try { if(File.Exists(space.ConfirmFile)) File.Delete(space.ConfirmFile); } catch { }
        }
        // 点「我已在官网登录」后的轻量核实：页面已离开 passport2 登录页（扫码成功会跳到 i.mooc…）→ 通过；
        // 还停在登录页 → 在登录窗口里访问一次 interaction 看落点，还是登录页就当未登录（继续等确认，不改 Identity）。
        static bool IsPassportLogin(string src) {
            return src!=null && src.IndexOf("passport2.chaoxing.com",StringComparison.OrdinalIgnoreCase)>=0;
        }
        async Task<bool> VerifyLoginState(CoreWebView2 core,CancellationToken token) {
            try {
                string src=core.Source??"";
                if(!IsPassportLogin(src)) return true;
                LoginTrace("确认校验: 仍在登录页，试 interaction 判断登录态");
                var done=new TaskCompletionSource<bool>();
                EventHandler<CoreWebView2NavigationCompletedEventArgs> h=(s,e)=>done.TrySetResult(e.IsSuccess);
                core.NavigationCompleted+=h;
                try {
                    core.Navigate("https://mooc2-ans.chaoxing.com/visit/interaction");
                    await Pending.Wait(done.Task,token,20000);
                } finally { core.NavigationCompleted-=h; }
                string landed=core.Source??"";
                string body="";
                try { body=await core.ExecuteScriptAsync("(document.body?document.body.innerText:'').slice(0,300)"); } catch { }
                body=body??"";
                bool loginPage=IsPassportLogin(landed) || body.IndexOf("用户登录")>=0 || body.IndexOf("扫码登录")>=0;
                LoginTrace("确认校验: landing="+landed+" loginPage="+loginPage);
                return !loginPage;
            } catch(Exception ex) {
                LoginTrace("确认校验异常 "+ex.GetType().Name+": "+ex.Message);
                return false;
            }
        }
        // 登录诊断：WebView2 的每次顶层导航 / 新窗口请求 / 确认点击 / 异常都写进 login-trace.log。
        internal static string LoginLogPath {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalWatch","login-trace.log"); }
        }
        internal static void LoginTrace(string msg) {
            if(!OnlineTrace.Enabled) return;   // 临时目录里的测试/夹具不写用户日志
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(LoginLogPath));
                File.AppendAllText(LoginLogPath,DateTime.Now.ToString("HH:mm:ss.fff")+"  "+msg+Environment.NewLine,new System.Text.UTF8Encoding(false));
            } catch { }
        }
        async Task<WebView2> OpenProfile(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(!RuntimeReady())throw new SiteProblem(RuntimeHelp,"RUNTIME_UNAVAILABLE");
            var view=new WebView2{Dock=DockStyle.Fill};
            loginHost.Controls.Add(view);
            try {
                var env=CoreWebView2Environment.CreateAsync(null,space.Browser,new CoreWebView2EnvironmentOptions());
                await Pending.Wait(env,token,15000);
                await Pending.Wait(view.EnsureCoreWebView2Async(await env),token,15000);
                var core=view.CoreWebView2;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.NewWindowRequested+=(s,e)=>{
                    LoginTrace("NewWindowRequested uri="+(e.Uri??"")+" userInitiated="+e.IsUserInitiated);
                    e.Handled=true;
                    // 扫码确认等流程可能把页面开进新窗口：可信学习通地址就改在当前窗口打开（Cookie 仍在同一 WebView）。
                    if(!String.IsNullOrWhiteSpace(e.Uri) && TrustedLoginPage(e.Uri)) {
                        LoginTrace("NewWindow -> 同窗导航 "+e.Uri);
                        core.Navigate(e.Uri);
                    } else LoginTrace("NewWindow -> 丢弃 uri="+(e.Uri??""));
                };
                core.FrameNavigationStarting+=(s,e)=>{
                    if(!TrustedLoginPage(e.Uri)) LoginTrace("FrameNav 非学习通域 uri="+e.Uri);
                };
                core.DownloadStarting+=(s,e)=>e.Cancel=true;
                return view;
            } catch {view.Dispose();throw;}
        }
        // 登录页按大屏排版，登录窗口只有 870 宽 → 页面被切掉（「用户登录」等文字只露一半、底部出横向滚动条）。
        // 载入完成量一次页面尺寸，按比例缩到刚好放进窗口。
        async void FitLoginView(WebView2 view,CoreWebView2 core) {
            try {
                string raw=await core.ExecuteScriptAsync("(function(){var d=document.documentElement;return [d.scrollWidth,d.scrollHeight,window.innerWidth,window.innerHeight].join(',')})()");
                var parts=(raw??"").Trim('"').Split(',');
                if(parts.Length!=4) return;
                double sw,sh,iw,ih;
                var inv=System.Globalization.CultureInfo.InvariantCulture;
                if(!double.TryParse(parts[0],System.Globalization.NumberStyles.Float,inv,out sw) ||
                   !double.TryParse(parts[1],System.Globalization.NumberStyles.Float,inv,out sh) ||
                   !double.TryParse(parts[2],System.Globalization.NumberStyles.Float,inv,out iw) ||
                   !double.TryParse(parts[3],System.Globalization.NumberStyles.Float,inv,out ih)) return;
                if(iw<=0 || ih<=0) return;
                double z=1.0;
                if(sw>iw) z=Math.Min(z,iw/sw);
                if(sh>ih) z=Math.Min(z,ih/sh);
                if(z<0.995) {
                    z=Math.Max(0.4,z*0.98);
                    view.ZoomFactor=z;
                    LoginTrace("登录页缩放 ZoomFactor="+z.ToString("0.00",inv)+" sw="+sw+" sh="+sh+" iw="+iw+" ih="+ih);
                } else if(view.ZoomFactor!=1.0) view.ZoomFactor=1.0;
                await core.ExecuteScriptAsync("window.scrollTo(0,0)");
            } catch { }
        }
        // 扫码登录的登录票据在 WebView2 里可能是「会话 cookie」：登录窗口一关、浏览器进程退出就没了，
        // 后面另开的阅读窗口（OnlineSession）又成未登录。这里把登录后的会话 cookie 复制成 12 小时有效的持久 cookie。
        async Task PersistLoginCookies(CoreWebView2 core) {
            try {
                var cm=core.CookieManager;
                string[] uris={"https://chaoxing.com/","https://passport2.chaoxing.com/","https://i.mooc.chaoxing.com/","https://mooc2-ans.chaoxing.com/","https://mooc1.chaoxing.com/"};
                var seen=new System.Collections.Generic.HashSet<string>();
                var all=new System.Collections.Generic.List<CoreWebView2Cookie>();
                foreach(var u in uris) {
                    var part=await cm.GetCookiesAsync(u);
                    if(part==null) continue;
                    foreach(var c in part) if(seen.Add(c.Domain+"|"+c.Name+"|"+c.Path)) all.Add(c);
                }
                var sb=new System.Text.StringBuilder();
                int session=0,fixedCount=0;
                foreach(var c in all) {
                    sb.Append(c.Name);
                    if(c.IsSession) { sb.Append("(会话)"); session++; }
                    sb.Append("  ");
                }
                LoginTrace("登录后 cookie 数="+all.Count+" 会话级="+session+" 名单="+sb.ToString());
                foreach(var c in all) {
                    if(!c.IsSession) continue;
                    try {
                        var copy=cm.CopyCookie(c);
                        copy.Expires=DateTime.Now.AddHours(12);
                        cm.AddOrUpdateCookie(copy);
                        fixedCount++;
                    } catch(Exception ex) { LoginTrace("cookie 持久化失败 "+c.Name+" "+ex.GetType().Name); }
                }
                LoginTrace("会话 cookie 已持久化 ="+fixedCount);
            } catch(Exception ex) { LoginTrace("cookie 检查失败 "+ex.GetType().Name+": "+ex.Message); }
        }
        void CancelLogin(){
            // 「登录学习通」页在「读取我的课程 / 读取课程内容」期间也露着同一个「取消」按钮，
            // 但这两段走的是 Begin() 不是 Arrange()（arranging=false）→ 旧判据只认 arranging，点了没反应。Busy 就停。
            if(Busy || arranging) Stop();
        }
        void ConfirmLogin(){
            LoginTrace("ConfirmLogin 点击: loginPageLoaded="+loginPageLoaded+" confirmation="+(confirmation!=null)+" stopping="+Stopping);
            if(loginPageLoaded && confirmation!=null && !Stopping)confirmation.TrySetResult(true);
        }
        async void Login() {
            if(Busy)return;
            if(Identity==IdentityState.UserConfirmed){AskClear(false,true);return;}
            if(!RuntimeReady()){ShowRuntimeHelp();return;}
            prepared=false;plan=null;selected=null;Outcome=null;Counts=null;ResetView();
            var token=Arrange("正在打开官方登录窗口…",150000);
            Identity=IdentityState.Checking;AccountText();
            hint="";loginPageLoaded=false;confirmLogin.Enabled=false;
            confirmation=new TaskCompletionSource<bool>();
            loginHint.Text="正在打开官方页面…";
            Go(9);
            LoginTrace("Login start identity="+Identity+" page="+CurrentPage);
            try {
                using(var view=await OpenProfile(token)){
                    var core=view.CoreWebView2;
                    var loaded=new TaskCompletionSource<bool>();
                    core.NavigationStarting+=(s,e)=>{
                        LoginTrace("NavStart uri="+e.Uri+" isRedirect="+e.IsRedirected+" userInitiated="+e.IsUserInitiated);
                        if(token.IsCancellationRequested || !TrustedLoginPage(e.Uri)){
                            LoginTrace("NavStart CANCELED uri="+e.Uri+" trusted="+TrustedLoginPage(e.Uri)+" tokenCanceled="+token.IsCancellationRequested);
                            e.Cancel=true;loaded.TrySetResult(false);return;
                        }
                        loginPageLoaded=false;confirmLogin.Enabled=false;
                        loginHint.Text="正在打开 "+new Uri(e.Uri).Host+"。请核对主机后自行登录。";
                    };
                    core.NavigationCompleted+=(s,e)=>{
                        LoginTrace("NavDone success="+e.IsSuccess+" webError="+e.WebErrorStatus+" source="+(core.Source??""));
                        if(token.IsCancellationRequested || confirmation==null)return;
                        loginPageLoaded=e.IsSuccess && TrustedLoginPage(core.Source);
                        confirmLogin.Enabled=loginPageLoaded;
                        loginHint.Text=loginPageLoaded?new Uri(core.Source).Host+"  ·  请自行登录后确认。\n本机无法核实身份。切换账号请先退出本机登录。":"登录页不可用，请返回后重试。";
                        loaded.TrySetResult(loginPageLoaded);
                        if(loginPageLoaded && (core.Source??"").IndexOf("passport2.chaoxing.com",StringComparison.OrdinalIgnoreCase)>=0)
                            FitLoginView(view,core);
                    };
                    core.Navigate(SignInUrl);
                    LoginTrace("Navigate "+SignInUrl);
                    await Pending.Wait(loaded.Task,token,20000);
                    LoginTrace("首次加载结果="+loaded.Task.Result+" source="+(core.Source??""));
                    if(!await loaded.Task)throw new SiteProblem("未能打开官方页面。");
                    Identity=IdentityState.Unconfirmed;AccountText();
                    while(true) {
                        await Pending.Wait(confirmation.Task,token,120000);
                        LoginTrace("收到确认 source="+(core.Source??""));
                        await Task.Yield();token.ThrowIfCancellationRequested();
                        bool logged=await VerifyLoginState(core,token);
                        LoginTrace("确认校验 loggedIn="+logged+" source="+(core.Source??""));
                        if(logged) break;
                        loginHint.Text="尚未检测到登录状态，请完成账号密码或扫码登录后再确认。";
                        confirmation=new TaskCompletionSource<bool>();
                        confirmLogin.Enabled=true;
                    }
                    Identity=IdentityState.UserConfirmed;
                    allowPersonal=true;
                    LoginTrace("Identity=UserConfirmed");
                    RememberConfirmed();
                    await PersistLoginCookies(core);
                }
                hint="";UpdateHome();
                LoginTrace("确认后 home="+HomeState+" identity="+Identity);
                if(HomeState==HomeMode.Choose) {DrawCourses();Go(6);}else Go(5);
            } catch(OperationCanceledException) {
                Identity=IdentityState.Unconfirmed;hint="已取消登录或等待超时。可以重新登录。";Go(5);
                LoginTrace("Login 取消/超时 identity="+Identity);
            } catch(Exception ex) {
                Identity=IdentityState.Unconfirmed;hint="暂时无法确认登录。请检查网络和登录页面后重试。";Go(5);
                LoginTrace("Login FAILED "+ex.GetType().Name+": "+ex.Message);
            } finally {confirmation=null;loginPageLoaded=false;CompleteArrangement();LoginTrace("Login end identity="+Identity);}
        }
        async void AskClear(bool clear,bool again=false){
            if(Busy)return;
            string label=again?"切换账号":clear?"清除浏览数据":"退出本机登录";
            if(MessageBox.Show(this,"将清除当前使用空间的浏览数据及登录状态，重置最近课程和跳过记录。已保存的报告和原始课程文件保留。\n\n此操作只影响本机，确认继续？",
                label,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            await ClearAccount(again);
        }
        internal async Task ClearAccount(bool again){
            if(Busy)return;
            bool cleared=false;
            Identity=IdentityState.Unconfirmed;allowPersonal=false;AccountText();
            var token=Arrange("正在清除本机浏览数据…",30000);
            try {
                if(browser!=null && browser.CoreWebView2!=null) {
                    try {await Pending.Wait(browser.CoreWebView2.Profile.ClearBrowsingDataAsync(),token,20000);}
                    finally {ReleaseBrowser();}
                } else if(Directory.Exists(space.Browser)){
                    ReleaseBrowser();
                    using(var view=await OpenProfile(token)){
                        await Pending.Wait(view.CoreWebView2.Profile.ClearBrowsingDataAsync(),token,20000);
                    }
                }
                token.ThrowIfCancellationRequested();
                ForgetProfile();cleared=true;
                hint="已退出本机登录。再次使用时，请在官方页面确认账号。";
            } catch(OperationCanceledException) {hint="清理已中止，部分数据可能已清除。请重新检查登录状态。";}
            catch(Exception){hint="清理未完成，部分数据可能已清除。请检查播放组件和目录权限后重试。";}
            finally {Go(5);CompleteArrangement();}
            if(again && cleared && !closing && !IsDisposed)Login();
        }
        void ForgetProfile(){
            space.ResetCurrent();
            Identity=IdentityState.SignedOut;allowPersonal=false;noticeDismissed=false;
            selected=recent=null;prepared=false;Outcome=null;options=null;plan=null;report=null;
            Counts=null;library.Clear();DrawCourses();
            loading=true;config.Text=Options.Example();loading=false;
            input=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"site-files");
            reviewItems.Items.Clear();reviewName.Text=reviewDetail.Text=resultName.Text=resultNote.Text="";
            ResetView();notes.Items.Clear();allLogs.Items.Clear();
            summary.Text="还没有正在运行的课程";detail.Text="请先选择一门课程。";
            last="等待选择";warning=false;RefreshControls();UpdateHome();
        }
    }
}
