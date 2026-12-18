using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LocalWatch {
    static class Program {
        [STAThread]
        static void Main(string[] args) {
            if(Site.RunReport.IsCommand(args))Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalWatch");
            Run(args,dir,@"Local\LocalWatch_3C991878_01");
        }
        internal static void Run(string[] args,string dir,string mutexName) {
            var report=Site.RunReport.IsCommand(args)?new Site.RunReport(Path.Combine(dir,"site")):null;
            if(report!=null)Environment.ExitCode=2;
            try {
                bool first;
                using(var singleton=new Mutex(true,mutexName,out first)) {
                    if(!first) {
                        if(report!=null)StartupFailure(report,dir,"ALREADY_RUNNING");
                        else MessageBox.Show("工具已运行，请双击托盘图标打开面板。","本地看门狗");
                        return;
                    }
                    using(var form=new Dashboard(dir)) {
                        form.Opacity=0;form.StartArgs=args;form.CommandReport=report;
                        Application.Run(form);
                    }
                }
            } catch(Exception e) {
                if(report!=null)StartupFailure(report,dir,"STARTUP_ERROR");
                else MessageBox.Show("程序异常，已停止。"+Environment.NewLine+e.Message,"本地看门狗");
            } finally {
                if(report!=null && !report.Done)StartupFailure(report,dir,"UNEXPECTED_EXIT");
            }
        }
        internal static void StartupFailure(Site.RunReport report,string dir,string reason) {
            Environment.ExitCode=report.Complete("FAILED",reason,msg=>Console.Error.WriteLine(msg));
            try {new Log(dir).Write("命令行启动失败 · "+reason+" · "+report.Id);}
            catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name);}
        }
    }
}
