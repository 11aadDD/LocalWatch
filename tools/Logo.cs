using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.IO;
class Logo {
    static void Main(){
        var sizes=new[]{16,20,24,32,40,48,64,128,256};
        using(var f=new BinaryWriter(File.Create("LocalWatch.ico"))){
            f.Write((ushort)0);f.Write((ushort)1);f.Write((ushort)sizes.Length);
            int at=6+16*sizes.Length;
            foreach(int n in sizes) {
                using(var b=new Bitmap(n,n,PixelFormat.Format32bppArgb))
                using(var g=Graphics.FromImage(b))
                using(var path=new GraphicsPath())
                using(var fill=new LinearGradientBrush(new Rectangle(0,0,64,64),Color.FromArgb(23,201,169),Color.FromArgb(0,112,113),65))
                using(var pen=new Pen(Color.White,5.7f))
                using(var data=new MemoryStream()){
                    g.ScaleTransform(n/64f,n/64f);
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    path.AddArc(1,1,28,28,180,90);path.AddArc(35,1,28,28,270,90);
                    path.AddArc(35,35,28,28,0,90);path.AddArc(1,35,28,28,90,90);path.CloseFigure();
                    g.FillPath(fill,path);
                    pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                    g.DrawLines(pen,new[]{new Point(12,33),new Point(21,33),new Point(28,17),new Point(36,47),new Point(43,31),new Point(52,31)});
                    b.Save(data,ImageFormat.Png);
                    f.Write((byte)n); f.Write((byte)n);f.Write((ushort)0);f.Write((ushort)1);f.Write((ushort)32);f.Write((int)data.Length);f.Write(at);
                    long next=f.BaseStream.Position; f.BaseStream.Position=at; f.Write(data.ToArray()); at+=(int)data.Length;f.BaseStream.Position=next;
                }
            }
        }
    }
}
