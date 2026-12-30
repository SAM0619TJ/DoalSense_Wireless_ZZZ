using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace HapticScope;

static class Packet{
    public static void Seal(Span<byte> report){
        uint crc=0xffffffff;
        void Add(byte b){
            crc^=b;
            for(int i=0;i<8;i++)crc=(crc>>1)^((crc&1)!=0?0xedb88320U:0);
        }
        Add(0xa2);
        foreach(byte b in report[..^4])Add(b);
        BinaryPrimitives.WriteUInt32LittleEndian(report[^4..],~crc);
    }
    public static void Start(byte[] buffer,int seq){
        Array.Clear(buffer);
        buffer[0]=0x31;buffer[1]=(byte)(seq<<4);buffer[2]=0x10;
        // No compatible rumble flags. Leave LEDs, triggers and audio settings alone.
        Seal(buffer.AsSpan(0,78));
    }
    public static void Fill(byte[] buffer,int seq,int frame,ReadOnlySpan<byte> chunk,byte depth){
        Array.Clear(buffer);
        buffer[0]=0x32; buffer[1]=(byte)(seq<<4);
        buffer[2]=0x91;buffer[3]=7;buffer[4]=0xfe;buffer[9]=depth;buffer[10]=(byte)frame;
        buffer[11]=0x92;buffer[12]=64;chunk.CopyTo(buffer.AsSpan(13,64));
        // Only the 142-byte logical report is covered, not the Windows HID padding.
        Seal(buffer.AsSpan(0,142));
    }
}

sealed class Pacer : IDisposable{
    [DllImport("kernel32.dll",SetLastError=true)]static extern SafeWaitHandle CreateWaitableTimerExW(nint sa,nint name,uint flags,uint access);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetWaitableTimer(SafeWaitHandle h,in long due,int period,nint cb,nint arg,bool resume);
    [DllImport("kernel32.dll")]static extern uint WaitForSingleObject(SafeWaitHandle h,uint ms);
    readonly SafeWaitHandle timer=CreateWaitableTimerExW(0,0,2,0x1f0003);
    public void Until(Stopwatch clock,double target){
        while(true){
            double dt=target-clock.Elapsed.TotalMilliseconds;
            if(dt<=0)return;
            long delta=-(long)((dt-.27)*10000);
            if(dt>.5&&!timer.IsInvalid&&SetWaitableTimer(timer,delta,0,0,0,false))WaitForSingleObject(timer,20);
            else Thread.SpinWait(60);
        }
    }
    public void Dispose()=>timer.Dispose();
}
static class Bluetooth
{
    public static string Play(Pad pad,float[] samples,byte depth,CancellationToken ct,Action<double> progress, Action<string>? log=null){
        byte[] pcm=Wave.ToBluetooth(samples);
        int frames=(pcm.Length+63)/64;
        if(!Hid.Find().Any(p=>p==pad))throw new IOException("蓝牙手柄已断开。");
        using var h=Hid.Open(pad,0xc0000000);
        using var ch=new Channel(h);
        using var timer=new Pacer();
        using var stop=new CancellationTokenSource();
        bool active=Hid.Activate(h,pad);
        log?.Invoke($"feature={active} depth={depth:X2} packets={frames}");
        var report=new byte[pad.Output];int seq=0;
        Packet.Start(report,seq++);ch.Transfer(report,true);
        var watch=new Stopwatch();
        var motion=log==null?null:Task.Run(()=>Measure(pad,watch,stop.Token));
        Thread.Sleep(45);
        int count=0,late=0;double max=0,offset=0;
        const double interval=32000d/3000;
        watch.Start();
        try{
            for(int i=0;i<frames;i++){
                ct.ThrowIfCancellationRequested();
                int ix=i*64;
                Packet.Fill(report,seq++,i,pcm.AsSpan(ix,Math.Min(64,pcm.Length-ix)),depth);
                double due=i*interval+offset;
                timer.Until(watch,due);
                double slip=watch.Elapsed.TotalMilliseconds-due;
                max=Math.Max(max,slip);
                if(slip>3)late++;
                if(slip>interval*.8)offset+=slip;
                ch.Transfer(report,true);count++;
                if(i%5==0)progress((i+1.0)/frames);
            }
        }finally{
            try{
                if(count>0){
                    double until=watch.Elapsed.TotalMilliseconds;
                    for(int i=0;i<4;i++){
                        Packet.Fill(report,seq++,count+i,[],depth);
                        timer.Until(watch,until+(i+1)*interval);
                        ch.Transfer(report,true);
                    }
                }
                Thread.Sleep(depth==255?235:depth==32?70:55);
            }catch(Exception)when(count<frames){}
            finally{stop.Cancel();if(motion!=null)log?.Invoke(motion.Result);}
        }
        progress(1);
        return $"蓝牙已发送 {count} 帧包    ·    迟到超过 3 ms 的包 {late} 个    ·    最大偏差 {max:F1} ms";
    }

    // Only the explicit bench test observes acceleration, never buttons or sticks.
    static string Measure(Pad pad,Stopwatch watch,CancellationToken ct){
        try{
            using var h=Hid.Open(pad,0x80000000);
            using var rx=new Channel(h);
            byte[] input=new byte[pad.Input];int[] last=new int[3];
            double[] energy=new double[54];int[] n=new int[54];int total=0;
            while(!ct.IsCancellationRequested){
                int bytes=rx.Transfer(input,false,80);
                if(bytes<78||input[0]!=0x31||(input[1]&2)!=0)continue;
                double val=0;
                for(int i=0;i<3;i++){
                    int raw=BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan(23+2*i));
                    double diff=raw-last[i];val+=diff*diff;last[i]=raw;
                }
                int bin=(int)watch.ElapsedMilliseconds/100;
                if(total++>0&&bin<54&&watch.IsRunning){energy[bin]+=val;n[bin]++;}
            }
            return $"IMU {total} samples; delta RMS (100 ms bins, raw): "+string.Join(" ",energy.Select((x,i)=>n[i]==0?"-":Math.Sqrt(x/n[i]).ToString("F0")));
        }catch(Exception ex){return "IMU unavailable "+ex.Message;}
    }
}
