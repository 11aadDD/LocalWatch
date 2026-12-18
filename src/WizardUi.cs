using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LocalWatch.Site {
    // Vector artwork scales with the form's DPI without external fonts or image files.
    internal sealed class CourseArt:Control {
        public CourseArt(){DoubleBuffered=true;BackColor=Color.FromArgb(231,246,243);}
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(Width/300f,Height/240f);
            using(var sun=new SolidBrush(Color.FromArgb(255,187,82)))
            using(var shade=new SolidBrush(Color.FromArgb(197,229,224)))
            using(var sea=new SolidBrush(PaintKit.Green))
            using(var ink=new SolidBrush(PaintKit.Navy))
            using(var aqua=new SolidBrush(Color.FromArgb(69,184,161)))
            using(var pen=new Pen(PaintKit.Navy,3)){
                g.FillEllipse(shade,45,17,208,200);g.FillEllipse(sun,198,20,52,52);
                g.FillEllipse(shade,17,189,267,22);
                using(var frame=PaintKit.Round(new Rectangle(47,46,201,129),14))g.FillPath(ink,frame);
                using(var screen=PaintKit.Round(new Rectangle(56,55,183,111),8))g.FillPath(Brushes.White,screen);
                g.FillRectangle(ink,129,171,39,17);g.FillRectangle(ink,103,186,92,7);
                g.FillEllipse(sea,122,76,52,52);g.FillPolygon(Brushes.White,new[]{new Point(143,91),new Point(143,113),new Point(159,102)});
                g.FillRectangle(shade,76,143,141,4);g.FillRectangle(aqua,76,143,83,4);g.FillEllipse(sea,154,140,10,10);
                g.FillRectangle(sun,30,166,81,13);g.FillRectangle(sea,22,179,96,15);g.FillRectangle(Brushes.White,28,183,83,6);
                g.DrawLine(pen,237,172,238,117);g.FillEllipse(aqua,232,100,16,36);
                g.FillEllipse(sea,216,126,21,28);g.FillEllipse(aqua,240,128,22,29);
                g.FillPolygon(sun,new[]{new Point(214,157),new Point(261,157),new Point(254,194),new Point(221,194)});
            }
        }
    }
    internal sealed class Cover:Control {
        readonly int kind;
        public Cover(int index){kind=index;DoubleBuffered=true;}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(Width/240f,Height/120f);
            g.Clear(kind==0?Color.FromArgb(226,245,241):kind==1?Color.FromArgb(255,239,219):Color.FromArgb(230,239,252));
            using(var teal=new SolidBrush(PaintKit.Green))
            using(var gold=new SolidBrush(Color.FromArgb(244,166,67)))
            using(var blue=new SolidBrush(Color.FromArgb(62,113,170)))
            using(var pale=new SolidBrush(Color.FromArgb(102,191,174)))
            using(var line=new Pen(PaintKit.Navy,2.5f)){
                if(kind==0){
                    g.FillEllipse(pale,76,13,90,90);
                    g.FillRectangle(teal,63,39,114,61);
                    g.FillRectangle(Brushes.White,69,32,102,62);
                    g.DrawLine(line,120,34,120,98);
                    for(int i=0;i<4;i++){g.DrawLine(line,80,47+i*9,108,47+i*9);g.DrawLine(line,132,47+i*9,160,47+i*9);}
                    g.FillPolygon(gold,new[]{new Point(145,29),new Point(155,29),new Point(155,64),new Point(150,57),new Point(145,64)});
                }else if(kind==1){
                    g.FillRectangle(blue,62,27,70,70);g.FillEllipse(gold,102,15,74,74);
                    g.FillPolygon(teal,new[]{new Point(108,43),new Point(147,103),new Point(69,103)});
                    g.DrawEllipse(line,121,46,57,57);
                }else{
                    g.FillEllipse(gold,147,19,44,44);
                    g.FillPolygon(pale,new[]{new Point(17,120),new Point(85,23),new Point(171,120)});
                    g.FillPolygon(teal,new[]{new Point(69,120),new Point(143,49),new Point(229,120)});
                    g.FillPolygon(Brushes.White,new[]{new Point(66,50),new Point(85,23),new Point(110,52),new Point(87,43)});
                }
            }
        }
    }
    internal sealed partial class SiteWindow {
        UiButton account,primary,confirm,confirmLogin;
        UiButton readCoursesTop,readCoursesSide;
        Label homeTitle,homeBody,homeTag,courseIntro,reviewName,reviewDetail,resultTitle,resultNote,resultName,loginHint,waitTitle;
        Label[] reviewValues,resultValues;
        Panel courseList,loginHost;
        ListBox reviewItems;
        public int CurrentPage{get;private set;}
        public HomeMode HomeState{get;private set;}
        public IdentityState Identity{get;private set;}
        public ActivityState LampState{get;private set;}
        public string Outcome{get;private set;}
        public int CourseCount{get{return library.Count;}}
        public int VideoCount{get{return plan==null?0:plan.Count;}}
        public CourseCounts Counts{get;private set;}
        public bool CanConfirm{get{return confirm!=null && confirm.Enabled && VideoCount>0 && !Busy;}}
        UiButton Idle(UiButton b){idleButtons.Add(b);return b;}
        Label[] Stats(Control parent,int y,string[] labels){
            var values=new Label[labels.Length];
            for(int i=0;i<labels.Length;i++){
                int w=820/labels.Length;
                var box=Place(parent,new Panel{BackColor=i==0?PaintKit.Mint:PaintKit.Paper},27+w*i,y,w-10,96);
                L(box,labels[i],18,9,w-48,25,9.5f,false,PaintKit.Gray);
                values[i]=L(box,"0",16,33,w-42,52,19,true,i==0?PaintKit.Green:PaintKit.Ink);
            }
            return values;
        }
        void BuildWizard(){
            var home=pages[5];
            var banner=Place(home,new Surface(),0,0,870,330,Wide);
            homeTag=L(banner,"课程助手",33,28,480,31,10,true,PaintKit.Green);
            homeTitle=L(banner,"",30,66,490,54,21,true,null,Wide);
            homeBody=L(banner,"",34,126,475,70,10.5f,false,PaintKit.Gray,Wide);
            primary=Idle(B(banner,"登录学习通","\uE77B",33,222,188,HomeAction,1,48));
                        L(banner,"仅在官方页面登录，软件不会读取登录凭据。",34,282,491,26,9,false,PaintKit.Gray);
            Place(banner,new CourseArt(),526,31,308,266,RightTop);
            L(home,"使用步骤",2,353,430,36,12,true);
            string[] labels={"登录学习通","选择课程","确认并开始"};
            string[] text={"在官方页面自行登录学习通。","读取在线课程或打开本地课程，点击课程卡片查看内容。","核对视频数量。运行结束后，查看本次结果。"};
            for(int i=0;i<3;i++){
                var card=Place(home,new Surface(),i*294,402,280,161);
                L(card,"0"+(i+1),20,13,60,35,14,true,PaintKit.Green);
                L(card,labels[i],20,48,242,32,11,true);
                L(card,text[i],20,78,239,66,9.5f,false,PaintKit.Gray);
            }
            Idle(B(home,"打开本地课程","\uE838",1,578,155,PickLocal,3,37));
            L(home,"已有课程文件夹？可以直接从本机打开。",168,578,648,37,9.5f,false,PaintKit.Gray);
            var courses=pages[6];
            var top=Place(courses,new Surface(),0,0,870,116,Wide);
            L(top,"选择一门课程",23,13,290,36,13,true);
            courseIntro=L(top,"",24,49,330,54,9.5f,false,PaintKit.Gray,Wide);
            readCoursesTop=Idle(B(top,"读取我的课程","\uE8F1",366,36,166,SyncOnline,1,42,RightTop));
                        Idle(B(top,"打开本地课程","\uE838",654,36,192,PickLocal,0,42,RightTop));
            courseList=Place(courses,new Panel{AutoScroll=true,BackColor=PaintKit.Paper},0,131,870,489,All);
            var review=Place(pages[7],new Surface(),0,0,870,620,All);
            reviewName=L(review,"",26,20,815,45,16,true,null,Wide);
            reviewDetail=L(review,"",28,65,815,35,10,false,PaintKit.Gray,Wide);
            reviewValues=Stats(review,120,new[]{"视频","文档","测验与作业","其他"});
            L(review,"本次视频",27,233,400,32,11,true);
            reviewItems=Place(review,new ListBox{BorderStyle=BorderStyle.None,IntegralHeight=false,ItemHeight=30,
                Font=PaintKit.Face(10),ForeColor=PaintKit.Ink,HorizontalScrollbar=true},30,275,805,171,All);
            L(review,"只处理视频。时长打开后才知道，任务是否完成请以平台为准。",27,452,810,47,9.5f,false,PaintKit.Gray,Floor);
            confirm=B(review,"开始任务","\uE768",26,527,193,StartRun,1,47,Floor);
            Idle(B(review,"更换课程","",232,527,148,ShowCourses,0,47,Floor));
            var result=Place(pages[8],new Surface(),0,0,870,620,All);
            L(result,"运行报告",28,35,500,30,10,true,PaintKit.Green);
            resultTitle=L(result,"",25,79,815,55,21,true,null,Wide);
            resultName=L(result,"",28,141,815,38,11,false,PaintKit.Gray,Wide);
            resultValues=Stats(result,206,new[]{"本轮处理成功","历史跳过","处理失败","剩余"});
            resultNote=L(result,"",29,319,809,105,10,false,PaintKit.Gray,Wide);
            Idle(B(result,"选择课程","\uE8F1",27,478,156,ShowCourses,1,44));
            B(result,"运行记录","",197,478,148,()=>Go(3),0,44);
            B(result,"返回首页","",360,478,140,()=>Go(5),3,44);
            var auth=pages[9];
            var head=Place(auth,new Surface(),0,0,870,99,Wide);
            loginHint=L(head,"",19,8,493,82,9.5f,false,PaintKit.Gray,Wide);
            B(head,"取消","",526,27,105,CancelLogin,0,41,RightTop);
            confirmLogin=B(head,"我已在官网登录","",642,27,206,ConfirmLogin,1,41,RightTop);
            loginHost=Place(auth,new Panel{BackColor=Color.White},0,113,870,507,All);
            var settings=Place(pages[10],new Surface(),0,0,870,620,All);
            L(settings,"账号与本机数据",28,24,730,38,14,true);
            L(settings,"更换账号前请先退出。退出会切换到新的本机空间，不再显示此前的课程和完成记录。",28,67,800,55,10,false,PaintKit.Gray,Wide);
            Idle(B(settings,"登录或切换","\uE77B",27,133,166,Login));
            Idle(B(settings,"退出本机登录","",205,133,174,()=>AskClear(false)));
            Idle(B(settings,"清除浏览数据","",391,133,183,()=>AskClear(true),4));
            L(settings,"课程来源",28,216,750,38,12,true);
            L(settings,"登录后可以读取学习通课程，也可以打开本地课程。",28,257,800,35,10,false,PaintKit.Gray,Wide);
            readCoursesSide=Idle(B(settings,"读取我的课程","\uE8F1",27,305,168,SyncOnline));
            Idle(B(settings,"打开本地课程","\uE838",207,305,168,PickLocal));
                        L(settings,"高级功能",28,402,710,36,12,true);
            L(settings,"旧版课程设置与诊断文件保留在这里。",28,441,800,33,10,false,PaintKit.Gray,Wide);
            Idle(B(settings,"展开高级设置","\uE70D",27,494,191,()=>Go(2)));
            B(settings,"打开日志目录","\uE838",231,494,177,OpenRecords);
            var wait=Place(pages[11],new Surface(),0,0,870,620,All);
            waitTitle=L(wait,"",43,190,780,75,14,true,null,Wide);waitTitle.TextAlign=ContentAlignment.MiddleCenter;
            B(wait,"取消","",352,312,158,Stop,0,42);
        }
    }
}
