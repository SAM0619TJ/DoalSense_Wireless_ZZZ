using System.IO;
namespace HapticScope;
static class Checks
{
    internal static Take Sample(string group,int number,double hz,double shift,double gain=1){
        const int rate=48000;var s=new Signal(rate,rate*5);
        double[] pulses=group=="A"?[0,.23,.58,1.55,1.78,2.13]:[0,.74,1.46,2.18];
        double decay=group=="A"?.06:.19;
        for(int k=0;k<pulses.Length;k++){
            int st=(int)((.67+pulses[k]+shift)*rate);
            for(int n=0;n<rate*.67;n++){
                double t=n/(double)rate,amp=.55*gain*(k%3==2?1:.75)*Math.Exp(-t/decay)*Math.Min(1,t*200);
                s.L[n+st]+=(float)(amp*Math.Sin(2*Math.PI*hz*t));
                s.R[n+st]+=(float)(amp*(k%2==1?.97:.44)*Math.Sin(2*Math.PI*hz*t+.2));
            }
        }
        return new(s,group,group=="A"?"模拟 · 快速连击":"模拟 · 缓慢脉冲",group+number+".wav","合成测试");
    }
    public static List<Take> Demo()=>Enumerable.Range(1,3).SelectMany(n=>new[]{Sample("A",n,80+n,.03*n),Sample("B",n,170+n,-.02*n)}).ToList();
    public static unsafe void Run(){
        string log=Path.Combine(AppContext.BaseDirectory,"tests.log");
        File.WriteAllText(log,"");
        void Must(bool ok,string test){
            File.AppendAllText(log,(ok?"OK ":"FAIL ")+test+Environment.NewLine);
            if(!ok)throw new Exception(test);
        }
        try{
            var click=new ClickEdge();var usb=new byte[64];usb[0]=1;
            bool Press(byte[] r)=>click.Sample(r,out var pressed)&&pressed;
            usb[10]=2;
            Must(!Press(usb)&&!Press(usb),"no press on attach while held");
            usb[10]=0;usb[33]=1;usb[34]=255;
            Must(!Press(usb),"touch without click ignored");
            usb[10]=5;Must(!Press(usb),"home and mute ignored");
            usb[10]=7;Must(Press(usb)&&!Press(usb)&&!Press(usb),"one trigger per physical click");
            usb[10]=0;Must(!Press(usb),"release ignored");
            usb[10]=2;Must(Press(usb),"rearmed after release");
            Must(!Press([1,2])&&!Press(new byte[64]),"short or unknown report ignored");
            click=new ClickEdge();
            var bt=new byte[78];bt[0]=0x31;bt[10]=2;
            Must(!Press(bt),"BT other buttons ignored");
            bt[11]=2;Must(Press(bt)&&!Press(bt),"full BT report shifted button");
            var a=Sample("A",1,80,0);var b=Sample("B",1,170,0);
            var c=Sample("A",2,80,.4,.25);var same=Take.Compare(a,c);var diff=Take.Compare(a,b);
            Must(same.env>.999&&same.spectrum>.999&&Math.Abs(c.Rms/a.Rms-.25)<.0001,"time shift and amplitude");
            Must(diff.env<.85&&diff.spectrum<.1,"distinct pulse patterns and frequency");
            Must(Math.Abs(a.MainHz-80)<6&&Math.Abs(b.MainHz-170)<6,"dominant frequency");
            Signal s=new(48000,240000);
            Must(!new Take(s,"A","","","").Valid,"silence");
            Array.Fill(s.L,1/32768f);Array.Fill(s.R,-1/32768f);
            Must(!new Take(s,"A","","","").Valid,"idle noise");
            float* frames=stackalloc float[]{.9f,.8f,.1f,-.1f,.7f,.6f,.2f,-.2f};
            new Loopback.Format(4,48000,16,4,true).Extract((byte*)frames,2,s,100);
            Must(s.L[100]==.1f&&s.R[101]==-.2f&&s.FrontPeak==.9f,"rear float pair only");
            short* pcm=stackalloc short[]{1,2,16384,-8192,1,2,8192,-16384};
            new Loopback.Format(4,48000,8,2,false).Extract((byte*)pcm,2,s,-1);
            Must(s.L[0]==.25f&&s.R[0]==-.5f,"PCM16 plus start trim");
            string tmp=Directory.CreateTempSubdirectory("HapticScope-").FullName;
            var four=new Signal(48000,15*48000);
            foreach(int sec in new[]{1,4,8,13})for(int j=0;j<4800;j++)four.L[48000*sec+j]=(float)Math.Sin(2*Math.PI*j/480);
            var trial=new Take(four,"A","四段","four.wav","测试");Storage.SaveWave(trial,Path.Combine(tmp,trial.File));
            var combo=Storage.LoadWave(tmp,new("A","四段","four.wav","测试",""));
            Must(combo.L.SequenceEqual(four.L)&&combo.Tail>13000&&combo.Duration==400,"15 s / 4 hits with pauses, including 13 s tail");
            File.Delete(Path.Combine(tmp,trial.File));
            var all=Demo();foreach(var t in all)Storage.SaveWave(t,Path.Combine(tmp,t.File));
            Storage.Report(tmp,all);
            var info=System.Text.Json.JsonSerializer.Deserialize<Storage.Info[]>(File.ReadAllText(Path.Combine(tmp,"session.json")))!;
            var restored=Storage.LoadWave(tmp,info[0]);
            Must(restored.L.SequenceEqual(all[0].L)&&restored.R.SequenceEqual(all[0].R),"lossless WAV reload");
            Must(File.ReadAllLines(Path.Combine(tmp,"pairs.csv")).Length==16,"all 15 pairs");
            File.AppendAllText(log,Take.Summary(all)+Environment.NewLine);
            foreach(var t in all)File.Delete(Path.Combine(tmp,t.File));
            foreach(var f in new[]{"metrics.csv","pairs.csv","session.json","对比结果.txt"})File.Delete(Path.Combine(tmp,f));
            Directory.Delete(tmp);
        }catch(Exception ex){File.AppendAllText(log,ex.ToString());Environment.ExitCode=1;}
    }
}
