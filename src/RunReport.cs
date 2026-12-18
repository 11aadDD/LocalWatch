using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace LocalWatch.Site {
    // A command owns its report even when startup fails before a catalog or journal exists.
    internal sealed class RunReport {
        readonly DateTimeOffset started=DateTimeOffset.Now;
        readonly string folder;
        public readonly string Id=Guid.NewGuid().ToString("N");
        public int? Total;
        public bool Done {get;private set;}
        public string Result {get;private set;}
        public string Reason {get;private set;}
        public string FileName {get;private set;}
        public static readonly string Version=((AssemblyInformationalVersionAttribute)
            Attribute.GetCustomAttribute(typeof(RunReport).Assembly,typeof(AssemblyInformationalVersionAttribute))).InformationalVersion;
        public RunReport(string path){folder=path;}
        public static bool IsCommand(string[] args) {
            return args!=null && args.Length>0 && String.Equals(args[0],"site",StringComparison.OrdinalIgnoreCase);
        }
        public static int Code(string result) {
            switch(result) {
                case "SUCCESS": case "NO_TASKS": return 0;
                case "PARTIAL_SUCCESS": return 1;
                case "STOPPED": return 3;
                case "NEEDS_ATTENTION": return 4;
                default: return 2;
            }
        }
        public int Complete(string result,string reason,Action<string> warn,Options o=null,Journal history=null) {
            if(Done)return Code(Result);
            Done=true; Result=result; Reason=reason;
            int completed=history==null?0:history.Completed, skipped=history==null?0:history.Skipped;
            int failed=history==null?0:history.Failed;
            var ended=DateTimeOffset.Now;
            // Only stable reason codes are persisted. Never write exception bodies, URLs or config.
            try {
                FileName=Path.Combine(folder,"summary-"+ended.ToString("yyyyMMdd-HHmmss")+"-"+Id+".json");
                Json.Save(FileName,new {
                    runId=Id,appVersion=Version,courseId=o==null?null:o.courseId,clazzId=o==null?null:o.clazzId,
                    result=result,stopReason=reason,startedAt=started.ToString("o"),endedAt=ended.ToString("o"),
                    seconds=Math.Max(0,(int)(ended-started).TotalSeconds),total=Total,completed=completed,
                    skipped=skipped,failed=failed,remaining=Total-completed-skipped-failed,
                    needsAttention=result=="NEEDS_ATTENTION",failures=history==null?new object[0]:history.Failures
                });
            } catch(Exception ex) {
                Result="FAILED"; Reason="SUMMARY_WRITE_ERROR";
                warn("摘要写入失败，请检查磁盘和目录权限。"+ex.GetType().Name);
            }
            return Code(Result);
        }
    }

    // Losing the race cancels our wait only. Observe late faults without publishing a late result.
    internal static class Pending {
        static void Observe(Task task) {
            task.ContinueWith(t=>{var ignored=t.Exception;},CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        public static async Task Wait(Task op,CancellationToken ct,int milliseconds=12000) {
            using(var timer=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                var delay=Task.Delay(milliseconds,timer.Token);
                if(await Task.WhenAny(op,delay)!=op) {
                    Observe(op);ct.ThrowIfCancellationRequested();
                    throw new SiteProblem("浏览组件响应超时，请检查运行环境。","BROWSER_TIMEOUT");
                }
                timer.Cancel();
                await op;ct.ThrowIfCancellationRequested();
            }
        }
    }
}

