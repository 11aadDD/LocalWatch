using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalWatch.Site {
    internal sealed partial class SiteWindow {
        bool loading,reading,warning;
        string last="等待导入";
        public event Action ExitRequested=delegate{};
        public bool IsPaused {get{return Busy && gate.Paused;}}
        public bool CanStart {get{return !arranging && !Stopping && (IsPaused?!gate.Risk:run.Enabled && (cli||CurrentPage==7));}}
        public bool CanPause {get{return !arranging && !reading && Busy && !Stopping && !gate.Paused;}}
        public string Lamp {get{return lamp.Text.TrimStart('●',' ');}}
        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            var area=Screen.FromControl(this).WorkingArea;
            if(Height>area.Height || Width>area.Width) {
                var min=canvas.Size;
                canvas.Anchor=AnchorStyles.Left|AnchorStyles.Top;
                MinimumSize=Size.Empty;AutoScroll=true;AutoScrollMinSize=min;
                ClientSizeChanged+=(sender,args)=>{
                    var size=new Size(Math.Max(min.Width,ClientSize.Width),Math.Max(min.Height,ClientSize.Height));
                    if(canvas.Size!=size)canvas.Size=size;
                };
                Bounds=area;
            } else {
                // 布局按 1120×728 画布固定坐标排的：窗口不许拖得比画布更小，
                // 否则页面容器缩小、固定坐标的按钮/卡片被裁掉（按钮只露出半个）。
                // 屏幕本身放不下画布的，走上面那条可滚动分支。
                MinimumSize=new Size(Width+(canvas.Width-ClientSize.Width),Height+(canvas.Height-ClientSize.Height));
            }
        }
        public void OpenArguments(string[] args,RunReport command=null){
            if(command!=null){
                cli=true; report=command;
                try {
                    if(args.Length<2||args.Length>3)throw new SiteProblem("请指定配置文件和可选的清单目录。","ARGUMENTS");
                    ReadConfig(args[1],args.Length>2?args[2]:null);Go(2);
                } catch(Exception error){
                    Error(error);FinalizeRun("FAILED","INVALID_CONFIG",null);return;
                }
                LoadPlan();return;
            }
            if(args.Length>0 && args[0]=="help") Go(4);
            if(!RuntimeReady())Note("未检测到播放组件。请先安装 WebView2 运行时后重试。");
        }
        public void Reveal(){
            if(IsDisposed) return;
            RestoreWindow();
            Show();if(WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;Activate();
        }
        public void TrayStart(){Reveal();if(IsPaused)Toggle();else if(CanStart)StartRun();}
        public void TrayPause(){if(CanPause)Toggle();}
        void ToTray(){Hide();log.Alert("LocalWatch 已收至托盘，双击图标恢复面板。");}
        public void RequestClose(){closing=true;if(Busy)Stop();else Close();}
        protected override void OnFormClosed(FormClosedEventArgs e) {
            if(queue.SmallImageList!=null)queue.SmallImageList.Dispose();
            base.OnFormClosed(e);
        }
        void RefreshControls(){
            lamp.Visible=CurrentPage==0||CurrentPage==1||CurrentPage==11||Busy;
            foreach(var b in idleButtons) b.Enabled=!Busy;
            select.Enabled=scan.Enabled=choose.Enabled=editFile.Enabled=!Busy;
            account.Enabled=readNow.Enabled=!Busy;
            // 「读取我的课程」只在已确认登录时可用（未登录/未确认/登录页未确认时点了只会落到未登录错误）。
            bool canReadOnline=!Busy && Identity==IdentityState.UserConfirmed;
            if(readCoursesTop!=null) readCoursesTop.Enabled=canReadOnline;
            if(readCoursesSide!=null) readCoursesSide.Enabled=canReadOnline;
            for(int i=0;i<links.Length;i++)links[i].Enabled=!Busy||(!arranging&&!reading&&(destinations[i]==0||destinations[i]==1||destinations[i]==3));
            config.ReadOnly=Busy;
            run.Text="开始任务";
            confirm.Enabled=run.Enabled=!Busy && (cli||prepared) && plan!=null && plan.Count>0 && registered;
            pause.Enabled=!arranging && !reading && Busy && !Stopping && !gate.Risk;
            pause.Text=IsPaused?"继续":"暂停";pause.Glyph=IsPaused?"\uE768":"\uE769";
            stop.Enabled=Busy && !Stopping;
            LampState=Stopping?ActivityState.Stopping:arranging?ActivityState.Loading:
                Busy?(gate.Risk?ActivityState.Verify:IsPaused?ActivityState.Paused:reading?ActivityState.Loading:ActivityState.Running):
                Outcome!=null?ActivityState.Finished:prepared?ActivityState.Ready:ActivityState.Idle;
            string state=Stopping?"停止中":Busy?(gate.Risk?"等待验证":IsPaused?"已暂停":reading?"读取中":"正在监测"):last;
            LampText(state,warning || IsPaused ? PaintKit.Amber : Busy || plan!=null ? PaintKit.Green : PaintKit.Gray);
            jobs.Visible=plan!=null && plan.Count>0;
            blank.Visible=plan==null || plan.Count==0;
            pathText.Text="清单目录    "+input;
            selectedText.Text="站点配置  /  JSON";
            // 「窗口静音」和「倍速」一样随时可勾：没开播时先勾上，StartRun 里 ApplyMute() 会在播放器建好后套用。
            mute.Enabled=true;
        }
        void ResetView() {
            ReleaseBrowser();activeIndex=-1;
            video.Value=total.Value=0;timeLabel.Text="视频进度  — / —";
            mini.Text="选择课程后，在确认页点击开始。";
            queue.Items.Clear();queueTitle.Text="视频队列";count.Text="0 / 0";
        }
        void InvalidatePlan(string message) {
            selected=null;prepared=false;Outcome=null;plan=null;warning=false;last="等待读取";
            ResetView();summary.Text=message;detail.Text="请核对配置和清单目录，再点击「读取清单」。";
            RefreshControls();
        }
        static void LocalPath(string file) {
            if(file.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(file)).DriveType==DriveType.Network)
                throw new SiteProblem("请选择本地目录");
        }
        void ReadConfig(string file,string dir){
            var f=new FileInfo(file);LocalPath(f.FullName);
            if(!f.Exists||f.Length>32768)throw new SiteProblem("请选择不超过 32 KiB 的站点配置");
            var text=File.ReadAllText(f.FullName);
            var o=Options.Parse(text);
            string path=Path.GetFullPath(dir??f.DirectoryName);LocalPath(path);
            if(!Directory.Exists(path))throw new SiteProblem("清单目录不存在");
            input=path;
            loading=true;config.Text=text;loading=false;

            InvalidatePlan("已导入 "+f.Name);Note("已导入配置 · "+f.Name);
        }
        void Export(){
            try {
                Options.Parse(config.Text);
                using(var d=new SaveFileDialog{Filter="站点配置 (*.json)|*.json",FileName="site.json",RestoreDirectory=true}){
                    if(d.ShowDialog(this)!=DialogResult.OK)return;
                    LocalPath(d.FileName);File.WriteAllText(d.FileName,config.Text);Note("配置已导出");
                }
            }catch(Exception e){Error(e);}
        }
        void OpenRecords(){
            try {Process.Start(new ProcessStartInfo(Path.GetDirectoryName(folder)){UseShellExecute=true});}
            catch(Exception e){Error(e);}
        }
        void OpenAuthor(){
            try {
                string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Author.html");
                if(!File.Exists(file))throw new SiteProblem("作者页面不存在。","AUTHOR_PAGE_MISSING");
                ShowAuthorDialog(File.ReadAllText(file));
            } catch(Exception e){Error(e);}
        }
        // 作者的话：程序内弹窗（WebView2 渲染 Author.html），不跳外部浏览器；WebView2 起不来时退回浏览器打开。
        void ShowAuthorDialog(string html){
            var dlg=new Form {
                Text="LocalWatch · 作者的话",StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(760,660),MinimumSize=new Size(560,440),
                MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,
                BackColor=Color.FromArgb(247,251,250),Font=PaintKit.Face(10),
                AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi
            };
            var bottom=new Panel{Dock=DockStyle.Bottom,Height=54,BackColor=Color.FromArgb(247,251,250)};
            dlg.Controls.Add(bottom);
            B(bottom,"关闭","",dlg.ClientSize.Width-139,9,120,()=>dlg.Close(),1,36,RightTop);
            var view=new WebView2{Dock=DockStyle.Fill};
            dlg.Controls.Add(view);
            dlg.Shown+=(s,e)=>{
                ShowAuthorContentAsync(dlg,view,html);
            };
            try { dlg.ShowDialog(this); } finally { try { view.Dispose(); } catch { } try { dlg.Dispose(); } catch { } }
        }
        async void ShowAuthorContentAsync(Form dlg,WebView2 view,string html){
            try {
                string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalWatch","author-view");
                var env=await CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions());
                if(dlg.IsDisposed) return;
                await view.EnsureCoreWebView2Async(env);
                var core=view.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.IsZoomControlEnabled=false;
                core.NewWindowRequested+=(ss,ee)=>ee.Handled=true;
                core.NavigateToString(html);
            } catch(Exception) {
                try { if(!dlg.IsDisposed) dlg.Close(); } catch { }
                try {
                    string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Author.html");
                    if(File.Exists(file)) Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
                } catch { }
            }
        }
        void Populate(){
            queue.BeginUpdate();int index=0;
            foreach(var c in plan) {
                var row=new ListViewItem(new[]{(++index).ToString("00"),c.Chapter.Name,c.Name,(c.Page+1).ToString(),"待处理"});
                row.ToolTipText=c.Chapter.Name+"  /  "+c.Name;queue.Items.Add(row);
            }
            queue.EndUpdate();FitColumns();
            queueTitle.Text="视频队列   ·   "+index;
            count.Text="0 / "+index;
            last=index==0?"无待办":"准备就绪";
            summary.Text=selected!=null?selected.Name+"   ·   "+index+" 项视频":"课程 "+options.courseId+"   ·   "+index+" 项视频";
            detail.Text=index==0?"没有符合条件的视频任务。":"请确认播放主机  "+options.baseHost+"  与清单一致。";
            Note(summary.Text);
        }
        void ApplyMute(){if(player!=null && browser!=null)browser.CoreWebView2.IsMuted=mute.Checked;}
        // 播放倍速按钮（播放窗口页）：点一下循环 1.0× → 1.25× → 1.5× → 2.0×；只改 video.playbackRate
        // （= 学习通自带倍速按钮做的事），运行中改了下一轮轮询就生效。
        static readonly double[] RateValues={1.0,1.25,1.5,2.0};
        static readonly string[] RateText={"1.0×","1.25×","1.5×","2.0×"};
        void CycleRate(){
            rateIndex=(rateIndex+1)%RateValues.Length;
            playRate=RateValues[rateIndex];
            if(rateBtn!=null) rateBtn.Text="倍速 "+RateText[rateIndex];
            ApplyRateChoice();
        }
        void ApplyRateChoice(){
            var sb=player as SiteBrowser;
            if(sb!=null) sb.Rate=playRate;
        }
        int processed,activeIndex=-1;
        string previousState;
        static string Stamp(double? seconds) {
            if(!seconds.HasValue || seconds<0 || seconds>315360000)return "—";
            var t=TimeSpan.FromSeconds(seconds.Value);
            return ((int)t.TotalMinutes).ToString("00")+":"+t.Seconds.ToString("00");
        }
        static string StateLabel(string state) {
            switch(state){
                case "PLAYING":return "播放中";
                case "ALREADY_DONE":return "已跳过";
                case "COMPLETED":return "已完成";
                case "NO_MEDIA":return "无媒体";
                case "TIMEOUT":return "超时";
                case "NAVIGATE":return "正在打开";
                case "WAIT_METADATA":return "等待加载";
                case "LOADING":return "加载中";
                case "NEAR_END":return "接近片尾";
                case "SEEKING":return "定位中";
                case "RETRY":return "重试中";
                default:return "需检查";
            }
        }
        void Progress(int i,Card card,VideoSample sample,string state) {
            string title=card.Chapter.Name+"  /  "+card.Name;
            activeIndex=i;
            var row=queue.Items[i];string display=StateLabel(state);
            bool done=state=="COMPLETED"||state=="ALREADY_DONE";
            if(done || state=="NO_MEDIA" || state=="TIMEOUT")processed=i+1;
            row.SubItems[4].Text=display;
            row.ForeColor=done?PaintKit.Green:display=="需检查"||state=="NO_MEDIA"||state=="TIMEOUT"?PaintKit.Amber:PaintKit.Ink;
            if(previousState!=i+state) {
                queue.EnsureVisible(i);Note(display+"   ·   "+title);
                previousState=i+state;
            }
            count.Text=processed+" / "+plan.Count;
            total.Value=(double)processed/plan.Count;
            summary.Text=title;
            timeLabel.Text=sample==null?"视频进度  — / —":Stamp(sample.t)+"  /  "+Stamp(sample.d);
            mini.Text=display+"   ·   "+timeLabel.Text+"   ·   "+title;
            video.Value=sample!=null && sample.d>0 && sample.t.HasValue?sample.t.Value/sample.d.Value:0;
            detail.Text="第 "+(i+1)+" 项   ·   第 "+(card.Page+1)+" 页   ·   "+display;
        }

    }
}
