using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;

namespace LocalWatch {
    // Use the English counter path even on a localized system. A missing counter stays null.
    sealed class LoadMeter : IDisposable {
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhOpenQuery(string data,IntPtr user,out IntPtr q);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr q,string path,IntPtr user,out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr c,uint format,ref uint bytes,out uint count,IntPtr buffer);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr q);
        [StructLayout(LayoutKind.Sequential)] struct Value { public uint status; public double number; }
        [StructLayout(LayoutKind.Sequential)] struct Item { public IntPtr name; public Value value; }
        IntPtr query,counter;
        readonly Dictionary<uint,double> gpu=new Dictionary<uint,double>();
        Dictionary<uint,double> previous=new Dictionary<uint,double>(),cpu=new Dictionary<uint,double>();
        long last=-1;
        long retry;
        bool primed;
        public void Dispose() {
            if(query!=IntPtr.Zero) PdhCloseQuery(query);
            query=counter=IntPtr.Zero;
            primed=false;
        }
        void ReadGpu(long now,HashSet<uint> wanted) {
            gpu.Clear();
            if(now<retry) return;
            if(query==IntPtr.Zero) {
                if(PdhOpenQuery(null,IntPtr.Zero,out query)!=0 ||
                    PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out counter)!=0)
                    throw new InvalidOperationException();
            }
            if(PdhCollectQueryData(query)!=0) throw new InvalidOperationException();
            if(!primed) { primed=true; return; }
            uint size=0,n;
            PdhGetFormattedCounterArray(counter,0x200,ref size,out n,IntPtr.Zero);
            if(size==0 || size>33554432) return;
            IntPtr buf=Marshal.AllocHGlobal((int)size);
            try {
                uint supplied=size;
                if(PdhGetFormattedCounterArray(counter,0x200,ref supplied,out n,buf)!=0) return;
                int stride=Marshal.SizeOf(typeof(Item));
                if(n>size/stride) return;
                for(int i=0;i<n;i++) {
                    var item=(Item)Marshal.PtrToStructure(IntPtr.Add(buf,i*stride),typeof(Item));
                    if(item.value.status>1 || item.name==IntPtr.Zero) continue;
                    var name=Marshal.PtrToStringUni(item.name);
                    var match=Regex.Match(name,@"^pid_(\d+)_",RegexOptions.IgnoreCase);
                    uint id;
                    if(!match.Success || !UInt32.TryParse(match.Groups[1].Value,out id) || !wanted.Contains(id)) continue;
                    double v=item.value.number;
                    if(v>=0 && v<=100 && (!gpu.ContainsKey(id)||v>gpu[id])) gpu[id]=v;
                }
            } finally { Marshal.FreeHGlobal(buf); }
        }
        public void Sample(IEnumerable<uint> ids,long now) {
            var wanted=new HashSet<uint>(ids);
            var current=new Dictionary<uint,double>();
            cpu.Clear();
            foreach(uint id in wanted) {
                try {
                    using(var p=Process.GetProcessById((int)id)) {
                        double ms=p.TotalProcessorTime.TotalMilliseconds;
                        double old;
                        if(now>last && previous.TryGetValue(id,out old) && ms>=old)
                            cpu[id]=Math.Min(100,100*(ms-old)/((now-last)*Environment.ProcessorCount));
                        current[id]=ms;
                    }
                } catch(Exception) { }
            }
            previous=current; last=now;
            try { ReadGpu(now,wanted); } catch(Exception) { Dispose(); gpu.Clear(); retry=now+30000; }
        }
        public void Fill(uint[] ids,Signals f) {
            if(ids.Length>0 && ids.All(cpu.ContainsKey)) f.cpu=Math.Round(Math.Min(100,ids.Sum(id=>cpu[id])),3);
            if(ids.Any(gpu.ContainsKey)) f.gpu=Math.Round(ids.Where(gpu.ContainsKey).Max(id=>gpu[id]),3);
        }
    }

    sealed class Signals {
        public string media="none",audio="missing";
        public bool? sourceMatch {get;set;}
        public bool? exists {get;set;}
        public bool? titleMatch {get;set;}
        public int? active {get;set;}
        public int? inactive {get;set;}
        public double? position {get;set;}
        public double? duration {get;set;}
        public double? peak {get;set;}
        public double? cpu {get;set;}
        public double? gpu {get;set;}
        public double? cpuDrop {get;set;}
        public double? gpuDrop {get;set;}
        public double? peakDrop {get;set;}
        public bool AtEnd() {
            return position.HasValue && duration.HasValue && new Playback{Position=position.Value,Duration=duration.Value}.AtEnd;
        }
    }

    // End confidence is a deterministic evidence score, not a fitted probability.
    sealed class Fusion {
        readonly Rule r;
        readonly int gap;
        readonly Queue<bool> votes=new Queue<bool>();
        Signals before;
        long last=-1,silent=-1;
        string identity;
        public int Score {get;private set;}
        public int Yes {get {return votes.Count(x=>x);} }
        public long SilenceMs {get;private set;}
        public string Why {get;private set;}
        public Fusion(Rule rule,int poll) { r=rule; gap=Math.Max(500,poll*2+100); }
        public void Reset() { before=null; Clear(); last=-1; Score=0; }
        void Clear() { silent=-1; SilenceMs=0; votes.Clear(); }
        bool No(string reason) { Why=reason; return false; }
        int Evidence(Signals f) {
            f.cpuDrop=before.cpu-f.cpu;
            f.gpuDrop=before.gpu-f.gpu;
            f.peakDrop=before.peak-f.peak;
            int score=(f.media=="stopped"?35:30)+35;
            if(f.audio=="inactive") score+=before.audio=="active"?12:7;
            if(f.peakDrop>=r.Threshold) score+=8;
            if(f.cpuDrop>=0.5 && f.cpu<=before.cpu*0.65) score+=5;
            if(f.gpuDrop>=1.0 && f.gpu<=before.gpu*0.65) score+=5;
            return score;
        }
        public bool Check(Signals f,string key,long now) {
            if(identity!=key || last<0 || now-last>gap) Reset();
            identity=key; last=now; Score=0;
            if(f.sourceMatch!=true || f.media=="none" || !f.peak.HasValue) {
                Reset();
                return No(f.media=="none"?"unknown_no_media":f.sourceMatch!=true?"unknown_source":"unknown_audio");
            }
            if(f.media=="playing") {
                before=f; Clear();
                return No("playing");
            }
            if(f.media!="paused" && f.media!="stopped") { Reset(); return No("unknown_media"); }
            if(before==null) return No("unknown_no_playback");
            bool near=f.AtEnd() && before.duration.HasValue && Math.Abs(before.duration.Value-f.duration.Value)<0.5;
            if(!near) { Reset(); return No("unknown_not_at_end"); }
            if(f.peak>=r.Threshold) { Clear(); return No("audible"); }
            if(silent<0) silent=now;
            SilenceMs=now-silent;
            Score=Evidence(f);
            bool good=Score>=r.MinScore;
            votes.Enqueue(good);
            if(votes.Count>r.Samples) votes.Dequeue();
            if(!good) return No("unknown_score");
            if(SilenceMs<r.HoldMs) return No("waiting_silence");
            if(votes.Count<r.Samples || Yes<r.Votes) return No("waiting_votes");
            Why="confirmed"; return true;
        }
        public bool StillValid(Signals f,string key,long now) {
            if(identity!=key || last<0 || now-last>gap || before==null || !f.peak.HasValue ||
               f.peak>=r.Threshold || f.sourceMatch!=true || !f.AtEnd() ||
               (f.media!="paused" && f.media!="stopped") ||
               !before.duration.HasValue || Math.Abs(before.duration.Value-f.duration.Value)>=0.5) return false;
            Score=Evidence(f);
            return Score>=r.MinScore;
        }
    }
}
