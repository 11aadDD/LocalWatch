using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LocalWatch {
    sealed class Playback {
        public string State;
        public double Position, Duration;
        public bool CanNext;
        public bool Valid {
            get { return Duration>0 && Duration<31536000 && Position>=0 && Position<=Duration+1; }
        }
        public bool AtEnd {
            get { return Valid && Duration-Position<=Math.Min(0.8,Duration*0.05); }
        }
        public string Description {
            get {
                string text=State=="Playing"?"播放中":State=="Paused"?"已暂停":State=="Stopped"?"已停止":"等待播放";
                text+=Valid ? String.Format("   {0:0.0} / {1:0.0} 秒",Position,Duration) : "   未提供可用进度";
                return text+(CanNext?"   ·   支持下一条":"   ·   未开放下一条");
            }
        }
    }

    // Observe a playing session first. Give native autoplay time to take over.
    sealed class EndDetector {
        bool played, consumed, lastNear;
        long pending=-1;
        double duration;
        public bool Check(Playback p,long now) {
            if(p.State=="Playing") {
                pending=-1;
                played=true;
                if(!p.AtEnd && p.Valid) consumed=false;
                lastNear=p.AtEnd;
                duration=p.Duration;
                return false;
            }
            bool terminal=p.State=="Stopped" || p.State=="Paused";
            bool same=p.Valid && Math.Abs(duration-p.Duration)<0.5;
            bool reset=p.State=="Stopped" && p.Position==0 && lastNear;
            if(!terminal || !played || consumed || !same || !(p.AtEnd || reset)) {
                pending=-1;
                if(terminal || p.State=="Closed") played=false;
                return false;
            }
            if(pending<0) pending=now;
            if(now-pending<1500) return false;
            consumed=true;
            return true;
        }
    }

    // Keep the selected session instead of sending a system-wide media key.
    sealed class VideoSession {
        readonly Media media;
        readonly Type type=Media.WinType("Windows.Media.Control","GlobalSystemMediaTransportControlsSession");
        readonly object session;
        public readonly string Source;
        public VideoSession(CancellationToken token) : this(new Media(),null,token) {}
        internal VideoSession(Media owner,object current,CancellationToken token) {
            media=owner;
            session=current??media.Current(token);
            if(session==null) throw new VideoProblem("没有系统媒体会话。请先播放视频，再重新检测。");
            Source=(string)type.GetProperty("SourceAppUserModelId").GetValue(session,null);
        }
        public Playback Sample() {
            var get=type.GetMethod("GetPlaybackInfo");
            var info=get.Invoke(session,null);
            if(info==null) throw new VideoProblem("媒体会话不可用，请重新检测");
            var controls=get.ReturnType.GetProperty("Controls");
            var buttons=controls.GetValue(info,null);
            var p=new Playback {
                State=get.ReturnType.GetProperty("PlaybackStatus").GetValue(info,null).ToString(),
                CanNext=buttons!=null && (bool)controls.PropertyType.GetProperty("IsNextEnabled").GetValue(buttons,null)
            };
            if(p.State=="Closed") throw new VideoProblem("媒体会话已关闭，请重新检测");
            var timeline=type.GetMethod("GetTimelineProperties");
            var data=timeline.Invoke(session,null);
            if(data!=null) {
                Func<string,double> sec=key=>((TimeSpan)timeline.ReturnType.GetProperty(key).GetValue(data,null)).TotalSeconds;
                double start=sec("StartTime");
                p.Position=sec("Position")-start;
                p.Duration=sec("EndTime")-start;
            }
            return p;
        }
        public bool Next(CancellationToken token) {
            return (bool)Media.Await(type.GetMethod("TrySkipNextAsync"),session,token);
        }
    }

    sealed class VideoProblem : Exception {
        public VideoProblem(string message) : base(message) {}
    }

    sealed class WindowChoice {
        delegate bool Visitor(IntPtr h,IntPtr user);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor v,IntPtr data);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int cmd);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder b,int n);
        readonly IntPtr handle;
        readonly uint pid;
        readonly string process,title;
        WindowChoice(IntPtr h,uint id,string name,string caption) {
            handle=h; pid=id; process=name; title=caption;
        }
        public override string ToString() { return process+"   ·   "+title; }
        public static WindowChoice[] Enumerate() {
            uint self;
            using(var p=Process.GetCurrentProcess()) self=(uint)p.Id;
            var shell=GetShellWindow();
            var result=new List<WindowChoice>();
            var b=new StringBuilder(300);
            EnumWindows((h,u)=>{
                uint id;
                GetWindowThreadProcessId(h,out id);
                if(id==0 || id==self || h==shell || !IsWindowVisible(h) || GetWindowText(h,b,b.Capacity)==0) return true;
                try {
                    using(var p=Process.GetProcessById((int)id))
                        result.Add(new WindowChoice(h,id,p.ProcessName,b.ToString()));
                } catch(Exception) { }
                return true;
            },IntPtr.Zero);
            return result.ToArray();
        }
        public bool Exists {
            get { uint id; return GetWindowThreadProcessId(handle,out id)!=0 && id==pid; }
        }
        public bool Show(bool visible) {
            if(!Exists) return visible;
            if(!visible && !IsWindowVisible(handle)) return false;
            if(!ShowWindowAsync(handle,visible?8:0)) return false;
            for(int i=0;i<40;i++) {
                if(IsWindowVisible(handle)==visible) return true;
                Thread.Sleep(15);
            }
            return false;
        }
        public void Mute(Audio.Quiet quiet) {
            var targets=new Dictionary<uint,Audio.Reading>();
            foreach(var p in Process.GetProcessesByName(process)) {
                using(p) targets[(uint)p.Id]=null;
            }
            Audio.Sample(targets,quiet);
        }
    }

    sealed class VideoRun : IRun {
        readonly VideoSession session;
        readonly WindowChoice window;
        readonly bool hide,mute;
        readonly Log log;
        readonly int poll;
        CancellationTokenSource cancel;
        volatile string detail="准备连播";
        public string Detail(Rule ignored) { return detail; }
        public Task Completion {get;private set;}
        public VideoRun(VideoSession source,WindowChoice target,bool hideWindow,bool quiet,int interval,Log logger) {
            session=source; window=target; hide=hideWindow; mute=quiet;
            poll=interval; log=logger;
        }
        public void Start() {
            cancel=new CancellationTokenSource();
            Completion=Task.Factory.StartNew(()=>Run(cancel.Token),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        }
        public void Stop() { cancel.Cancel(); }
        public void Release() { cancel.Dispose(); }
        void Run(CancellationToken token) {
            var quiet=new Audio.Quiet();
            bool hidden=false;
            try {
                var first=session.Sample();
                if(first.State!="Playing" && first.State!="Paused") throw new VideoProblem("请先播放目标视频，再重新检测");
                var detector=new EndDetector();
                var watch=Stopwatch.StartNew();
                long checkAudio=0;
                long sampleAt=0;
                bool initial=true;
                while(true) {
                    token.ThrowIfCancellationRequested();
                    if(!Desktop.Ready()) { token.WaitHandle.WaitOne(100); detector=new EndDetector(); continue; }
                    long now=watch.ElapsedMilliseconds;
                    if((hide || mute) && !window.Exists) throw new VideoProblem("目标窗口已关闭，连播结束");
                    if(mute && now>=checkAudio) {
                        window.Mute(quiet);
                        if(initial && quiet.Seen==0) throw new VideoProblem("未找到同名音频会话，请核对窗口或取消静音选项");
                        checkAudio=now+500;
                    }
                    token.ThrowIfCancellationRequested();
                    if(initial && hide) {
                        hidden=true;
                        if(!window.Show(false)) throw new VideoProblem("无法隐藏窗口，请检查目标及权限");
                    }
                    initial=false;
                    if(now>=sampleAt) {
                        var p=session.Sample();
                        detail=p.Description;
                        if(detector.Check(p,now)) {
                            token.ThrowIfCancellationRequested();
                            if(!Desktop.Ready()) continue;
                            if(!p.CanNext) throw new VideoProblem("已到片尾，媒体会话未开放下一条");
                            if(!session.Next(token)) throw new VideoProblem("系统媒体会话拒绝了下一条请求");
                            log.Write("片尾已确认 · 已发送下一条请求");
                            detail="已请求下一条 · 等待播放";
                        }
                        sampleAt=now+poll;
                    }
                    long until=mute?Math.Min(checkAudio,sampleAt):sampleAt;
                    if(token.WaitHandle.WaitOne((int)Math.Max(1,until-watch.ElapsedMilliseconds))) break;
                }
                detail="连播已停止";
            } catch(OperationCanceledException) { detail="已取消连播"; }
            catch(VideoProblem e) { detail=e.Message; log.Write(detail); }
            catch(Exception e) {
                detail="媒体或音量接口不可用，请重新检测并检查权限";
                log.Write(detail+" (0x"+e.GetBaseException().HResult.ToString("X8")+")");
            } finally {
                if(hidden && !window.Show(true)) log.Write("窗口恢复失败，请从目标应用重新打开窗口");
                if(!quiet.Restore()) log.Write("部分音频会话已失效或恢复失败，请检查系统音量合成器");
            }
        }
    }
}
