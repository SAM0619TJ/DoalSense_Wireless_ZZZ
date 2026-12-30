using System.Numerics;
using System.IO;
using System.Globalization;
using System.Text;

namespace HapticScope;

sealed class Take
{
    public string Side, Label, File, Device, Notes;
    public int Rate;
    public double Peak, Left, Right, Rms, Duration, MainHz, Onset, Tail;
    public double[] Env, Power = new double[99]; // 10..505 Hz, 5 Hz bins
    public float[] L, R;
    public int Start, End;
    public bool Valid => Start<End;
    public static string Db(double x)=>x<=1e-7?"—":(20*Math.Log10(x)).ToString("0.0",CultureInfo.InvariantCulture);
    public Take(Signal s,string side,string label,string file,string device,string? notes=null)
    {
        (Side,Label,File,Device,Notes)=(side,label,file,device,notes??s.Notes);
        Rate=s.Rate; L=s.L; R=s.R;
        int n=L.Length;
        Env=new double[(int)(((long)n*200+Rate-1)/Rate)]; // 5 ms per bin
        double le=0,re=0;
        for(int i=0;i<n;i++){
            double x=L[i],y=R[i];
            Peak=Math.Max(Peak,Math.Max(Math.Abs(x),Math.Abs(y)));
            Env[(int)((long)i*200/Rate)]+=x*x+y*y;
            le+=x*x; re+=y*y;
        }
        Left=Math.Sqrt(le/n);Right=Math.Sqrt(re/n);Rms=Math.Sqrt((le+re)/(2*n));
        for(int i=0;i<Env.Length;i++)Env[i]=Math.Sqrt(Env[i]*100/Rate);
        double threshold=Math.Max(0.0001,Env.Max()*.03);
        Start=Array.FindIndex(Env,x=>x>=threshold);
        End=Array.FindLastIndex(Env,x=>x>=threshold)+1;
        if(Start<0){Start=End=0;return;}
        for(int i=0;i<Env.Length;i++)if(Env[i]<0.0001)Env[i]=0;
        Duration=5*Env.Count(x=>x>=threshold);Onset=5*Start;Tail=5*End;
        if(notes==null){
            if(Start<2||End>=Env.Length-1)Notes+="  触及边界，可能截断";
            if(Peak>=.9999)Notes+="  接近满幅";
        }
        Notes=Notes.Trim();
        Spectrum();
    }
    void Spectrum()
    {
        // Welch spectrum: 50% overlap, Hann taper, zero padding for display.
        int width=1024;while(width<Rate*.08)width*=2;
        int n=width*2;
        Complex[] z=new Complex[n];
        double[] win=Enumerable.Range(0,width).Select(i=>.5-.5*Math.Cos(2*Math.PI*i/(width-1))).ToArray();
        foreach(var data in new[]{L,R}){
            for(int from=-width/2;from<data.Length;from+=width/2){
                Array.Clear(z);bool any=false;
                for(int i=Math.Max(-from,0);i<Math.Min(width,data.Length-from);i++){
                    double a=data[from+i]*win[i];if(a!=0){z[i]=a;any=true;}
                }
                if(!any)continue;
                for(int i=1,j=0;i<n;i++){
                    int bit=n>>1; while((j&bit)!=0){j^=bit;bit>>=1;} j|=bit;
                    if(i<j)(z[i],z[j])=(z[j],z[i]);
                }
                for(int len=2;len<=n;len*=2){
                    var step=Complex.FromPolarCoordinates(1,-2*Math.PI/len);
                    for(int i=0;i<n;i+=len){
                        Complex w=1;
                        for(int k=i;k<i+len/2;k++){
                            var y=w*z[k+len/2]; z[k+len/2]=z[k]-y;z[k]+=y;w*=step;
                        }
                    }
                }
                for(int i=1;i*Rate<505*n;i++){
                    double hz=(double)i*Rate/n;
                    if(hz>=10)Power[(int)((hz-10)/5)]+=z[i].Magnitude*z[i].Magnitude;
                }
            }
        }
        double sum=Power.Sum();
        if(sum>0){
            MainHz=12.5+5*Array.IndexOf(Power,Power.Max());
            for(int i=0;i<Power.Length;i++)Power[i]=Math.Sqrt(Power[i]/sum);
        }
    }
    public static (double env,double spectrum) Compare(Take a,Take b){
        double den=Math.Sqrt(a.Env.Sum(x=>x*x)*b.Env.Sum(x=>x*x)),best=0;
        // Shift relative to the first active frame. Always normalize by the full
        // trace, so unmatched attacks are penalized even outside the overlap.
        for(int shift=b.Start-a.Start-40;shift<=b.Start-a.Start+40;shift++){
            double dot=0;
            for(int i=Math.Max(0,-shift);i<Math.Min(a.Env.Length,b.Env.Length-shift);i++)dot+=a.Env[i]*b.Env[i+shift];
            best=Math.Max(best,dot);
        }
        return (Math.Clamp(best/den,0,1),Math.Clamp(a.Power.Zip(b.Power,(x,y)=>x*y).Sum(),0,1));
    }
    public static double Median(IEnumerable<double> values){
        var s=values.Order().ToArray();return s.Length==0?double.NaN:(s[s.Length/2]+s[(s.Length-1)/2])/2;
    }
    public static string Summary(List<Take> takes){
        var aa=takes.Where(x=>x.Side=="A").ToArray();var bb=takes.Where(x=>x.Side=="B").ToArray();
        if(aa.Length*bb.Length==0)return "两组各录一次即可比较。每组录 3 次以上，可以看出重复同一动作时的自然波动。";
        var ab=(from a in aa from b in bb select Compare(a,b)).ToArray();
        var same=(from a in takes from b in takes where a.Side==b.Side && takes.IndexOf(a)<takes.IndexOf(b) select Compare(a,b)).ToArray();
        var e=Median(ab.Select(p=>p.env));var f=Median(ab.Select(p=>p.spectrum));
        string result=$"A / B 相似度    节奏 {e:P0}    频谱 {f:P0}";
        if(aa.Length<3||bb.Length<3)result+="    ·    每组录满 3 次，显示组内基准。";
        else{
            var u=Median(same.Select(p=>p.env));var v=Median(same.Select(p=>p.spectrum));
            result+=$"      组内基准    节奏 {u:P0}    频谱 {v:P0}";
        }
        double db=20*Math.Log10(Median(bb.Select(a=>a.Rms))/Median(aa.Select(a=>a.Rms)));
        double ms=Median(bb.Select(a=>a.Duration))-Median(aa.Select(a=>a.Duration));
        return result+$"\nB 相对 A    整段 RMS {db:+0.0;-0.0;0.0} dB    有效时长 {ms:+0;-0;0} ms"+(takes.Any(t=>t.Notes!="")?"    ·    存在采样提示，详见 CSV":"");
    }
    public string Stats => $"主频约 {MainHz:0} Hz     有效 {Duration:0} ms     峰值 {Db(Peak)} dBFS     左 / 右 RMS {Db(Left)} / {Db(Right)} dBFS";
}

static class Storage
{
    public static void SaveWave(Take a,string path)
    {
        // IEEE float stereo, no compression, no speaker channels
        using var w=new BinaryWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write));
        int n=a.L.Length;
        w.Write("RIFF"u8);w.Write(48+n*8);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)3);w.Write((short)2);w.Write(a.Rate);
        w.Write(a.Rate*8);w.Write((short)8);w.Write((short)32);w.Write("fact"u8);w.Write(4);w.Write(n);
        w.Write("data"u8);w.Write(n*8);
        for(int i=0;i<n;i++){w.Write(a.L[i]);w.Write(a.R[i]);}
    }
    public record Info(string Side,string Label,string File,string Device,string Notes);
    public static Take LoadWave(string folder,Info i){
        if(Path.GetFileName(i.File)!=i.File||!i.File.EndsWith(".wav")||i.Side is not ("A" or "B"))throw new InvalidDataException();
        using var w=new BinaryReader(System.IO.File.OpenRead(Path.Combine(folder,i.File)));
        if(w.ReadUInt32()!=0x46464952)throw new InvalidDataException();
        w.BaseStream.Position=20;if(w.ReadInt16()!=3||w.ReadInt16()!=2)throw new InvalidDataException();
        int rate=w.ReadInt32();
        var bytes=w.BaseStream.Length-56;
        if(rate<8000||rate>384000||bytes%(rate*8)!=0||bytes/(rate*8) is not (5 or 10 or 15 or 20 or 30))throw new InvalidDataException();
        w.BaseStream.Position=56;
        var s=new Signal(rate,(int)(bytes/8));
        for(int k=0;k<s.L.Length;k++){s.L[k]=w.ReadSingle();s.R[k]=w.ReadSingle();}
        var t=new Take(s,i.Side,i.Label,i.File,i.Device,i.Notes);if(!t.Valid)throw new InvalidDataException();return t;
    }
    static string Q(string x)=>"\""+("=+-@".Contains(x.TrimStart().FirstOrDefault())?"'":"")+x.Replace("\"","\"\"")+"\"";
    public static void Report(string dir,List<Take> takes){
        string json=System.Text.Json.JsonSerializer.Serialize(takes.Select(t=>new Info(t.Side,t.Label,t.File,t.Device,t.Notes)));
        void Store(string name,string content){
            string target=Path.Combine(dir,name);
            File.WriteAllText(target+".tmp",content,new UTF8Encoding(true));File.Move(target+".tmp",target,true);
        }
        Store("session.json",json);
        var csv=new StringBuilder("组别,动作,文件,设备,采样率_Hz,起点_ms,终点_ms,有效_ms,左RMS_dBFS,右RMS_dBFS,总RMS_dBFS,峰值_dBFS,主频估计_Hz,提示\r\n");
        var pairs=new StringBuilder("文件1,文件2,分组,节奏相似度,频谱相似度\r\n");
        for(int i=0;i<takes.Count;i++){
            var t=takes[i];
            csv.AppendLine(FormattableString.Invariant($"{t.Side},{Q(t.Label)},{t.File},{Q(t.Device)},{t.Rate},{t.Onset},{t.Tail},{t.Duration},{Take.Db(t.Left)},{Take.Db(t.Right)},{Take.Db(t.Rms)},{Take.Db(t.Peak)},{t.MainHz:0.0},{Q(t.Notes)}"));
            foreach(var b in takes.Take(i)){
                var p=Take.Compare(t,b);pairs.AppendLine(FormattableString.Invariant($"{b.File},{t.File},{b.Side}{t.Side},{p.env:F5},{p.spectrum:F5}"));
            }
        }
        Store("metrics.csv",csv.ToString());Store("pairs.csv",pairs.ToString());
        string desc=string.Join("\r\n",takes.GroupBy(t=>t.Side).Select(g=>$"{g.Key}  {g.First().Label}  × {g.Count()}    主频中位数 {Take.Median(g.Select(t=>t.MainHz)):0} Hz    有效时长中位数 {Take.Median(g.Select(t=>t.Duration)):0} ms"));
        Store("对比结果.txt",desc+"\r\n\r\n"+Take.Summary(takes).Replace("\n","\r\n")+"\r\n\r\n相似度越高表示两次记录越接近。若跨组相似度反复低于组内基准，说明动作差异可能超过操作波动。请结合 pairs.csv 检查各组重复性。不能据此认定两端共用触觉资源。");
    }
}
