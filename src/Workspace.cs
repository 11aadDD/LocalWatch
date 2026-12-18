using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace LocalWatch.Site {
    internal static class PaintKit {
        public static readonly Color Navy=Color.FromArgb(20,38,58), Ink=Color.FromArgb(28,50,73),
            Paper=Color.FromArgb(244,247,250), Line=Color.FromArgb(221,230,237), Gray=Color.FromArgb(86,108,130),
            Green=Color.FromArgb(0,116,105), Mint=Color.FromArgb(218,246,238), Amber=Color.FromArgb(161,86,7);
        public static GraphicsPath Round(Rectangle r,int rad) {
            var p=new GraphicsPath();
            int d=Math.Min(Math.Min(r.Height,r.Width),rad*2);
            if(d<2) {p.AddRectangle(r);return p;}
            p.AddArc(r.X,r.Y,d,d,180,90); p.AddArc(r.Right-d,r.Y,d,d,270,90);
            p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.Left,r.Bottom-d,d,d,90,90);p.CloseFigure();
            return p;
        }
        public static Font Face(float size,bool bold=false) {return new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular);}
    }
    internal sealed class Surface:Panel {
        public Surface() {DoubleBuffered=true; BackColor=Color.White;}
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Parent.BackColor);
            using(var p=PaintKit.Round(new Rectangle(0,0,Width-1,Height-1),12))
            using(var line=new Pen(PaintKit.Line))
            using(var fill=new SolidBrush(BackColor)) {g.FillPath(fill,p);g.DrawPath(line,p);}
        }
    }
    internal sealed class Meter:Control {
        double value;
        public double Value {get{return value;}set{this.value=Math.Max(0,Math.Min(1,value));Invalidate();}}
        public Meter() {DoubleBuffered=true;ForeColor=PaintKit.Green;BackColor=Color.White;}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var path=PaintKit.Round(new Rectangle(0,0,Width-1,Height-1),6))
            using(var bg=new SolidBrush(Color.FromArgb(231,238,242))) g.FillPath(bg,path);
            int n=(int)Math.Round((Width-1)*value);
            if(n>0) using(var path=PaintKit.Round(new Rectangle(0,0,n,Height-1),6))
            using(var fill=new SolidBrush(ForeColor)) g.FillPath(fill,path);
        }
    }
    internal sealed class UiButton:Button {
        public string Glyph="";
        public int Kind;
        public bool Selected;
        bool over;
        public UiButton() {
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;UseMnemonic=false;
        }
        protected override void OnMouseEnter(EventArgs e) {base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e);over=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;g.Clear(Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
            Color bg=Color.White,fg=PaintKit.Ink;
            if(Kind==1) {bg=over?Color.FromArgb(0,95,89):PaintKit.Green;fg=Color.White;}
            if(Kind==2) {bg=Selected?Color.FromArgb(35,73,89):over?Color.FromArgb(34,57,78):PaintKit.Navy;fg=Selected?Color.FromArgb(131,240,211):Color.FromArgb(211,225,238);}
            if(Kind==3) {bg=over?PaintKit.Mint:Parent.BackColor;fg=PaintKit.Green;}
            if(Kind==4) fg=Color.FromArgb(181,60,62);
            if((Kind==0||Kind==4)&&over) bg=PaintKit.Paper;
            if(!Enabled) {bg=Kind==2?PaintKit.Navy:Color.FromArgb(242,245,248);fg=Color.FromArgb(139,157,171);}
            using(var p=PaintKit.Round(new Rectangle(0,0,Width-1,Height-1),8))
            using(var b=new SolidBrush(bg))
            using(var line=new Pen(Kind==0||Kind==4?PaintKit.Line:bg)){
                g.FillPath(b,p); g.DrawPath(line,p);
            }
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
            int w=TextRenderer.MeasureText(g,Text,Font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width;
            int gap=Glyph==""?0:(int)(Font.GetHeight(g)*1.35);
            int x=Kind==2?Height/3:Math.Max(4,(Width-w-gap)/2);
            if(gap>0) using(var iconFont=new Font("Segoe MDL2 Assets",Font.Size+1.8f)) {
                TextRenderer.DrawText(g,Glyph,iconFont,new Rectangle(x,0,gap,Height),fg,flags);
            }
            TextRenderer.DrawText(g,Text,Font,new Rectangle(x+gap,0,Math.Max(1,Width-x-gap-3),Height),fg,flags);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,new Rectangle(4,4,Width-8,Height-8),fg,bg);
        }
    }

    internal sealed partial class SiteWindow {
        const AnchorStyles Wide=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
        const AnchorStyles All=Wide|AnchorStyles.Bottom;
        const AnchorStyles Floor=AnchorStyles.Bottom|AnchorStyles.Left;
        const AnchorStyles RightTop=AnchorStyles.Top|AnchorStyles.Right;
        readonly Panel[] pages=new Panel[12];
        readonly UiButton[] links=new UiButton[7];
        readonly string[] titles={"任务进度","播放窗口","高级设置","运行记录","使用帮助","首页","我的课程","确认课程","本次结果","登录学习通","设置","正在准备"};
        readonly int[] destinations={5,6,0,1,3,10,4};
        readonly string[] glyphs={"\uE80F","\uE8F1","\uE9D5","\uE714","\uE81C","\uE713","\uE897"};
        Surface overview,blank,jobs;
        Label heading,lamp,summary,detail,count,timeLabel,pathText,selectedText,queueTitle,mini;
        Meter total,video;
        UiButton run,pause,stop,scan,choose,select,readNow,editFile;
        TextBox config;
        ListBox notes,allLogs;
        ListView queue;
        Panel dock;
        CheckBox mute;
        UiButton rateBtn;
        int rateIndex;
        double playRate=1.0;
        Panel canvas;
        readonly List<UiButton> idleButtons=new List<UiButton>();
        static T Place<T>(Control parent,T item,int x,int y,int w,int h,AnchorStyles anchor=AnchorStyles.Left|AnchorStyles.Top) where T:Control {
            item.SetBounds(x,y,w,h);parent.Controls.Add(item);item.Anchor=anchor;return item;
        }
        Label L(Control p,string text,int x,int y,int w,int h,float size=10,bool bold=false,Color? color=null,AnchorStyles a=AnchorStyles.Top|AnchorStyles.Left) {
            return Place(p,new Label {Text=text,AutoEllipsis=true,UseMnemonic=false,BackColor=p.BackColor,ForeColor=color??PaintKit.Ink,
                TextAlign=ContentAlignment.MiddleLeft,Font=PaintKit.Face(size,bold)},x,y,w,h,a);
        }
        UiButton B(Control p,string text,string glyph,int x,int y,int w,Action click,int kind=0,int h=39,AnchorStyles a=AnchorStyles.Top|AnchorStyles.Left) {
            var btn=Place(p,new UiButton {Kind=kind,Glyph=glyph,Text=text,Font=PaintKit.Face(kind==2?10.5f:9.75f,kind==1)},x,y,w,h,a);
            btn.Click+=(s,e)=>click();return btn;
        }
        void BuildUi(){
            SuspendLayout();
            Text="LocalWatch  ·  任务助手";Font=PaintKit.Face(10);BackColor=PaintKit.Paper;ForeColor=PaintKit.Ink;
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(1120,728);MinimumSize=new Size(1040,730);
            StartPosition=FormStartPosition.CenterScreen;
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            canvas=Place(this,new Panel {BackColor=PaintKit.Paper},0,0,1120,728,All);
            var nav=Place(canvas,new Panel {BackColor=PaintKit.Navy},0,0,194,728,AnchorStyles.Top|Floor);
            Place(nav,new PictureBox{Image=Icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom},19,25,36,36);
            L(nav,"LocalWatch",63,22,128,40,13,true,Color.White);
            L(nav,"工作区",25,94,140,26,9,false,Color.FromArgb(138,163,188));
            for(int i=0;i<links.Length;i++){
                int page=destinations[i];
                links[i]=B(nav,titles[page],glyphs[i],13,126+i*49,168,()=>NavigateUi(page),2,42);
            }
            B(nav,"收至托盘","\uE921",13,537,168,ToTray,2,38,Floor);
            B(nav,"退出程序","\uE7E8",13,583,168,()=>ExitRequested(),2,38,Floor);
            L(nav,"全局急停",25,646,132,24,9,false,Color.FromArgb(162,187,207),Floor);
            L(nav,registered?"Ctrl + Alt + F9":"热键被占用",25,672,160,29,10,true,Color.White,Floor);
            heading=L(canvas,"任务面板",222,17,360,48,19,true);
            lamp=L(canvas,"",687,25,183,32,10,true,PaintKit.Green,RightTop);
            lamp.TextAlign=ContentAlignment.MiddleCenter;
            account=B(canvas,"未登录","\uE77B",886,22,205,OpenAccount,0,38,RightTop);
            for(int i=0;i<pages.Length;i++) pages[i]=Place(canvas,new Panel{BackColor=PaintKit.Paper,Visible=false},222,82,870,620,All);
            var home=pages[0];
            overview=Place(home,new Surface(),0,0,870,173,Wide);
            summary=L(overview,"还没有正在运行的课程",22,14,548,31,13,true,null,Wide);
            detail=L(overview,"从「我的课程」选择课程并确认开始。",22,48,536,25,9.5f,false,PaintKit.Gray,Wide);
            count=L(overview,"0 / 0",646,11,198,38,16,true,PaintKit.Green,RightTop);
            count.TextAlign=ContentAlignment.MiddleRight;
            timeLabel=L(overview,"视频进度  — / —",570,48,274,25,9.5f,false,PaintKit.Gray,RightTop);
            timeLabel.TextAlign=ContentAlignment.MiddleRight;
            total=Place(overview,new Meter(),23,85,822,8,Wide);
            run=B(overview,"开始任务","\uE768",22,111,143,StartRun,1);
            pause=B(overview,"暂停","\uE769",175,111,106,Toggle);
            stop=B(overview,"停止","\uE71A",291,111,106,Stop,4);
            scan=B(overview,"选择课程","\uE8F1",701,111,144,ShowCourses,0,39,RightTop);
            jobs=Place(home,new Surface(),0,189,870,257,All);
            queueTitle=L(jobs,"视频队列",21,10,390,34,11,true);
            B(jobs,"播放窗口","",720,10,128,()=>Go(1),3,32,RightTop);
            queue=Place(jobs,new ListView{View=View.Details,MultiSelect=false,FullRowSelect=true,HeaderStyle=ColumnHeaderStyle.Nonclickable,
                BorderStyle=BorderStyle.None,HideSelection=false,ShowItemToolTips=true,Font=PaintKit.Face(10),ForeColor=PaintKit.Ink},22,53,824,186,All);
            queue.SmallImageList=new ImageList{ImageSize=new Size(1,32)};
            foreach(string col in new[]{"序号","章节","视频","页码","状态"}) queue.Columns.Add(col);
            queue.Resize+=(s,e)=>FitColumns();
            blank=Place(home,new Surface(),0,189,870,257,All);
            L(blank,"你的任务进度会显示在这里",26,43,740,42,15,true);
            L(blank,"选择一门课程后，先核对视频数量，再决定是否开始。",27,95,740,32,10,false,PaintKit.Gray);
            idleButtons.Add(B(blank,"我的课程","\uE8F1",26,156,152,ShowCourses,1,42));
            Surface logs=Place(home,new Surface(),0,462,870,158,Floor|AnchorStyles.Right);
            L(logs,"最近记录",21,9,180,32,11,true);
            B(logs,"全部记录  ›","",726,8,120,()=>Go(3),3,32,RightTop);
            notes=Place(logs,new ListBox{BorderStyle=BorderStyle.None,ForeColor=PaintKit.Gray,IntegralHeight=false,Font=PaintKit.Face(9.5f),HorizontalScrollbar=true},23,48,820,97,All);
            var watch=pages[1];
            var top=Place(watch,new Surface(),0,0,870,106,Wide);
            mini=L(top,"选择课程后，在确认页点击开始。",19,10,535,30,10,true,null,Wide);
            video=Place(top,new Meter(),20,48,820,7,Wide);
            mute=Place(top,new CheckBox{Text="窗口静音",BackColor=Color.White,Checked=false},710,11,132,28,RightTop);
            rateBtn=B(top,"倍速 1.0×","",574,12,120,CycleRate,3,26,RightTop);
            rateBtn.AccessibleName="倍速";
            mute.CheckedChanged+=(s,e)=>ApplyMute();
            B(top,"返回任务进度","\uE72B",14,61,155,()=>Go(0),3,35);
            B(top,"暂停 / 继续","",623,61,116,Toggle,0,34,RightTop);
            B(top,"停止","",747,61,96,Stop,4,34,RightTop);
            dock=Place(watch,new Panel{BackColor=Color.White},0,120,870,500,All);
            var intro=L(dock,"启动任务后，将在这里打开独立播放窗口。",15,15,840,470,11,false,PaintKit.Gray,All);
            intro.TextAlign=ContentAlignment.MiddleCenter;
            BuildWizard();
            var setup=Place(pages[2],new Surface(),0,0,870,620,All);
            L(setup,"站点配置",23,14,260,33,12,true);
            B(setup,"收起高级设置","",692,12,150,()=>Go(10),3,33,RightTop);
            pathText=L(setup,"",23,53,820,28,9.5f,false,PaintKit.Gray,Wide);
            select=B(setup,"导入配置","\uE8E5",22,94,135,Import);
            choose=B(setup,"选择目录","\uE8B7",167,94,135,Choose);
            editFile=B(setup,"导出配置","\uE74E",312,94,135,Export);
            readNow=B(setup,"读取清单","\uE72C",704,94,143,()=>{selected=null;LoadPlan();},1,39,RightTop);
            selectedText=L(setup,"",23,154,816,34,10,true,null,Wide);
            config=Place(setup,new TextBox{Font=new Font(FontFamily.GenericMonospace,10),Multiline=true,ScrollBars=ScrollBars.Both,
                AcceptsReturn=true,WordWrap=false,MaxLength=32768,Text=Options.Example(),BorderStyle=BorderStyle.FixedSingle},23,199,823,345,All);
            L(setup,"只接受不含登录凭据的配置。修改后请导出保存。",176,559,650,39,9.5f,false,PaintKit.Gray,Floor);
            var records=Place(pages[3],new Surface(),0,0,870,620,All);
            L(records,"本次运行",22,15,320,36,12,true);
            B(records,"打开日志目录","\uE8B7",666,15,178,OpenRecords,0,37,RightTop);
            allLogs=Place(records,new ListBox{BorderStyle=BorderStyle.None,HorizontalScrollbar=true,Font=PaintKit.Face(10),
                ForeColor=PaintKit.Ink,IntegralHeight=false},24,73,818,519,All);
            var guide=Place(pages[4],new Surface(),0,0,870,620,All);
            string[,] steps={{"登录或打开本地课程","点击首页的「登录学习通」，在官方页面自行登录。也可以打开本地课程。"},
                {"选择课程","点击「读取我的课程」同步学习通在线课程，或用「打开本地课程」选择自己的课程文件夹。"},
                {"核对视频数量","确认页列出视频、文档、测验和其他内容。只有视频会进入队列。"},
                {"开始与暂停","运行时可能滚动、翻页或尝试恢复播放。暂停任务可以停止调度，页面媒体仍可能播放。"},
                {"查看本次结果","本地观察到片尾不能证明平台记分。遇到验证时，请在官方页面人工处理。"},
                {"更换账号","先从右上角退出，再登录新账号。本机的最近课程和完成记录会按使用空间隔离。"}};
            for(int i=0;i<6;i++){
                int y=19+i*84;
                var num=L(guide,(i+1).ToString("00"),24,y+9,46,42,11,true,PaintKit.Green);
                num.BackColor=PaintKit.Mint;num.TextAlign=ContentAlignment.MiddleCenter;
                L(guide,steps[i,0],88,y,742,29,11,true,null,Wide);
                L(guide,steps[i,1],88,y+28,742,45,9.5f,false,PaintKit.Gray,Wide);
            }
            B(guide,"设置","\uE713",175,552,139,()=>Go(10),0,41,Floor);
            B(guide,"作者的话","",325,552,139,OpenAuthor,0,41,Floor);
            L(guide,"LocalWatch  "+RunReport.Version,590,554,245,37,9,false,PaintKit.Gray,AnchorStyles.Right|AnchorStyles.Bottom).TextAlign=ContentAlignment.MiddleRight;
            config.TextChanged+=(s,e)=>{ if(!loading) InvalidatePlan("配置已修改"); };
            Go(5);FitColumns();ResumeLayout(true);
        }
        void FitColumns(){
            if(queue.Columns.Count!=5) return;
            int w=Math.Max(580,queue.ClientSize.Width-24);
            int[] widths={w*8/100,w*26/100,w*39/100,w*9/100,w*18/100};
            for(int i=0;i<5;i++) queue.Columns[i].Width=widths[i];
        }
        void Go(int page) {
            CurrentPage=page;
            if(page==5)UpdateHome();
            heading.Text=titles[page];
            int section=page==2?10:page==7?6:page==8?0:page==9?5:page;
            for(int i=0;i<links.Length;i++) {
                links[i].Selected=destinations[i]==section;links[i].Invalidate();
            }
            for(int i=0;i<pages.Length;i++)pages[i].Visible=page==i;
            if(page!=0 && page!=1 && page!=11 && !Busy)lamp.Visible=false;
            else lamp.Visible=true;
        }
        void LampText(string text,Color color) {
            lamp.Text="●   "+text;lamp.ForeColor=color;
            lamp.BackColor=color==PaintKit.Amber?Color.FromArgb(255,241,218):color==PaintKit.Gray?Color.FromArgb(229,236,243):PaintKit.Mint;
        }
    }
}
