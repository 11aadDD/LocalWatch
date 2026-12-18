using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LocalWatch {
    static class Style {
        public static readonly Color Ink=Color.FromArgb(26,45,63), Muted=Color.FromArgb(79,99,121),
            Teal=Color.FromArgb(0,113,101), Pale=Color.FromArgb(239,244,247), Line=Color.FromArgb(214,225,230);
        public static Font Font(float size,bool bold) {
            return new Font(SystemFonts.MessageBoxFont.FontFamily,size,bold?FontStyle.Bold:FontStyle.Regular);
        }
        public static Label Text(Control p,string s,int x,int y,int w,int h,float size,bool bold,Color color) {
            var l=new Label {Text=s,Bounds=new Rectangle(x,y,w,h),TextAlign=ContentAlignment.MiddleLeft,
                ForeColor=color,Font=Font(size,bold),UseMnemonic=false,AutoEllipsis=true};
            p.Controls.Add(l);
            return l;
        }
        public static Button Button(Control p,string text,int x,int y,int w,Action act,bool primary=false) {
            var b=new Button { Text=text,FlatStyle=FlatStyle.Flat,Bounds=new Rectangle(x,y,w,32),
                BackColor=primary?Teal:Color.White,ForeColor=primary?Color.White:Ink,Cursor=Cursors.Hand };
            b.FlatAppearance.BorderColor=primary?Teal:Line;
            b.Click+=(s,e)=>act();
            p.Controls.Add(b);
            return b;
        }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        public static Icon Pulse() {
            using(var b=new Bitmap(64,64))
            using(var g=Graphics.FromImage(b))
            using(var pen=new Pen(Color.White,5)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using(var brush=new SolidBrush(Teal)) g.FillEllipse(brush,0,0,63,63);
                pen.LineJoin=LineJoin.Round;
                g.DrawLines(pen,new[]{new Point(7,34),new Point(19,34),new Point(26,16),new Point(36,48),new Point(43,30),new Point(56,30)});
                IntPtr h=b.GetHicon();
                try { using(var temp=Icon.FromHandle(h)) return (Icon)temp.Clone(); }
                finally { DestroyIcon(h); }
            }
        }
    }

    sealed class Editor : Form {
        public Config Result;
        public Editor(Config cfg) {
            Text="编辑规则配置";
            Font=Style.Font(9.5f,false);
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            BackColor=Style.Pale;
            StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(710,570);
            MinimumSize=new Size(510,360);
            ShowInTaskbar=false;
            Style.Text(this,"JSON 配置   /   保存时校验所有规则，取消可放弃修改",16,8,670,30,10,true,Style.Ink);
            var box=new TextBox { Multiline=true,AcceptsTab=true,AcceptsReturn=true,WordWrap=false,MaxLength=Config.MaxBytes,
                HideSelection=false,ScrollBars=ScrollBars.Both,Bounds=new Rectangle(16,44,678,464),Font=new Font(FontFamily.GenericMonospace,10),
                Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right,Text=cfg.Json() };
            Controls.Add(box);
            var cancel=Style.Button(this,"取消",498,522,88,()=>DialogResult=DialogResult.Cancel);
            CancelButton=cancel;
            var save=Style.Button(this,"保存配置",594,522,100,()=> {
                try { Result=Config.Parse(box.Text); DialogResult=DialogResult.OK; }
                catch(Exception ex) { MessageBox.Show(this,ex.Message,"请检查配置",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
            },true);
            save.Anchor=cancel.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;
        }
    }

    sealed class Dashboard : Form {
        [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        const int HotId=0x4C57;
        readonly string folder, file;
        readonly Log log;
        readonly NotifyIcon tray;
        readonly Timer timer=new Timer {Interval=200};
        readonly Label status, hint, count, disk;
        readonly Button start,pause,stop,edit,import,export,up,down,toggle;
        readonly NumericUpDown interval;
        readonly CheckBox[] switches=new CheckBox[4];
        readonly ListView list;
        readonly ListBox history;
        readonly ToolStripItem trayStart,trayPause,trayStop;
        Config config;
        IRun engine;
        readonly VideoPane video;
        readonly Button switchMode;
        readonly Button siteButton;
        Site.SiteWindow siteWindow;
        public string[] StartArgs { get; set; }
        internal Site.RunReport CommandReport {get;set;}
        readonly Button calibrate;
        readonly CheckBox awake,preview;
        bool sleepingBlocked,autoResume,desktopOk,calibrating;
        long nextDesktopCheck;
        readonly Panel bar,rules;
        bool videoMode;
        bool closing,registered,loading,hasInvalidFile;
        enum Mode { Stopped, Running, Paused, Pausing, Stopping }
        Mode mode;
        bool Editable { get { return mode==Mode.Stopped; } }
        int Index { get { return list.SelectedIndices.Count==0?-1:list.SelectedIndices[0]; } }
        public Dashboard(string directory) {
            folder=directory;
            file=Path.Combine(folder,"rules-v3.json");
            log=new Log(folder);
            try {
                if(File.Exists(file)) config=Config.Read(file);
                else { config=Config.Sample(); config.Save(file); }
            } catch(Exception) {
                config=Config.Sample(); hasInvalidFile=true;
                log.Write("配置读取或创建失败，已载入默认配置。请编辑保存或导入后再启动");
            }
            SuspendLayout();
            Text="LocalWatch · 桌面规则";
            Font=Style.Font(9.5f,false);
            ForeColor=Style.Ink;
            BackColor=Style.Pale;
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScroll=true;
            ClientSize=new Size(898,666);
            FormBorderStyle=FormBorderStyle.FixedSingle;
            MaximizeBox=false;
            StartPosition=FormStartPosition.CenterScreen;
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??Style.Pulse();

            var header=new Panel {Bounds=new Rectangle(0,0,898,86),BackColor=Style.Ink};
            Controls.Add(header);
            Style.Text(header,"LocalWatch",22,8,165,40,16,true,Color.White);
            status=Style.Text(header,"",179,11,137,36,10,true,Color.FromArgb(126,235,212));
            siteButton=Style.Button(header,"任务面板",314,26,108,OpenAdapter);
            switchMode=Style.Button(header,"视频连播",432,26,121,SwitchMode);
            hint=Style.Text(header,"",24,58,520,24,9.5f,false,Color.FromArgb(205,222,233));
            start=Style.Button(header,"启动",572,26,94,Start,true);
            pause=Style.Button(header,"暂停",676,26,94,Pause);
            stop=Style.Button(header,"停止",780,26,94,()=>Stop(false));
            stop.ForeColor=Color.Firebrick;
            bar=Card(100,60);
            Style.Text(bar,"监测源",14,12,74,36,10,true,Style.Ink);
            for(int i=0;i<4;i++) {
                var c=switches[i]=new CheckBox { Text=Config.Labels[i],Bounds=new Rectangle(94+i*122,13,116,34) };
                bar.Controls.Add(c);
                c.CheckedChanged+=(s,e)=>ChangeSources();
            }
            Style.Text(bar,"轮询间隔",597,12,83,36,9.5f,false,Style.Muted);
            interval=new NumericUpDown { Minimum=20,Maximum=60000,Increment=10,Bounds=new Rectangle(684,17,96,27) };
            bar.Controls.Add(interval);
            interval.ValueChanged+=(s,e)=>ChangeSources();
            Style.Text(bar,"毫秒",790,12,62,36,9.5f,false,Style.Muted);

            rules=Card(174,263);
            count=Style.Text(rules,"",14,8,161,36,10.5f,true,Style.Ink);
            calibrate=Style.Button(rules,"标定",184,11,94,Calibrate);
            up=Style.Button(rules,"上移",292,11,66,()=>MoveRule(-1));
            down=Style.Button(rules,"下移",364,11,66,()=>MoveRule(1));
            toggle=Style.Button(rules,"禁用",436,11,70,Toggle);
            import=Style.Button(rules,"导入",536,11,76,()=>Transfer(true));
            export=Style.Button(rules,"导出",618,11,76,()=>Transfer(false));
            edit=Style.Button(rules,"编辑 JSON",700,11,136,Edit,true);
            list=new ListView { Bounds=new Rectangle(14,54,822,194),View=View.Details,FullRowSelect=true,
                MultiSelect=false,HideSelection=false,BorderStyle=BorderStyle.None,HeaderStyle=ColumnHeaderStyle.Nonclickable,
                ShowItemToolTips=true,BackColor=Color.FromArgb(248,250,252),ForeColor=Style.Ink,UseCompatibleStateImageBehavior=false };
            rules.Controls.Add(list);
            string[] cols={"序号","开关","规则","监测源","条件","当前状态"};
            int[] widths={48,52,156,88,244,210};
            for(int i=0;i<cols.Length;i++) list.Columns.Add(cols[i],widths[i]);
            list.SmallImageList=new ImageList {ImageSize=new Size(1,30)};
            list.SelectedIndexChanged+=(s,e)=>ControlsState();
            list.DoubleClick+=(s,e)=> { if(Editable) Edit(); };

            video=new VideoPane { Visible=false };
            Controls.Add(video);
            var logs=Card(451,197);
            Style.Text(logs,"运行日志   /   最近 20 条",14,6,222,35,10.5f,true,Style.Ink);
            preview=new CheckBox {Text="试运行",Bounds=new Rectangle(240,7,91,32)};
            logs.Controls.Add(preview);
            awake=new CheckBox {Text="运行时阻止空闲睡眠",Bounds=new Rectangle(335,7,190,32),Checked=config.PreventSleep};
            logs.Controls.Add(awake);
            awake.CheckedChanged+=(s,e)=>{
                if(loading || !Editable) return;
                var next=Config.Parse(config.Json());
                next.PreventSleep=awake.Checked; Apply(next,Index);
            };
            disk=Style.Text(logs,"",530,6,306,35,9,false,Style.Muted);
            disk.TextAlign=ContentAlignment.MiddleRight;
            history=new ListBox {Bounds=new Rectangle(15,44,820,141),HorizontalScrollbar=true,BorderStyle=BorderStyle.None,
                IntegralHeight=false,ForeColor=Style.Muted,BackColor=Color.White,Font=Style.Font(9.5f,false)};
            logs.Controls.Add(history);
            var menu=new ContextMenuStrip();
            menu.Items.Add("显示面板",null,(s,e)=>RestorePanel());
            menu.Items.Add(new ToolStripSeparator());
            trayStart=menu.Items.Add("启动",null,(s,e)=>{ if(siteWindow!=null) siteWindow.TrayStart(); else Start(); });
            trayPause=menu.Items.Add("暂停",null,(s,e)=>{ if(siteWindow!=null) siteWindow.TrayPause(); else Pause(); });
            trayStop=menu.Items.Add("停止",null,(s,e)=>Stop(false));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出",null,(s,e)=>ExitApp());
            tray=new NotifyIcon { Icon=Icon, Text=Text,ContextMenuStrip=menu,Visible=true };
            tray.DoubleClick+=(s,e)=>RestorePanel();
            timer.Tick+=(s,e)=>RefreshPanel();
            Reload(0);
            log.Write("面板已就绪 · 关闭窗口后可从托盘恢复");
            timer.Start();
            ResumeLayout(true);
        }
        Panel Card(int y,int h) {
            var p=new Panel { Bounds=new Rectangle(24,y,850,h),BackColor=Color.White };
            Controls.Add(p);
            return p;
        }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            registered=RegisterHotKey(Handle,HotId,0x4003,0x78);
            Desktop.WTSRegisterSessionNotification(Handle,0);
            if(!registered && log!=null) log.Write("急停热键注册失败，启动已禁用。请解除占用后重新启动工具");
        }
        protected override void OnHandleDestroyed(EventArgs e) {
            Desktop.WTSUnRegisterSessionNotification(Handle);
            if(registered) UnregisterHotKey(Handle,HotId);
            registered=false;
            base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message m) {
            if(m.Msg==0x02B1) {
                int ev=m.WParam.ToInt32();
                if(ev==7 || ev==2 || ev==4) { Desktop.Locked=true; CheckDesktop(); }
                if(ev==8 || ev==1 || ev==3) { Desktop.Locked=false; CheckDesktop(); }
            }
            if(m.Msg==0x0312 && m.WParam.ToInt32()==HotId) { Stop(true); return; }
            base.WndProc(ref m);
        }
        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            Desktop.CheckPower(log);
            CheckDesktop();
            if(!desktopOk) log.Alert("桌面暂不可交互，稍后可继续使用");
            var area=Screen.FromControl(this).WorkingArea;
            if(Height>area.Height || Width>area.Width) {
                Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
                CenterToScreen();
            }
            RefreshPanel();
            if(StartArgs!=null) OpenAdapter();
        }
        void RestorePanel() { if(siteWindow!=null) { siteWindow.Reveal();return; } Opacity=1; Show(); WindowState=FormWindowState.Normal; Activate(); }
        void ExitApp() { closing=true; Stop(false); if(siteWindow!=null) { siteWindow.RequestClose(); return; } if(Editable) Close(); }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(!closing && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; Hide(); return; }
            if(engine!=null && mode!=Mode.Paused) {
                engine.Stop();
                engine.Completion.Wait(4500);
            }
            AllowSleep();
            timer.Stop(); timer.Dispose();
            tray.Visible=false; tray.ContextMenuStrip.Dispose(); tray.Dispose();
            list.SmallImageList.Dispose();
            log.Write("已退出");
            base.OnFormClosing(e);
        }
        void OpenAdapter() {
            if(!Editable || siteWindow!=null) return;
            try {
                var view=new Site.SiteWindow(folder,log,registered);
                siteWindow=view;
                view.ExitRequested+=ExitApp;
                view.FormClosed+=(s,e)=> {
                    siteWindow=null;
                    if(closing) BeginInvoke((Action)Close); else RestorePanel();
                };
                view.Show(); Hide(); view.Activate();
                if(StartArgs!=null) {
                    var args=StartArgs; StartArgs=null;
                    view.OpenArguments(args,CommandReport);
                }
            } catch(Exception e) {
                if(CommandReport!=null){
                    Program.StartupFailure(CommandReport,folder,"PANEL_STARTUP_ERROR");
                    BeginInvoke((Action)ExitApp);return;
                }
                siteWindow=null; RestorePanel();
                MessageBox.Show(this,"任务面板无法启动。请完整解压安装文件。\n"+e.GetType().Name,Text);
            }
        }
        void SwitchMode() {
            if(!Editable) return;
            videoMode=!videoMode;
            bar.Visible=rules.Visible=!videoMode;
            video.Visible=videoMode;
            switchMode.Text=videoMode?"通用规则":"视频连播";
            if(videoMode) video.Detect();
            ControlsState();
        }
        void Start() {
            if(!Enabled || !start.Enabled || !registered || closing || calibrating) return;
            if(!Desktop.Ready()) { log.Alert("系统当前不可操作（锁屏或输入受限），启动已取消"); return; }
            autoResume=false;
            if(Editable && videoMode && !video.Ready) return;
            if(Editable) engine=videoMode?(IRun)video.Create(config.Poll,log):new Engine(config,log,new Input(),preview.Checked);
            log.Write(mode==Mode.Paused?"继续监测":videoMode?"启动视频连播":"启动监测");
            if(config.PreventSleep) {
                sleepingBlocked=Desktop.KeepAwake(true);
                if(!sleepingBlocked) log.Alert("阻止空闲睡眠失败，系统可能休眠");
            }
            engine.Start(); mode=Mode.Running;
            ControlsState();
        }
        void Pause() {
            if(mode!=Mode.Running) return;
            AllowSleep();
            engine.Stop(); mode=Mode.Pausing; ControlsState();
        }
        void Stop(bool emergency) {
            if(siteWindow!=null) siteWindow.Stop();
            autoResume=false; AllowSleep();
            if(mode==Mode.Paused) { engine=null; mode=Mode.Stopped; log.Write("监测已停止"); }
            else if(engine!=null) { engine.Stop(); mode=Mode.Stopping; }
            if(emergency) log.Write("全局急停 · 已取消待执行动作");
            ControlsState();
        }
        void AllowSleep() {
            if(sleepingBlocked) Desktop.KeepAwake(false);
            sleepingBlocked=false;
        }
        void CheckDesktop() {
            desktopOk=Desktop.Ready();
            if(!desktopOk && mode==Mode.Running) {
                autoResume=true; Pause();
                log.Alert("系统锁屏或不接受操作 · 暂停并取消队列");
            }
            if(desktopOk && autoResume && mode==Mode.Paused && !closing) {
                ControlsState(); Start();
            }
        }
        void RefreshPanel() {
            long now=DateTime.UtcNow.Ticks;
            if(now>=nextDesktopCheck) { CheckDesktop(); nextDesktopCheck=now+5000000; }
            if(engine!=null && mode!=Mode.Paused && engine.Completion.IsCompleted) {
                AllowSleep();
                if(videoMode) video.UpdateState(false,engine);
                engine.Release();
                if(mode==Mode.Pausing) { mode=Mode.Paused; log.Write("监测已暂停 · 动作已取消"); }
                else { mode=Mode.Stopped; engine=null; log.Write("监测已停止"); }
                ControlsState();
                if(closing) { Close(); return; }
            }
            for(int i=0;!videoMode && i<config.Rules.Count;i++) {
                var r=config.Rules[i];
                string s=!r.Enabled?"规则关闭":!config.Armed(r)?"监测源关闭":engine==null?"待启动":mode==Mode.Paused?"已暂停":engine.Detail(r);
                var cell=list.Items[i].SubItems[5];
                if(cell.Text!=s) cell.Text=s;
            }
            var lines=log.Snapshot();
            if(!lines.SequenceEqual(history.Items.Cast<string>())) {
                history.BeginUpdate(); history.Items.Clear(); history.Items.AddRange(lines); history.EndUpdate();
            }
            string alert;
            if(log.TakeAlert(out alert)) tray.ShowBalloonTip(6000,Text,alert,ToolTipIcon.Warning);
            disk.Text=log.DiskError||log.TraceError?"日志写入失败，请检查目录权限":"仅本地保存   ·   最新记录在上方";
            ControlsState();
        }
        void ControlsState() {
            int i=Index;
            bool can=Editable && !hasInvalidFile && !calibrating;
            bool valid=i>=0 && i<config.Rules.Count;
            switchMode.Enabled=Editable && !calibrating;
            siteButton.Enabled=Editable && !calibrating;
            calibrate.Enabled=can && valid && (config.Rules[i].Target!=null || config.Rules[i].Trigger=="audio");
            awake.Enabled=can;
            preview.Visible=!videoMode;
            preview.Enabled=can && !videoMode;
            if(videoMode) video.UpdateState(Editable,engine);
            bool ready=videoMode ? Editable && video.Ready : can && config.Rules.Any(config.Armed);
            start.Enabled=trayStart.Enabled=registered && desktopOk && !calibrating && (mode==Mode.Paused || ready);
            pause.Enabled=trayPause.Enabled=mode==Mode.Running;
            stop.Enabled=trayStop.Enabled=!Editable && mode!=Mode.Stopping;
            start.Text=trayStart.Text=mode==Mode.Paused?"继续":"启动";
            edit.Enabled=import.Enabled=Editable && !calibrating;
            export.Enabled=can;
            interval.Enabled=can;
            foreach(var c in switches) c.Enabled=can;
            toggle.Enabled=can && valid;
            up.Enabled=can && valid && i>0;
            down.Enabled=can && valid && i<config.Rules.Count-1;
            toggle.Text=valid && config.Rules[i].Enabled?"禁用":"启用";
            status.Text=mode==Mode.Stopped?"已停止":mode==Mode.Paused?"已暂停":mode==Mode.Running?"监测中":mode==Mode.Pausing?"正在暂停":"正在停止";
            if(!videoMode && preview.Checked && mode==Mode.Running) status.Text="试运行 · 不发送输入";
            hint.Text=!registered?"急停热键不可用，请解除占用后重启":hasInvalidFile?"配置无法读取，请编辑保存或导入配置":!config.Rules.Any(config.Armed)?"请启用至少一条规则及对应监测源":"全局急停  Ctrl + Alt + F9     ·     关闭窗口收至托盘";
            if(videoMode && registered) hint.Text="视频连播   ·   全局急停  Ctrl + Alt + F9   ·   通用规则已停用";
            if(!desktopOk) hint.Text="桌面暂不可交互 · 稍后自动继续";
            string title=Text+" · "+status.Text;
            if(siteWindow!=null) {
                trayStart.Text=siteWindow.IsPaused?"继续":"启动";
                trayStart.Enabled=siteWindow.CanStart;
                trayPause.Enabled=siteWindow.CanPause;
                trayStop.Enabled=siteWindow.Busy;
                title="LocalWatch · "+siteWindow.Lamp;
            }
            if(tray.Text!=title) tray.Text=title;
        }
        void Reload(int selected) {
            loading=true;
            awake.Checked=config.PreventSleep;
            interval.Value=config.Poll;
            for(int i=0;i<4;i++) switches[i].Checked=config.Active(Config.Sources[i]);
            list.BeginUpdate(); list.Items.Clear();
            int num=0;
            foreach(var r in config.Rules) {
                string type=Config.Labels[Array.IndexOf(Config.Sources,r.Trigger)];
                var row=new ListViewItem(new[]{(++num).ToString("00"),r.Enabled?"开":"关",r.Name,type,r.Description,""});
                row.ForeColor=config.Armed(r)?Style.Ink:Color.Gray;
                row.ToolTipText=r.Name+"  ·  "+r.Description+"  ·  动作 "+r.Actions.Count+" 项  ·  冷却 "+r.Cooldown+" ms";
                list.Items.Add(row);
            }
            list.EndUpdate();
            if(selected>=0 && selected<list.Items.Count) {
                list.Items[selected].Selected=true; list.EnsureVisible(selected);
            }
            count.Text="规则   "+config.Rules.Count(config.Armed)+" / "+config.Rules.Count+"  已启用";
            loading=false;
            RefreshPanel();
        }
        async void Calibrate() {
            int index=Index;
            if(!Editable || index<0 || calibrating) return;
            var next=Config.Parse(config.Json());
            var rule=next.Rules[index];
            string text="请先在 JSON 中设置目标进程、标题、基准尺寸和探针区域。确认后请在 5 秒内切换到目标窗口，显示预期点击时的正常画面。只保存取色值和区域哈希，音频规则同时绑定系统当前媒体来源。";
            if(MessageBox.Show(this,text,"标定选中规则",MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
            calibrating=true; ControlsState();
            try {
                for(int n=5;n>0;n--) {
                    calibrate.Text=n+" 秒";
                    await System.Threading.Tasks.Task.Delay(1000);
                    if(closing || IsDisposed) return;
                }
                await System.Threading.Tasks.Task.Run(()=>{
                    if(rule.Target!=null) using(var guard=new ScreenGuard(rule.Target,log)) guard.Learn();
                    if(rule.Trigger=="audio") {
                        var s=new VideoSession(System.Threading.CancellationToken.None);
                        rule.Node.Element("condition").Element("mediaSource").Value=s.Source;
                    }
                });
                if(closing || IsDisposed) return;
                var updated=Config.Parse(next.Json());
                string source=rule.Trigger=="audio"?"\n当前媒体来源为 "+updated.Rules[index].Source:"";
                RestorePanel();
                if(MessageBox.Show(this,"已读取标定值。请核对目标并确认保存。"+source,"标定",MessageBoxButtons.OKCancel)==DialogResult.OK)
                    Apply(updated,index);
            } catch(Exception ex) {
                if(!closing) { RestorePanel(); MessageBox.Show(this,ex.Message,"标定失败"); }
            } finally {
                calibrating=false;
                if(!IsDisposed) { calibrate.Text="标定"; ControlsState(); }
            }
        }
        void ChangeSources() {
            if(loading || !Editable) return;
            var next=Config.Parse(config.Json());
            next.Poll=(int)interval.Value;
            for(int i=0;i<4;i++) next.SetActive(Config.Sources[i],switches[i].Checked);
            Apply(next,Index);
        }
        void Toggle() {
            int i=Index;
            if(i<0) return;
            var next=Config.Parse(config.Json());
            next.Rules[i].Enabled=!next.Rules[i].Enabled;
            Apply(next,i);
        }
        void MoveRule(int delta) {
            int i=Index;
            if(i<0 || i+delta<0 || i+delta>=config.Rules.Count) return;
            var next=Config.Parse(config.Json());
            Rule r=next.Rules[i];
            next.Rules.RemoveAt(i); next.Rules.Insert(i+delta,r);
            Apply(next,i+delta);
        }
        void Edit() {
            using(var dialog=new Editor(config)) {
                if(dialog.ShowDialog(this)==DialogResult.OK) Apply(dialog.Result,0);
            }
        }
        void Apply(Config next,int selected) {
            if(!Editable) return;
            try {
                Directory.CreateDirectory(folder);
                next.Save(file);
                config=next; hasInvalidFile=false;
                log.Write("配置已保存");
            } catch(Exception e) { MessageBox.Show(this,e.Message,"保存失败，请检查写入权限"); }
            Reload(selected);
        }
        void Transfer(bool read) {
            using(FileDialog dialog=read?(FileDialog)new OpenFileDialog():new SaveFileDialog()) {
                dialog.Filter="JSON 配置 (*.json)|*.json"; dialog.DefaultExt="json";
                dialog.RestoreDirectory=true;
                if(!read) dialog.FileName="rules.json";
                if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                try {
                    string p=Path.GetFullPath(dialog.FileName);
                    if(p.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(p)).DriveType==DriveType.Network)
                        throw new IOException("请选择本地磁盘");
                    if(read) Apply(Config.Read(p),0);
                    else { config.Save(p); log.Write("已导出配置"); }
                } catch(Exception e) { MessageBox.Show(this,e.Message,read?"导入失败":"导出失败"); }
            }
        }
    }
}
