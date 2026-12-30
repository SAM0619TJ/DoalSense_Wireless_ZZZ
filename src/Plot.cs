using System.Windows;
using System.Windows.Media;
using System.Globalization;

namespace HapticScope;

public class Plot : FrameworkElement
{
    double length=5;
    Take? t; int mode; double full;
    static SolidColorBrush Ink(string s)=>new((Color)ColorConverter.ConvertFromString(s));
    static readonly Brush green=Ink("#008B80"),red=Ink("#CF651F"),gray=Ink("#577481");
    static readonly Pen grid=new(Ink("#E1E9ED"),1),zero=new(Ink("#B8CBD2"),1);
    internal void Draw(Take? a,int m,double scale,int seconds){
        length=a==null?seconds:a.L.Length/(double)a.Rate;
        t=a;mode=m;full=Math.Max(scale,1e-9);InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth-60,h=ActualHeight-19;
        if(w<50||h<20)return;
        const double left=41;
        void Line(Pen p,double x,double y,double x2,double y2)=>dc.DrawLine(p,new(x,y),new(x2,y2));
        void Text(string text,double x,double y,double align=0){
            var f=new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),11,gray,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(f,new(x-align*f.Width,y));
        }
        for(int i=0;i<=5;i++){
            double x=left+w*i/5;
            Line(grid,x,2,x,h);
            Text(mode==2?(10+99*i)+" Hz":(length*i/5).ToString("0.#")+" s",x,h+1,.5);
        }
        if(mode==0){
            Text("左 3",2,h*.25-8);Text("右 4",2,h*.75-8);
            Line(zero,left,h*.25,w+left,h*.25);Line(zero,left,h*.75,w+left,h*.75);
        }else{
            Line(zero,left,h,left+w,h);Text(mode==1?"RMS":"相对",2,0);
        }
        if(t==null){Text("等待采样",left+w/2,h/2-8,.5);return;}
        var color=t.Side=="A"?green:red;
        var pen=new Pen(color,1.2);
        if(mode==0){
            int cols=(int)w;
            foreach(var a in new[]{t.L,t.R}){
                double mid=h*(a==t.L?.25:.75),prev=mid;
                for(int i=0;i<cols;i++){
                    int lo=(int)((long)i*a.Length/cols),hi=(int)((long)(i+1)*a.Length/cols);
                    double min=a[lo],max=min;
                    for(int k=lo+1;k<hi;k++){min=Math.Min(min,a[k]);max=Math.Max(max,a[k]);}
                    double x=left+i,y=mid-h*.236*max/full,y2=mid-h*.236*min/full;
                    if(i>0)Line(pen,x-1,prev,x,mid-h*.236*a[lo]/full);
                    Line(pen,x,y,x,y2);
                    prev=mid-h*.236*a[hi-1]/full;
                }
            }
        }else{
            var d=mode==1?t.Env:t.Power;
            for(int i=0;i<d.Length;i++){
                double x=left+w*i/d.Length;
                double y=h-h*.96*d[i]/full;
                if(mode==1&&i>0)Line(pen,x-w/d.Length,h-h*.96*d[i-1]/full,x,y);
                if(mode==2)dc.DrawRectangle(color,null,new Rect(x,y,Math.Max(1,w/d.Length-1),h-y));
            }
        }
    }
}
