using System.IO;
namespace HapticScope;
static class Entry{
    [STAThread] static void Main(string[] args){
        void Log(string s)=>File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"replay-test.log"),DateTime.Now.ToString("HH:mm:ss.fff ")+s+Environment.NewLine);
        try{
            if(args.Contains("--usb-test")){Task.Run(()=>UsbCheck.Test(Wave.Load(Wave.Default),Log)).GetAwaiter().GetResult();return;}
            if(args.Contains("--bt-test")||args.Contains("--check")){
                var p=new byte[547];Packet.Fill(p,0,0,[],255);
                if(Convert.ToHexString(p,138,4)!="960CE226")throw new Exception("CRC mismatch");
                var wave=args.Contains("--bt-test")?Wave.Load(Wave.Default):Wave.Diagnostic();var d=wave.Scale(.65);var bt=Wave.ToBluetooth(d);
                Log($"CRC OK. Wave {wave.Seconds:F2}s; PCM {bt.Length} bytes; peak {bt.Max(x=>Math.Abs((int)(sbyte)x))}");
                var pads=Hid.Find();Log($"BT count={pads.Count} "+string.Join(", ",pads));
                if(args.Contains("--bt-test"))Log(Task.Run(()=>Bluetooth.Play(pads.Single(),d,args.Contains("--deep")?(byte)255:(byte)16,default,_=>{},Log)).GetAwaiter().GetResult());
                return;
            }
            var app=new System.Windows.Application();var shell=new Replay();if(args.Contains("--preview"))shell.Preview();else app.Run(shell);
        }catch(Exception ex){Log(ex.ToString());Environment.ExitCode=1;}
    }
}
