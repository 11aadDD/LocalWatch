using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LocalWatch {
    // Late binding keeps the other sources usable on builds before Windows 10 1809.
    sealed class Media {
        object manager;
        internal static Type WinType(string ns,string name) {
            return Type.GetType(ns+"."+name+", "+ns+", ContentType=WindowsRuntime",true);
        }
        internal static object Await(MethodInfo method,object instance,CancellationToken token) {
            var info=WinType("Windows.Foundation","IAsyncInfo");
            var status=info.GetProperty("Status");
            token.ThrowIfCancellationRequested();
            var op=method.Invoke(instance,null);
            var sw=Stopwatch.StartNew();
            try {
                while(Convert.ToInt32(status.GetValue(op,null))==0) {
                    if(sw.ElapsedMilliseconds>=3000 || token.WaitHandle.WaitOne(15)) {
                        info.GetMethod("Cancel").Invoke(op,null);
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException();
                    }
                }
                return method.ReturnType.GetMethod("GetResults").Invoke(op,null);
            } finally {
                try { info.GetMethod("Close").Invoke(op,null); } catch(Exception) { }
            }
        }
        public object Current(CancellationToken token) {
            var t=WinType("Windows.Media.Control","GlobalSystemMediaTransportControlsSessionManager");
            if(manager==null) manager=Await(t.GetMethod("RequestAsync"),null,token);
            return t.GetMethod("GetCurrentSession").Invoke(manager,null);
        }
        public string Read(CancellationToken token) {
            try {
                var session=Current(token);
                if(session==null) return "none";
                var info=WinType("Windows.Media.Control","GlobalSystemMediaTransportControlsSession").GetMethod("GetPlaybackInfo");
                var playback=info.Invoke(session,null);
                if(playback==null) return "none";
                return info.ReturnType.GetProperty("PlaybackStatus").GetValue(playback,null).ToString().ToLowerInvariant();
            } catch { manager=null; throw; }
        }
    }

    sealed class Observation {
        public bool Match;
        public string Identity, Detail;
        public Observation(bool match,string detail,string id=null) { Match=match; Detail=detail; Identity=id; }
    }

    sealed class Sensors : IDisposable {
        readonly LoadMeter load=new LoadMeter();
        Playback playback;
        string source;
        public void Dispose() { load.Dispose(); }
        public Signals Capture(Rule r,Observation value) {
            var f=new Signals();
            if(r.Process!=null && processes.ContainsKey(r.Process) && processes[r.Process]!=null)
                f.exists=processes[r.Process].Length!=0;
            if(r.Trigger=="window" && value!=null) f.titleMatch=value.Match;
            if(r.Trigger=="audio" || r.Trigger=="media") {
                f.media=mediaError==null?state:"unavailable";
                if(playback!=null) {
                    f.position=playback.Position; f.duration=playback.Duration;
                    if(r.Trigger=="audio") f.sourceMatch=String.Equals(source,r.Source,StringComparison.OrdinalIgnoreCase);
                }
            }
            if(r.Trigger=="audio") {
                var reading=audio[r.Process];
                if(processes[r.Process]!=null) load.Fill(processes[r.Process],f);
                if(audioError==null && reading.Sessions.Count>0) {
                    f.peak=reading.Peak;
                    f.active=reading.Active; f.inactive=reading.Sessions.Count-reading.Active;
                    f.audio=reading.Active>0?"active":"inactive";
                }
            }
            return f;
        }
        delegate bool WindowCallback(IntPtr hwnd,IntPtr param);
        [DllImport("user32.dll",SetLastError=true)] static extern bool EnumWindows(WindowCallback callback,IntPtr param);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
        readonly uint ownPid;
        readonly Media media = new Media();
        readonly Dictionary<string,uint[]> processes=new Dictionary<string,uint[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Audio.Reading> audio=new Dictionary<string,Audio.Reading>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> titles=new List<string>();
        string state;
        Exception mediaError, audioError, windowError;
        long retryMedia;
        public Sensors() { using(var p=Process.GetCurrentProcess()) ownPid=(uint)p.Id; }
        static uint[] Find(string name) {
            var found=Process.GetProcessesByName(name);
            try { return found.Select(p=>(uint)p.Id).ToArray(); }
            finally { foreach(var p in found) p.Dispose(); }
        }
        void ReadTitles(CancellationToken token) {
            var buf=new StringBuilder(32768);
            bool ok=EnumWindows(delegate(IntPtr h, IntPtr unused) {
                if(token.IsCancellationRequested) return false;
                uint pid;
                GetWindowThreadProcessId(h,out pid);
                if(pid!=ownPid && IsWindowVisible(h) && GetWindowText(h,buf,buf.Capacity)>0) titles.Add(buf.ToString());
                return true;
            },IntPtr.Zero);
            token.ThrowIfCancellationRequested();
            if(!ok) throw new InvalidOperationException();
        }
        public void Refresh(Rule[] rules,long now,CancellationToken token) {
            processes.Clear(); audio.Clear(); titles.Clear();
            audioError=windowError=null;
            var targets=new Dictionary<uint,Audio.Reading>();
            foreach(var r in rules) {
                token.ThrowIfCancellationRequested();
                if(r.Process==null) continue;
                if(!processes.ContainsKey(r.Process)) {
                    try { processes[r.Process]=Find(r.Process); }
                    catch(Exception) { processes[r.Process]=null; }
                }
                if(r.Trigger!="audio" || audio.ContainsKey(r.Process)) continue;
                var reading=audio[r.Process]=new Audio.Reading();
                if(processes[r.Process]!=null) foreach(var pid in processes[r.Process]) targets[pid]=reading;
            }
            if(rules.Any(r=>r.Trigger=="media" || r.Trigger=="audio") && now>=retryMedia) {
                try {
                    playback=null; source=null; state="none";
                    var current=media.Current(token);
                    if(current!=null) {
                        var session=new VideoSession(media,current,token);
                        playback=session.Sample(); source=session.Source;
                        state=playback.State.ToLowerInvariant();
                    }
                    mediaError=null;
                }
                catch(Exception e) { mediaError=e; retryMedia=now+5000; }
            }
            token.ThrowIfCancellationRequested();
            if(rules.Any(r=>r.Trigger=="window")) {
                try { ReadTitles(token); }
                catch(Exception e) { windowError=e; }
            }
            if(targets.Count>0) {
                load.Sample(targets.Keys,now);
                try { Audio.Sample(targets); }
                catch(Exception e) { audioError=e; }
            }
        }
        public Observation Read(Rule r,CancellationToken token) {
            if(r.Process!=null && processes[r.Process]==null) throw new InvalidOperationException();
            switch(r.Trigger) {
                case "audio":
                    if(processes[r.Process].Length==0) return new Observation(false,"等待进程");
                    if(audioError!=null) throw audioError;
                    var a=audio[r.Process];
                    if(a.Sessions.Count==0) return new Observation(false,"等待音频会话");
                    return new Observation(a.Peak<r.Threshold,"峰值 "+a.Peak.ToString("0.000000"),a.Identity);
                case "process":
                    bool exists=processes[r.Process].Length>0;
                    return new Observation(exists==r.Exists,exists?"存在":"不存在");
                case "media":
                    if(mediaError!=null) throw mediaError;
                    string label=state=="playing"?"播放中":state=="paused"?"暂停":state=="stopped"?"停止":state=="none"?"无会话":"其他状态";
                    return new Observation(state==r.State,label);
                default:
                    if(windowError!=null) throw windowError;
                    var timer=Stopwatch.StartNew();
                    foreach(string s in titles) {
                        token.ThrowIfCancellationRequested();
                        if(timer.ElapsedMilliseconds>120) throw new TimeoutException();
                        if(r.Pattern.IsMatch(s)) return new Observation(true,"已匹配");
                    }
                    return new Observation(false,"未匹配");
            }
        }
    }
}
