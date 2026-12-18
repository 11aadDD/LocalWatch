using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalWatch.Site {
    internal sealed partial class SiteWindow : Form {
        readonly Log log;
        readonly string folder;
        readonly ControlGate gate;
        readonly bool registered;
        WebView2 browser;
        IPlayer player;
        // 测试接缝：为空时走真实 WebView2/SiteBrowser；Preview 注入测试桩，不碰 WebView2 生命周期。
        internal Func<IPlayer> PlayerFactory=null;
        Options options;
        string input;
        CancellationTokenSource cancel;
        List<Card> plan;
        bool closing;
        bool Stopping {get{return Busy && cancel.IsCancellationRequested;}}
        public bool Busy { get {return cancel!=null;} }

        public SiteWindow(string parentFolder,Log logger,bool hotkey=true) {
            log=logger;
            folder=Path.Combine(parentFolder,"site");
            Directory.CreateDirectory(folder);
            try {
                // 只有真正的工作区 %LOCALAPPDATA%\LocalWatch 才写诊断日志；
                // 注意 Path.GetTempPath() 也在 %LOCALAPPDATA%\Temp 下面，不能只判断前缀。
                string appData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string real=Path.Combine(appData,"LocalWatch").TrimEnd(Path.DirectorySeparatorChar);
                string p=parentFolder.TrimEnd(Path.DirectorySeparatorChar);
                OnlineTrace.Enabled=!String.IsNullOrEmpty(appData) &&
                    (String.Equals(p,real,StringComparison.OrdinalIgnoreCase) ||
                     p.StartsWith(real+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
            } catch { }
            input=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"site-files");
            space=new CourseSpace(folder);
            if(Directory.Exists(space.Browser))Identity=IdentityState.Unconfirmed;
            if(Identity==IdentityState.Unconfirmed && ConfirmedRecently()) { Identity=IdentityState.UserConfirmed; allowPersonal=true; }
            LoginTrace("窗口启动: profileExists="+Directory.Exists(space.Browser)+" identity="+Identity);
            registered=hotkey;
            gate=new ControlGate(Alarm);
            BuildUi();RefreshControls();
            Note("工作区就绪，可读取在线课程或载入本地课程。");
            if(!registered) last="热键被占用";
            if(!registered) Alarm("急停热键已被占用，请解除占用后重新启动。");
        }
        void Choose() {
            using(var dlg=new FolderBrowserDialog {Description="选择包含 studentcourse.html 与 cards 分页文件的目录",ShowNewFolderButton=false}) {
                if(dlg.ShowDialog(this)!=DialogResult.OK) return;
                string dir=dlg.SelectedPath;
                if(dir.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(dir)).DriveType==DriveType.Network) {
                    Alarm("请选择本地目录"); return;
                }
                selected=null;input=dir;
                InvalidatePlan("清单目录已更新");Go(2);
                detail.Text="本地清单目录 · "+input;
                RefreshControls();
            }
        }
        void Import() {
            using(var dlg=new OpenFileDialog{Filter="站点配置 (*.json)|*.json",RestoreDirectory=true}) {
                if(dlg.ShowDialog(this)!=DialogResult.OK) return;
                try {
                    ReadConfig(dlg.FileName,null);Go(2);
                } catch(Exception e) { Error(e); }
            }
        }
        void Note(string text) {
            foreach(var box in new[]{notes,allLogs}){
                if(box.Items.Count>=300)box.Items.RemoveAt(299);
                box.Items.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"     "+text);box.TopIndex=0;
            }
            log.Write("站点 · "+text);
        }
        void Alarm(string text){
            warning=true;detail.Text=text;Note(text);log.Alert(text);RefreshControls();
            if(cli && IsPaused && !gate.Risk && gate.PauseCode!="USER_PAUSE" && !Stopping){
                interruption=gate.PauseCode;cancel.Cancel();
            } else if(!cli && (gate.Risk || (IsPaused && !Visible)))Reveal();
        }
        void Error(Exception ex){
            string msg=ex is SiteProblem?ex.Message:
                ErrorCode(ex,"")=="NETWORK"?"网络异常，请检查连接后重试。":"操作失败 · "+ex.GetBaseException().GetType().Name+"。请检查配置、清单、运行库或目录权限。";
            last="需要检查";Alarm(msg);
            if(!cli && selected==null && Visible&&!closing)MessageBox.Show(this,msg,"LocalWatch · 操作未完成",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        CancellationToken Begin(){
            interruption=null;warning=false;last="已停止";
            cancel=new CancellationTokenSource();
            gate.Resume(); RefreshControls();
            return cancel.Token;
        }
        void Finish() {
            cancel.Cancel();cancel.Dispose(); cancel=null; gate.Resume();
            RefreshControls();
            if(closing) Close();
        }
        void Toggle() {
            if(!Busy || Stopping || gate.Risk) return;
            if(gate.Paused) {
                warning=false;gate.Resume(); detail.Text="继续监测"; RefreshControls();
            } else gate.Pause("已暂停推进，页面播放由用户控制");
        }
        public void Stop() {
            if(Busy && !Stopping) { detail.Text="停止中";cancel.Cancel();if(!IsDisposed)RefreshControls(); }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(!closing && e.CloseReason==CloseReason.UserClosing) {ToTray(); e.Cancel=true;return;}
            Stop(); base.OnFormClosing(e);
        }
        async Task<string> WaitForVerification(CancellationToken token) {
            if(PlayerFactory==null && !cli) try {
                string src="";
                var wv=browser;
                if(wv!=null && wv.CoreWebView2!=null) src=wv.CoreWebView2.Source??"";
                OnlineTrace.Write("VERIFICATION freeze url="+src+" "+OnlineTrace.Stats());
            } catch { }
            plan=null;last="等待验证";
            gate.Pause("风控 · 自动操作已冻结。请在官方界面自行验证，处理后停止并重新读取清单。",true);
            summary.Text="需要人工验证 · 已保留本地进度";
            log.Trace(new {time=DateTimeOffset.Now.ToString("o"),trigger="site",state="VERIFICATION",advance=false});
            if(cli)return "VERIFICATION";
            var wait=Task.Delay(TimeSpan.FromMinutes(options.verificationMinutes),token);
            Reveal();Go(browser==null?0:1);mini.Text="已冻结任务，请在官方界面人工处理。";
            using(var notice=new Form {
                Text="LocalWatch · 需要人工处理",FormBorderStyle=FormBorderStyle.FixedDialog,
                StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,
                ShowInTaskbar=false,BackColor=Color.White,Font=Font,ClientSize=new Size(480,195),
                AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi
            }) {
                L(notice,"检测到 9010、访问验证或请求限制",20,14,440,38,12,true,PaintKit.Amber);
                L(notice,"推进已冻结，本地进度已保留。请在官方界面自行处理，然后停止本轮并重新读取清单。等待超过 "+options.verificationMinutes+" 分钟将自动结束本轮。",20,54,440,77,10);
                B(notice,"停止本轮","",195,140,125,Stop,4);
                B(notice,"知道了","",330,140,125,notice.Close,1);
                notice.Show(this);
                await wait;
            }
            last="验证超时";
            Alarm("验证等待超时，已退出本轮。");
            log.Trace(new {time=DateTimeOffset.Now.ToString("o"),trigger="site",state="VERIFICATION_TIMEOUT",advance=false});
            return "VERIFICATION_TIMEOUT";
        }
        async void LoadPlan() {
            if(Busy) return;
            if(!cli)report=new RunReport(folder);
            plan=null;options=null;prepared=false;Outcome=null;Counts=new CourseCounts();ResetView();
            reading=true;
            if(!cli){waitTitle.Text="正在查看课程内容…";Go(11);}else Go(0);
            var token=Begin();
            if(!cli)cancel.CancelAfter(TimeSpan.FromMinutes(2));
            string result=null,reason="CATALOG_ERROR";
            try {
                if(selected!=null) {
                    FileCourses.Local(selected.Online?input:selected.Path);
                    options=Options.Parse(Options.Example());
                    options.source="files";
                                        if(!String.IsNullOrEmpty(onlineEnc)) options.enc=onlineEnc;
                    options.Validate();
                } else options=Options.Parse(config.Text);
                if(options.source=="public") {
                    if(!cli && MessageBox.Show(this,"将从 "+options.baseHost+" 读取公开清单，是否继续？","公开清单",MessageBoxButtons.OKCancel)!=DialogResult.OK)
                        throw new OperationCanceledException();
                }
                summary.Text=options.source=="files"?"正在读取本地清单":"正在读取公开清单 · "+options.baseHost;
                using(var src=new CatalogSource(options,input)) {
                    bool blocked=false;
                    try {
                        if(selected!=null) {
                            var validated=options;var counts=Counts;
                            var updates=new Progress<string>(text=>{if(!token.IsCancellationRequested && !IsDisposed)Note(text);});
                            var building=Task.Run(()=>Catalog.Plan(validated, (id,n)=>src.Read(id,n,token),
                                ((IProgress<string>)updates).Report,token,counts),token);
                            await Pending.Wait(building,token,120000);
                            plan=await building;
                        } else plan=await Catalog.Plan(options,async (id,n)=>{
                            await gate.Wait(token);
                            detail.Text=id==null?"章节列表":"章节 "+id+"   ·   分页 "+n;
                            return await src.Read(id,n,token);
                        },Note,token,Counts);
                    } catch(Verification) { blocked=true; }
                    if(blocked) {
                        reason=await WaitForVerification(token);
                        result="NEEDS_ATTENTION";return;
                    }
                }
                await gate.Wait(token);
                report.Total=plan.Count;
                options.Validate();Populate();
                if(plan.Count==0 && (cli||selected==null)){result="NO_TASKS";reason="EMPTY_QUEUE";}
                else if(cli && !registered){result="FAILED";reason="HOTKEY_UNAVAILABLE";}
            } catch(TaskCanceledException) {
                plan=null;
                if(token.IsCancellationRequested)result=CancelResult(out reason);
                else {result="FAILED";reason="NETWORK_TIMEOUT";Alarm("清单请求超时。");}
            } catch(OperationCanceledException) {
                plan=null;
                result=CancelResult(out reason);
            } catch(Exception e) {
                plan=null;summary.Text="未能读取清单";Error(e);
                reason=ErrorCode(e,"CATALOG_ERROR");result=OutcomeFor(reason);
            } finally {
                if(result!=null)FinalizeRun(result,reason,null);
                else {
                    reading=false;Finish();
                    if(cli && !closing)StartRun();
                    else {report=null;if(!closing){ShowReview();RefreshControls();}}
                }
            }
        }
        static bool loaderSet;
        internal static bool RuntimeReady() {
            try {
                if(!loaderSet) {
                    CoreWebView2Environment.SetLoaderDllFolderPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime",IntPtr.Size==8?"x64":"x86"));
                    loaderSet=true;
                }
                return !String.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString(null));
            } catch(Exception) {return false;}
        }
        const string RuntimeHelp="未检测到可用的 WebView2 Runtime。请检查安装文件和运行库，安装后重新点击开始任务。本地课程仍可读取。";
        void ShowRuntimeHelp() {
            if(MessageBox.Show(this,RuntimeHelp+"\n\n打开官方运行库下载页面？","LocalWatch · 播放组件",MessageBoxButtons.YesNo,MessageBoxIcon.Information)==DialogResult.Yes) {
                try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/"){UseShellExecute=true});}
                catch(Exception) {Alarm("请通过快速入门中的官方链接获取 WebView2 Runtime。");}
            }
        }
        internal static async Task<SiteBrowser> Initialize(WebView2 control,string root,CancellationToken ct,ControlGate runGate=null) {
            ct.ThrowIfCancellationRequested();
            if(!RuntimeReady())throw new SiteProblem(RuntimeHelp,"RUNTIME_UNAVAILABLE");
            var envOptions=new CoreWebView2EnvironmentOptions();
            envOptions.AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required";
            var setup=CoreWebView2Environment.CreateAsync(null,root,envOptions);
            await Pending.Wait(setup,ct,30000);
            var env=await setup;
            if(runGate!=null)await runGate.Wait(ct);
            var opts=env.CreateCoreWebView2ControllerOptions();
            opts.IsInPrivateModeEnabled=false;
            await Pending.Wait(control.EnsureCoreWebView2Async(env,opts),ct,30000);
            var core=control.CoreWebView2;
            core.Settings.IsPasswordAutosaveEnabled=false;
            core.Settings.IsGeneralAutofillEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.DownloadStarting+=(s,e)=>e.Cancel=true;
            var result=new SiteBrowser(core,runGate);
            await result.Start(ct);
            return result;
        }
        // 测试接缝：PlayerFactory 为空时走生产路径（真实 WebView2 + SiteBrowser）；
        // 注入时跳过 WebView2 与 RuntimeReady 检查，改用测试播放器。
        async Task<IPlayer> OpenPlayerAsync(CancellationToken token) {
            if(PlayerFactory!=null) {
                var injected=PlayerFactory();
                if(injected==null)throw new SiteProblem("测试播放器未创建。","PLAYER_FACTORY");
                await gate.Wait(token);
                return injected;
            }
            if(!RuntimeReady())throw new SiteProblem(RuntimeHelp,"RUNTIME_UNAVAILABLE");
            browser=new WebView2 {Dock=DockStyle.Fill};
            dock.Controls.Add(browser);browser.BringToFront();
            summary.Text="正在准备独立浏览窗口";
            var created=await Initialize(browser,space.Browser,token,gate);
            await gate.Wait(token);
            return created;
        }
        bool cli,offscreen;
        RunReport report;
        string interruption;
        void ReleaseBrowser(){
            player=null;
            if(browser==null)return;
            var old=browser;browser=null;
            try {old.Dispose();}
            catch(Exception ex){log.Alert("播放窗口释放失败 · "+ex.GetType().Name);}
        }
        Point savedLoc;
        // 命令行模式：运行期间把窗口移出屏幕（不最小化——最小化会让页面 visibilityState 变 hidden 而暂停播放）。
        void HideOffscreen() {
            if(offscreen) return;
            offscreen=true; savedLoc=Location;
            ShowInTaskbar=false;
            Location=new Point(-32000,-32000);
        }
        void RestoreWindow() {
            if(!offscreen) return;
            offscreen=false;ShowInTaskbar=true;
            var area=Screen.FromPoint(savedLoc).WorkingArea;
            Location=new Point(Math.Max(area.Left,Math.Min(savedLoc.X,area.Right-Width)),
                               Math.Max(area.Top,Math.Min(savedLoc.Y,area.Bottom-Height)));
        }
        static string StatusText(string result) {
            switch(result) {
                case "SUCCESS": return "全部完成";
                case "PARTIAL_SUCCESS": return "部分成功";
                case "FAILED": return "失败";
                case "STOPPED": return "已停止";
                case "NEEDS_ATTENTION": return "需人工处理";
                case "NO_TASKS": return "无可处理任务";
                default: return "需要检查";
            }
        }
        string CancelResult(out string reason){
            if(interruption!=null){reason=interruption;return "NEEDS_ATTENTION";}
            if(Busy && !Stopping && !reading){reason="OPERATION_INTERRUPTED";return "FAILED";}
            reason="USER_STOP";return "STOPPED";
        }
        static string ErrorCode(Exception error,string fallback) {
            var problem=error as SiteProblem;
            if(problem!=null)return problem.Code;
            if(error is System.Net.Http.HttpRequestException || error is System.Net.WebException)return "NETWORK";
            return fallback;
        }
        static string OutcomeFor(string reason) {
            switch(reason) {
                case "ENC":case "LOGIN":case "PAGE_CHANGED":case "FIELD_UNREADABLE":case "FRAME_UNAVAILABLE":
                case "RUNTIME_UNAVAILABLE":return "NEEDS_ATTENTION";
                default:return "FAILED";
            }
        }
        void FinalizeRun(string result,string reason,Journal history){
            if(report==null || report.Done)return;
            if(history!=null) {
                try {history.Summary(result);}
                catch(Exception ex){Alarm("运行记录写入失败 · "+ex.GetType().Name);result="FAILED";reason="JOURNAL_WRITE_ERROR";}
            }
            int code=report.Complete(result,reason,Alarm,options,history);
            if(cli)Environment.ExitCode=code;
            last=StatusText(report.Result);
            warning=code!=0 && code!=3;
            summary.Text=(reading?"读取清单":"视频任务")+"  ·  "+last;
            if(warning && history!=null)
                detail.Text="本地完成 "+history.Completed+"   已跳过 "+history.Skipped+"   失败 "+history.Failed+"   ·   "+detail.Text;
            if(!warning)detail.Text=reading?(result=="NO_TASKS"?"没有符合条件的视频任务。":"读取已取消"):
                history==null?"已停止":"本地完成 "+history.Completed+"   已跳过 "+history.Skipped+"   失败 "+history.Failed;
            Note(summary.Text+" · "+report.Reason);log.Alert(summary.Text+" · "+detail.Text);
            bool wasReading=reading;
            reading=false;
            if(!wasReading && !arranging) {
                try {space.End(report.Id);}catch(Exception){log.Alert("未能清除本次运行标记。");}
            }
            if(!closing){RestoreWindow();if(!cli)ShowOutcome(history,wasReading);else Go(0);}
            if(Busy)Finish();else RefreshControls();
            if(cli && !closing)ExitRequested();
        }
        async void StartRun() {
            if(Busy)return;
            if(!cli && (!prepared || CurrentPage!=7))return;
            if(!cli)report=new RunReport(folder);
            report.Total=plan==null?0:plan.Count;
            if(plan==null || plan.Count==0){FinalizeRun("NO_TASKS","EMPTY_QUEUE",null);return;}
            if(!run.Enabled){FinalizeRun("FAILED","HOTKEY_UNAVAILABLE",null);return;}
            processed=0;activeIndex=-1;previousState=null;total.Value=video.Value=0;count.Text="0 / "+plan.Count;
            foreach(ListViewItem item in queue.Items){item.SubItems[4].Text="待处理";item.ForeColor=PaintKit.Ink;}
            var token=Begin();
            if(PlayerFactory==null) OnlineTrace.Write("--- StartRun plan="+(plan==null?0:plan.Count)+" ---");
            Journal history=null;
            string result="FAILED",reason="RUN_ERROR";
            try {
                if(cli)HideOffscreen();else Go(0);
                space.Start(report.Id,selected);noticeDismissed=false;prepared=false;
                history=new Journal(space.ClassFolder(options),options.courseId);
                ReleaseBrowser();
                player=await OpenPlayerAsync(token);
                ApplyMute();ApplyRateChoice();RefreshControls();
                detail.Text="本地完成只表示观察到片尾。若页面未自动播放，请自行操作。";
                Go(1);
                var engine=new Runner(options,player,history,gate,t=>{},Alarm);
                engine.Update+=Progress;
                bool blocked=false;
                try { result=await engine.Run(plan,token); }
                catch(Verification) { blocked=true; }
                if(blocked) {
                    reason=await WaitForVerification(token);result="NEEDS_ATTENTION";
                } else reason=engine.StopReason??(result=="NO_TASKS"?"ALL_SKIPPED":history.Failed>0?"ITEM_FAILURES":"QUEUE_COMPLETE");
            } catch(OperationCanceledException) { result=CancelResult(out reason); }
            catch(Exception ex) {
                reason=ErrorCode(ex,"RUN_ERROR");result=OutcomeFor(reason);
                if(!cli && reason=="RUNTIME_UNAVAILABLE"){Reveal();ShowRuntimeHelp();}
                else Error(ex);
            }
            finally {
                if(token.IsCancellationRequested || player==null)ReleaseBrowser();
                FinalizeRun(result,reason,history);
            }
        }
    }
}

