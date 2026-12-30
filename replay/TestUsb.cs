using System.IO;
namespace HapticScope;
static class UsbCheck{
    public static void Test(Wave wave,Action<string> log){
        var pad=Loopback.UsbPads().Single();log(pad.ToString());
        var output=wave.Scale(.65);
        var capture=Task.Run(()=>Loopback.Record(pad,6,CancellationToken.None));
        Thread.Sleep(360);log(Loopback.Play(pad,output,CancellationToken.None,_=>{}));
        var s=capture.Result;
        log($"loopback packets {s.Packets}, front max {s.FrontPeak:F6}, {s.Notes}");
        double Dot(int off,int step,int ch,out double ratio){
            double a=0,b=0,c=0;var recorded=ch==0?s.L:s.R;
            for(int i=0;i<output.Length/2;i+=step){
                double x=output[2*i+ch],y=recorded[i+off];a+=x*x;b+=y*y;c+=x*y;
            }
            ratio=c/a;
            return c/Math.Max(Math.Sqrt(a*b),1e-15);
        }
        int lag=0;double best=-1;
        for(int i=0;i<=48000;i+=12){double v=Dot(i,96,0,out _);if(v>best){lag=i;best=v;}}
        int around=lag;
        for(int i=Math.Max(0,around-12);i<=Math.Min(48000,around+12);i++){double v=Dot(i,1,0,out _);if(v>best){lag=i;best=v;}}
        log($"delay relative to capture start {lag/48d:F2} ms");
        for(int i=0;i<2;i++){var value=Dot(lag,1,i,out double gain);log($"ch {3+i} corr={value:F6} gain={gain:F5}");}
    }
}
