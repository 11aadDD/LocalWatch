using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalWatch {
    sealed class VideoPane : Panel {
        readonly Label source,progress;
        readonly CheckBox hide,quiet;
        readonly ComboBox windows;
        readonly Button detect;
        VideoSession session;
        bool busy;
        public VideoPane() {
            BackColor=Color.White;
            Bounds=new Rectangle(24,100,850,337);
            Style.Text(this,"视频连播",18,10,145,40,14,true,Style.Ink);
            Style.Text(this,"先播放视频，核对系统当前媒体来源，再点右上角的启动。",152,13,536,36,9.5f,false,Style.Muted);
            detect=Style.Button(this,"重新检测",698,15,134,Detect,true);
            source=Style.Text(this,"",19,58,810,30,10,true,Style.Ink);
            progress=Style.Text(this,"",19,90,810,32,10,true,Style.Teal);
            Style.Text(this,"窗口与声音",18,137,134,30,10,true,Style.Ink);
            windows=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(151,138,680,30),MaxDropDownItems=10};
            Controls.Add(windows);
            hide=new CheckBox {Text="隐藏所选窗口",Bounds=new Rectangle(151,178,179,34)};
            quiet=new CheckBox {Text="静音同名进程（可能影响其他标签页和窗口）",Bounds=new Rectangle(342,178,487,34)};
            Controls.Add(hide); Controls.Add(quiet);
            Style.Text(this,"窗口仅用于隐藏与静音。请确认媒体来源与窗口对应，并只保留一个正在播放的标签页。",19,220,814,30,9.5f,false,Style.Muted);
            Style.Text(this,"连播需要系统媒体进度和“下一条”控制。中途暂停不会触发，网页自行连播时会继续监测。",19,252,814,30,9.5f,false,Style.Muted);
            Style.Text(this,"暂停、停止或急停会尝试恢复窗口和声音。关闭本面板可将工具收至托盘。",19,284,814,30,9.5f,false,Style.Muted);
        }
        public bool Ready { get { return !busy && session!=null && (!(hide.Checked||quiet.Checked) || windows.SelectedIndex>0); } }
        public void UpdateState(bool editable,IRun runner) {
            bool enabled=editable && !busy;
            windows.Enabled=hide.Enabled=quiet.Enabled=detect.Enabled=enabled;
            if(runner!=null) progress.Text=runner.Detail(null);
        }
        public VideoRun Create(int poll,Log log) {
            return new VideoRun(session,windows.SelectedItem as WindowChoice,hide.Checked,quiet.Checked,poll,log);
        }
        public async void Detect() {
            if(busy) return;
            busy=true; session=null;
            UpdateState(true,null);
            source.Text="检测系统当前媒体会话…";
            progress.Text="";
            try {
                windows.Items.Clear();
                windows.Items.Add("可选 · 如需隐藏或静音，请在此选取播放窗口");
                windows.Items.AddRange(WindowChoice.Enumerate());
                windows.SelectedIndex=0;
                var result=await Task.Run(()=>{
                    var s=new VideoSession(CancellationToken.None);
                    return Tuple.Create(s,s.Sample());
                });
                if(IsDisposed) return;
                session=result.Item1;
                source.Text="当前媒体来源    "+session.Source;
                progress.Text=result.Item2.Description;
            } catch(Exception e) {
                if(IsDisposed) return;
                source.Text=e is VideoProblem ? e.Message : "无法获取媒体会话，请检查系统版本和权限";
                progress.Text="播放目标视频后，请点击重新检测";
            } finally { busy=false; }
        }
    }
}
