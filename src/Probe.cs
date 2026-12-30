using System.IO;
namespace HapticScope;
static class Probe {
    public static async Task Run(string[] args){
        string log=Path.Combine(AppContext.BaseDirectory,"probe.log");
        void Line(string s)=>File.AppendAllText(log,DateTime.Now.ToString("HH:mm:ss.fff")+" "+s+Environment.NewLine);
        try{
            var devices=await Task.Run(Loopback.List);
            foreach(var item in devices)Line(item.ToString());
            if(args.Contains("--list"))return;
            var dev=devices.First(d=>d.Ready&&d.LikelyPad);
            Line("Recording rear pair, 5 s");
            var s=await Task.Run(()=>Loopback.Record(dev,5,default));
            var t=new Take(s,"A","test","probe.wav",dev.ToString());
            Line($"packets={s.Packets} frontPeak={s.FrontPeak} rearPeak={t.Peak} valid={t.Valid} {t.Stats} {t.Notes}");
            if(t.Valid && args.Contains("--save-probe")){
                string folder=Path.Combine(AppContext.BaseDirectory,"Samples","Probe_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(folder);Storage.SaveWave(t,Path.Combine(folder,t.File));Storage.Report(folder,[t]);Line(folder);
            }
        }catch(Exception ex){Line(ex.ToString());}
    }
}
