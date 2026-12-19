using System;
using System.Windows;
using System.Windows.Media;

namespace LastBatch
{
    internal sealed class Artwork
    {
        readonly DrawingContext c;
        Artwork(DrawingContext canvas){c=canvas;}
        public static DrawingImage Picture()
        {
            var group=new DrawingGroup();
            using(var canvas=group.Open()){
                canvas.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,480,380));
                new Artwork(canvas).Draw();
            }
            var image=new DrawingImage(group);
            image.Freeze();
            return image;
        }
        static Color Col(string hex)=>(Color)ColorConverter.ConvertFromString("#"+hex);
        static SolidColorBrush B(string hex)=>new SolidColorBrush(Col(hex));
        static LinearGradientBrush G(string colors,double angle=90) {
            var g=new LinearGradientBrush{StartPoint=new Point(.5-.5*Math.Cos(angle*Math.PI/180),.5-.5*Math.Sin(angle*Math.PI/180)),EndPoint=new Point(.5+.5*Math.Cos(angle*Math.PI/180),.5+.5*Math.Sin(angle*Math.PI/180))};
            var stops=colors.Split(' ');
            for(int i=0;i<stops.Length;i++)g.GradientStops.Add(new GradientStop(Col(stops[i]),(double)i/(stops.Length-1)));
            return g;
        }
        static Pen P(string color,double w=1)=>new Pen(B(color),w){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        void Path(string data,Brush fill,Pen stroke=null)=>c.DrawGeometry(fill,stroke,Geometry.Parse(data));
        void Box(double x,double y,double w,double h,double r,Brush color,Pen pen=null)=>c.DrawRoundedRectangle(color,pen,new Rect(x,y,w,h),r,r);
        void Circle(double x,double y,double size,Brush color,Pen pen=null)=>c.DrawEllipse(color,pen,new Point(x,y),size,size);
        void Glow(double x,double y,double w,double h,string color){
            var brush=new RadialGradientBrush(Col(color),Col("00000000"));
            c.DrawEllipse(brush,null,new Point(x,y),w,h);
        }
        void Shadow(double x,double y,double w,double h,double radius=16) {
            for(int i=0;i<=12;i++)Box(x-i,y-i,w+i*2,h+i*2,radius+i,B("06112551"));
        }
        void Draw()
        {
            Glow(231,334,195,26,"60522218");
            c.PushTransform(new RotateTransform(-14,229,248));
            Shadow(87,75,246,205);
            Box(87,70,246,205,18,G("FFA253 DA4219"),P("FFB174",2));
            Box(103,85,87,12,5,B("AAFFFFFF"));
            c.Pop();
            c.PushTransform(new RotateTransform(12,242,203));
            Shadow(148,58,220,211);
            Box(148,54,220,211,16,G("FBFBFF DADCF4"),P("FFFFFF",3));
            Box(161,67,194,170,9,G("263D9E 68AAEF BEE3FF"));
            Circle(320,98,12,B("FFF3DB"));
            Path("M161,170 L225,113 275,170 321,124 355,150 V224 Q355,237 342,237 H170 Q161,237 161,224Z",G("6489E0 2B449A"));
            Path("M161,171 Q196,127 260,175 T355,160 V224 Q355,237 342,237 H170 Q161,237 161,224Z",G("264BA6 172960"));
            c.Pop();
            c.PushTransform(new MatrixTransform(1,-.07,0,1,0,20));
            Shadow(80,160,285,150);
            Box(80,154,285,160,22,G("FFFFFF EAD9CE BFA492",40),P("FFEFE0",1));
            Box(82,155,281,153,19,G("FDAC51 FF632D DE3813",63),P("FFB971",2));
            Path("M87,169 Q90,156 105,156 H340 Q357,156 361,175",null,P("FEE3AE",2.5));
            Path("M98,301 Q180,240 254,278 T362,277 V290 Q362,308 344,308 H101 Z",B("18FFA37A"));
            Path("M126,212 H193 M143,235 H193 M161,258 H193",null,P("B3FFF6E6",10));
            Path("M199,212 L222,235 199,258 M236,212 L259,235 236,258",null,P("FFFAF4",12));
            c.Pop();
            c.PushTransform(new RotateTransform(-7,347,267));
            string cursor="M306,214 Q302,203 313,208 L416,259 Q427,264 416,269 L377,279 403,320 379,335 353,292 329,317 Q322,323 320,313 Z";
            c.PushTransform(new TranslateTransform(0,7));
            Path(cursor,B("53301D23"),P("22301D23",8));c.Pop();
            Path(cursor,G("404651 171B26",52),P("FFFFFF",8));
            c.Pop();
        }
    }
}
