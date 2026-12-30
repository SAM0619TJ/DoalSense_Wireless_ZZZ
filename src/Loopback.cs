using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;

namespace HapticScope;

record Endpoint(string Id, string Name, int Channels, int Rate, string Problem)
{
    public bool Ready => Channels == 4 && Problem == "";
    public bool LikelyPad => Name.Contains("controller",StringComparison.OrdinalIgnoreCase)
        || Name.Contains("DualSense",StringComparison.OrdinalIgnoreCase) || Name.Contains("控制器");
    public override string ToString() => $"{Name}    ·    {(Problem==""?$"{Channels} 声道   {Rate} Hz":Problem)}";
}

sealed class Signal(int rate,int frames)
{
    public readonly int Rate = rate;
    public readonly float[] L = new float[frames], R = new float[frames];
    public int Packets, Discontinuities, BadTimes;
    public float FrontPeak;
    public string Notes => string.Join("  ",new[]{
        Discontinuities>0?$"数据间断 {Discontinuities} 次":"",
        BadTimes>0?$"时间戳异常 {BadTimes} 次":""
    }.Where(x=>x!=""));
}

// Core Audio ABI for Windows x64. Every native interface is used and released
// on the worker thread that created it. No process injection or capture devices.
static unsafe partial class Loopback
{
    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved,uint mode);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid cls,nint outer,uint context,in Guid iid,out nint result);
    [DllImport("ole32.dll")] static extern int PropVariantClear(nint prop);
    static readonly Guid MM = new("BCDE0395-E52F-467C-8E3D-C4579291692E"),
        EnumId=new("A95664D2-9614-4F35-A746-DE8DB63617E6"),
        Audio=new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"),
        Capture=new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    [StructLayout(LayoutKind.Sequential)] struct Key { public Guid Id; public uint Index; }
    static nint Fn(nint obj,int slot) => (*(nint**)obj)[slot];
    static void Check(int hr) { if(hr<0) Marshal.ThrowExceptionForHR(hr); }
    static void Release(nint p) { if(p!=0) Marshal.Release(p); }
    static int Call(nint p,int slot) => ((delegate* unmanaged[Stdcall]<nint,int>)Fn(p,slot))(p);
    static int Out(nint p,int slot,nint* result) => ((delegate* unmanaged[Stdcall]<nint,nint*,int>)Fn(p,slot))(p,result);
    static nint Open()
    {
        Check(CoCreateInstance(MM,0,23,EnumId,out nint e)); return e;
    }
    static nint Client(nint dev)
    {
        Guid id=Audio; nint p=0;
        Check(((delegate* unmanaged[Stdcall]<nint,Guid*,uint,nint,nint*,int>)Fn(dev,3))(dev,&id,23,0,&p));return p;
    }
    static string Friendly(nint dev)
    {
        nint props=0;
        Key key = new(){Id=new("A45C254E-DF1C-4EFD-8020-67D146A850E0"),Index=14};
        byte* v=stackalloc byte[24]; new Span<byte>(v,24).Clear();
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Fn(dev,4))(dev,0,&props));
            Check(((delegate* unmanaged[Stdcall]<nint,Key*,byte*,int>)Fn(props,5))(props,&key,v));
            return *(ushort*)v==31 ? Marshal.PtrToStringUni(*(nint*)(v+8))??"未命名":"未命名";
        }
        finally {PropVariantClear((nint)v);Release(props);}
    }
    public static List<Endpoint> List()
    {
        Check(CoInitializeEx(0,0)); nint e=0,col=0; List<Endpoint> result=new();
        try
        {
            e=Open();
            // eRender, DEVICE_STATE_ACTIVE only
            Check(((delegate* unmanaged[Stdcall]<nint,int,uint,nint*,int>)Fn(e,3))(e,0,1,&col));
            uint count=0;
            Check(((delegate* unmanaged[Stdcall]<nint,uint*,int>)Fn(col,3))(col,&count));
            for(uint i=0;i<count;i++)
            {
                nint d=0,id=0,c=0,mix=0;string name="播放设备";
                try
                {
                    Check(((delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Fn(col,4))(col,i,&d));
                    Check(Out(d,5,&id));name=Friendly(d);c=Client(d);Check(Out(c,8,&mix));
                    var fmt=Format.Read(mix);
                    result.Add(new(Marshal.PtrToStringUni(id)!,name,fmt.Ch,fmt.Rate,""));
                }
                catch(Exception ex) {result.Add(new("",name,0,0,$"无法读取格式 0x{ex.HResult:X8}"));}
                finally {Marshal.FreeCoTaskMem(mix);Release(c);Marshal.FreeCoTaskMem(id);Release(d);}
            }
            return result.OrderByDescending(x=>x.LikelyPad).ThenByDescending(x=>x.Ready).ToList();
        }
        finally { Release(col);Release(e);CoUninitialize(); }
    }

    internal record struct Format(int Ch,int Rate,int Stride,int Bytes,bool Float)
    {
        internal static Format Read(nint mix)
        {
            byte* p=(byte*)mix;
            int tag=*(ushort*)p, ch=*(ushort*)(p+2), rate=*(int*)(p+4), block=*(ushort*)(p+12), bits=*(ushort*)(p+14);
            if(tag==65534 && *(ushort*)(p+16)>=22) {
                var sub=*(Guid*)(p+24);
                if(sub==new Guid("00000003-0000-0010-8000-00AA00389B71"))tag=3;
                if(sub==new Guid("00000001-0000-0010-8000-00AA00389B71"))tag=1;
            }
            if(rate<8000||rate>384000||ch<1||block!=ch*bits/8||
               !(tag==3 && bits==32 || tag==1 && bits is 16 or 24 or 32))
                throw new InvalidDataException("不支持此播放设备的混音格式。");
            return new(ch,rate,block,bits/8,tag==3);
        }
        float Value(byte* b)
        {
            if(Float){float x=*(float*)b;return float.IsFinite(x)?x:0;}
            return Bytes switch { 2=>*(short*)b/32768f, 3=>((b[0]<<8)|(b[1]<<16)|(b[2]<<24))/2147483648f, _=>*(int*)b/2147483648f };
        }
        internal void Extract(byte* src,int count,Signal dest,int offset)
        {
            if(Ch!=4) throw new InvalidDataException("需要四声道，未采集。");
            int end=Math.Min(count,dest.L.Length-offset);
            for(int i=Math.Max(0,-offset);i<end;i++){
                var b=src+i*Stride;
                dest.FrontPeak=Math.Max(dest.FrontPeak,Math.Max(Math.Abs(Value(b)),Math.Abs(Value(b+Bytes))));
                dest.L[i+offset]=Value(b+2*Bytes);dest.R[i+offset]=Value(b+3*Bytes);
            }
        }
    }
    public static Signal Record(Endpoint device,int seconds,CancellationToken ct)
    {
        if(!device.Ready)throw new InvalidOperationException("请选择四声道手柄。");
        Check(CoInitializeEx(0,0));nint e=0,d=0,c=0,f=0,s=0;bool started=false;
        try{
            e=Open();fixed(char* id=device.Id)
                Check(((delegate* unmanaged[Stdcall]<nint,char*,nint*,int>)Fn(e,5))(e,id,&d));
            c=Client(d);Check(Out(c,8,&f));var fmt=Format.Read(f);
            if(fmt.Ch!=4||fmt.Rate!=device.Rate)throw new InvalidOperationException("手柄声道或采样率已改变，请刷新。");
            // Shared mode, AUDCLNT_STREAMFLAGS_LOOPBACK, 200 ms capacity, original mix format.
            Check(((delegate* unmanaged[Stdcall]<nint,int,uint,long,long,nint,nint,int>)Fn(c,3))(c,0,0x20000,2000000,0,f,0));
            Guid service=Capture;
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Fn(c,14))(c,&service,&s));
            var data=new Signal(fmt.Rate,fmt.Rate*seconds);
            var watch=Stopwatch.StartNew();Check(Call(c,10));started=true;
            long origin=(long)(Stopwatch.GetTimestamp()*(10000000.0/Stopwatch.Frequency));
            long prevEnd=0,basePos=0;int prevOut=0,baseOut=0;
            while(watch.Elapsed.TotalSeconds<seconds+.06){
                ct.ThrowIfCancellationRequested();
                uint next=0;
                Check(((delegate* unmanaged[Stdcall]<nint,uint*,int>)Fn(s,5))(s,&next));
                if(next==0){Thread.Sleep(3);continue;}
                byte* b=null;uint n=0,flags=0;long pos=0,t=0;
                int hr=((delegate* unmanaged[Stdcall]<nint,byte**,uint*,uint*,long*,long*,int>)Fn(s,3))(s,&b,&n,&flags,&pos,&t);
                Check(hr); if(n==0)continue;
                try{
                    bool bad=(flags&4)!=0 || t<origin-5000000 || t>origin+(seconds+1)*10000000L;
                    if(bad)data.BadTimes++;
                    int qpc=(int)Math.Round((bad?watch.Elapsed.TotalSeconds-n/(double)fmt.Rate:(t-origin)*1e-7)*fmt.Rate);
                    bool reset=data.Packets==0||pos!=prevEnd||(flags&1)!=0||(!bad&&Math.Abs(qpc-prevOut)>.035*fmt.Rate);
                    if(reset){
                        if(data.Packets>0&&(flags&1)!=0)data.Discontinuities++;
                        baseOut=data.Packets==0?qpc:Math.Max(prevOut,qpc);basePos=pos;
                    }
                    int offset=baseOut+(int)(pos-basePos);
                    if((flags&2)==0&&b!=null)fmt.Extract(b,(int)n,data,offset);
                    prevEnd=pos+n;prevOut=offset+(int)n;data.Packets++;
                }finally{ Check(((delegate* unmanaged[Stdcall]<nint,uint,int>)Fn(s,4))(s,n)); }
            }
            return data;
        }finally{
            if(started)Call(c,11); Release(s);Marshal.FreeCoTaskMem(f);Release(c);Release(d);Release(e);CoUninitialize();
        }
    }
}

