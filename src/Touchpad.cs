using System.ComponentModel;
using System.IO;
using System.Windows.Threading;

namespace HapticScope;

// The click is a physical button, separate from both finger contact records.
// Full DualSense reports: USB 0x01, Bluetooth 0x31 with an extra prefix byte.
sealed class ClickEdge
{
    bool? down;
    public bool Sample(ReadOnlySpan<byte> data,out bool pressed){
        pressed=false;
        int offset=data.Length switch {
            64 when data[0]==1 => 10,
            78 when data[0]==0x31 => 11,
            _ => -1
        };
        if(offset<0)return false;
        bool current=(data[offset]&2)!=0;
        pressed=down==false&&current;
        down=current;
        return true;
    }
}

// A shared read-only handle keeps the game in control of all output.
// The background reader processes every report, even during an active take.
sealed class Touchpad : IDisposable
{
    CancellationTokenSource? reader;
    public string? Problem { get;private set; }
    public void Enable(Dispatcher ui,Action refresh,Action start){
        if(reader!=null)return;
        var source=reader=new CancellationTokenSource();
        var token=source.Token;
        Problem="等待 DualSense 按键数据";
        _=Task.Run(()=>{
            void Post(Action action){
                if(!token.IsCancellationRequested&&!ui.HasShutdownStarted)
                    ui.BeginInvoke(()=>{if(reader==source)action();});
            }
            string? lastProblem=Problem;
            void Report(string? status){
                if(lastProblem==status)return;
                lastProblem=status;
                Post(()=>{Problem=status;refresh();});
            }
            try{
                while(!token.IsCancellationRequested){
                    try{
                        var devices=Hid.InputPads();
                        var pad=devices.FirstOrDefault(d=>d.Input==64)??devices.FirstOrDefault();
                        if(pad==null)Report("未找到手柄按键，等待重连");
                        else{
                            using var h=Hid.Open(pad,0x80000000); // GENERIC_READ
                            using var input=new Channel(h);
                            var data=new byte[pad.Input];
                            var button=new ClickEdge();
                            while(!token.IsCancellationRequested){
                                int count=input.Transfer(data,false,800);
                                if(count==0){Report("等待手柄按键数据");break;}
                                if(!button.Sample(data.AsSpan(0,count),out bool pressed)){
                                    Report("未收到完整触控板报告");continue;
                                }
                                Report(null);
                                if(pressed)Post(start);
                            }
                        }
                    }catch(Exception ex) when(ex is IOException or Win32Exception or UnauthorizedAccessException){
                        Report("手柄读取失败，正在重试");
                    }
                    if(token.WaitHandle.WaitOne(1000))break;
                }
            }finally{source.Dispose();}
        });
    }
    public void Dispose(){
        var previous=reader;reader=null;previous?.Cancel();
    }
}
