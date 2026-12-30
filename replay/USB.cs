using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;

namespace HapticScope;
static unsafe partial class Loopback
{
    public static List<Endpoint> UsbPads()=>List().Where(x=>x.Ready&&x.Rate==48000&&
        (x.Name.Contains("DualSense",StringComparison.OrdinalIgnoreCase)||x.Name.Contains("Wireless Controller",StringComparison.OrdinalIgnoreCase))).ToList();
    static uint Number(nint p,int slot){
        uint n=0;Check(((delegate* unmanaged[Stdcall]<nint,uint*,int>)Fn(p,slot))(p,&n));return n;
    }
    public static string Play(Endpoint device,float[] data, CancellationToken token,Action<double> progress)
    {
        if(!UsbPads().Any(p=>p.Id==device.Id))throw new InvalidOperationException("请确认手柄的四声道 USB 连接。");
        Check(CoInitializeEx(0,0)); nint e=0,d=0,c=0,f=0,s=0;bool started=false;
        try{
            e=Open();fixed(char* id=device.Id) Check(((delegate* unmanaged[Stdcall]<nint,char*,nint*,int>)Fn(e,5))(e,id,&d));
            c=Client(d);Check(Out(c,8,&f));var fmt=Format.Read(f);
            if(fmt.Ch!=4||fmt.Rate!=48000||!fmt.Float)throw new InvalidDataException("手柄混音格式需要四声道 48 kHz 浮点。");
            Check(((delegate* unmanaged[Stdcall]<nint,int,uint,long,long,nint,nint,int>)Fn(c,3))(c,0,0,600000,0,f,0));
            uint capacity=Number(c,4);
            Guid render=new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Fn(c,14))(c,&render,&s));
            int n=data.Length/2, written=0;
            var watch=Stopwatch.StartNew();
            while(true){
                token.ThrowIfCancellationRequested();
                if(watch.Elapsed.TotalSeconds>n/48000d+3)throw new TimeoutException("USB 设备未及时取走数据。");
                uint remain=Number(c,6);
                if(remain>capacity)throw new InvalidDataException("无效缓冲区长度。");
                progress(Math.Clamp((written-(int)remain)/(double)n,0,1));
                if(written==n&&remain==0)break;
                int add=Math.Min(n-written,(int)(capacity-remain));
                if(add<=0){Thread.Sleep(3);continue;}
                float* p=null;
                Check(((delegate* unmanaged[Stdcall]<nint,uint,float**,int>)Fn(s,3))(s,(uint)add,&p));
                for(int j=0;j<add;j++){
                    p[4*j]=p[4*j+1]=0;
                    p[4*j+2]=data[(j+written)*2];p[4*j+3]=data[(j+written)*2+1];
                }
                Check(((delegate* unmanaged[Stdcall]<nint,uint,uint,int>)Fn(s,4))(s,(uint)add,0));
                written+=add;
                if(!started){Check(Call(c,10));started=true;}
            }
            return $"USB 已播放 {written} 帧，输出通道 3 / 4。";
        }finally{
            if(started){Call(c,11);Call(c,12);}
            Release(s);Marshal.FreeCoTaskMem(f);Release(c);Release(d);Release(e);CoUninitialize();
        }
    }
}
