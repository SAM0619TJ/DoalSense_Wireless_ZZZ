using System.IO;
using System.Buffers.Binary;

namespace HapticScope;
sealed record Wave(string Path,float[] Data)
{
    // Prefer an explicitly supplied local sample, then an existing five-second probe.
    public static string Default { get; }=FindDefault();
    static string FindDefault(){
        var root=System.IO.Path.Combine(AppContext.BaseDirectory,"Samples");
        var path=System.IO.Path.Combine(root,"probe.wav");
        if(File.Exists(path))return path;
        try{
            if(Directory.Exists(root))
                foreach(var dir in Directory.EnumerateDirectories(root,"Probe_*").Order()){
                    string probe=System.IO.Path.Combine(dir,"probe.wav");
                    if(File.Exists(probe))return probe;
                }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return path;
    }
    public static Wave Diagnostic(){
        if(File.Exists(Default))return Load(Default);
        var samples=new float[5*96000];
        for(int i=0;i<48000;i++){
            double t=i/48000d;
            samples[2*i]=(float)(.2*Math.Sin(2*Math.PI*55*t));
            samples[2*i+1]=(float)(.15*Math.Sin(2*Math.PI*150*t));
        }
        return new Wave("synthetic",samples);
    }
    public double Seconds=>Data.Length/96000d;
    public static Wave Load(string path){
        using var f=File.OpenRead(path);
        using var r=new BinaryReader(f);
        if(f.Length is <64 or >23041000||r.ReadUInt32()!=0x46464952)throw new InvalidDataException("需要 HapticScope 录制的 WAV。");
        f.Position=8;
        if(r.ReadUInt32()!=0x45564157)throw new InvalidDataException("文件不是 WAV。");
        bool fmt=false;
        while(f.Position+8<=f.Length){
            var id=r.ReadUInt32();var size=r.ReadUInt32();
            long next=f.Position+size+(size&1);
            if(next>f.Length)break;
            if(id==0x20746D66 && size>=16){
                fmt=r.ReadUInt16()==3&&r.ReadUInt16()==2&&r.ReadUInt32()==48000&&r.ReadUInt32()==384000&&r.ReadUInt16()==8&&r.ReadUInt16()==32;
            }
            if(id==0x61746164&&fmt&&size>0&&size%8==0){
                float[] data=new float[size/4];
                f.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
                if(data.Any(x=>!float.IsFinite(x)))throw new InvalidDataException("波形包含无效样本。");
                return new(path,data);
            }
            f.Position=next;
        }
        throw new InvalidDataException("仅支持 48 kHz 双声道 32 位浮点 WAV，请选择 HapticScope 的实录文件。");
    }
    public float[] Scale(double gain){
        float[] d=new float[Data.Length];
        for(int i=0;i<d.Length;i+=2){
            // The capture may end in mid-pulse. Taper both transports over the same 4 ms.
            double edge=Math.Min(1,Math.Min(i,d.Length-i-2)/384.0);
            float a=(float)(Math.Clamp(gain,0,1)*(.5-.5*Math.Cos(Math.PI*edge)));
            d[i]=a*Math.Clamp(Data[i],-1,1);d[i+1]=a*Math.Clamp(Data[i+1],-1,1);
        }
        return d;
    }
    // Symmetric low-pass FIR evaluated only at output times (16:1). No absolute
    // value, peak normalization, channel folding or time shift.
    public static byte[] ToBluetooth(float[] d){
        const int half=192;
        double[] h=new double[2*half+1];
        const double c=1230.0/48000;
        for(int i=-half;i<=half;i++){
            double w=.42+.50*Math.Cos(Math.PI*i/half)+.08*Math.Cos(2*Math.PI*i/half);
            h[i+half]=w*(i==0?2*c:Math.Sin(2*Math.PI*c*i)/(Math.PI*i));
        }
        double scale=127.0/h.Sum();
        var pcm=new byte[2*((d.Length/2+15)/16)];
        for(int k=0;k<pcm.Length;k+=2){
            int at=k*8;double l=0,r=0;
            for(int i=Math.Max(-half,-at);i<=Math.Min(half,d.Length/2-1-at);i++){
                int j=(at+i)*2;double w=h[i+half];l+=d[j]*w;r+=d[j+1]*w;
            }
            pcm[k]=unchecked((byte)(sbyte)Math.Clamp(Math.Round(l*scale),-127,127));
            pcm[k+1]=unchecked((byte)(sbyte)Math.Clamp(Math.Round(r*scale),-127,127));
        }
        return pcm;
    }
}
