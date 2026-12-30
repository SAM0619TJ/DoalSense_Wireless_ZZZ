using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Globalization;
using Microsoft.Win32;

namespace HapticScope;
public class Trace : FrameworkElement{
    Wave? wave;
    public void SetData(float[] data){wave=new Wave("",data);InvalidateVisual();}
    protected override void OnRender(DrawingContext dc){
        if(wave==null)return;
        var d=wave.Data;double w=ActualWidth-57,h=ActualHeight-20;
        if(w<10||h<10)return;
        Brush brush(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        var labels=brush("#C0D2DC");
        void text(string msg,double x,double y,Brush color,bool center=false){
            var t=new FormattedText(msg,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),12,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t,new Point(x-(center?t.Width/2:0),y));
        }
        var pen=new Pen(brush("#2D4855"),1);
        for(int j=0;j<=10;j++){
            double x=37+w*j/10;
            dc.DrawLine(pen,new(x,0),new(x,h));
            if(j%2==0)text($"{wave.Seconds*j/10:0.##} s",x,h+2,labels,true);
        }
        for(int c=0;c<2;c++){
            var color=brush(c==0?"#4BE0BD":"#FFB26E");
            var line=new Pen(color,1.25);
            double m=h*(.25+.5*c);
            text(c==0?"左":"右",6,m-9,color);
            dc.DrawLine(pen,new(37,m),new(37+w,m));
            int cols=Math.Max(1,(int)w);
            double prev=m;
            for(int i=0;i<cols;i++){
                int start=(int)((long)i*(d.Length/2)/cols),end=(int)((long)(i+1)*(d.Length/2)/cols);
                double lo=d[2*start+c],hi=lo;
                for(int k=start;k<end;k++){lo=Math.Min(lo,d[2*k+c]);hi=Math.Max(hi,d[2*k+c]);}
                double y(double v)=>m-Math.Clamp(v,-1,1)*h*.245;
                dc.DrawLine(line,new(37+i,y(hi)),new(37+i,y(lo)+.6));
                if(i>0)dc.DrawLine(line,new(36+i,prev),new(37+i,y(d[2*start+c])));
                prev=y(d[2*Math.Max(start,end-1)+c]);
            }
        }
    }
}
record Route(Pad? Pad,Endpoint? Usb,int Index){
    public override string ToString()=>Pad is not null?$"蓝牙   /   DualSense{(Pad.Pid==0xdf2?" Edge":"")}   #{Index}     ·     高级触觉":
        $"USB   /   {Usb!.Name}    #{Index}     ·     四声道";
}
public partial class Replay:Window{
    readonly DispatcherTimer detect=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly DispatcherTimer tick=new(){Interval=TimeSpan.FromMilliseconds(32)};
    CancellationTokenSource? playing;
    bool scanning,closing,switching;
    double position;
    Wave? wave;
    List<Route> routes=new();
    Route? Selected=>Devices.SelectedItem as Route;
    public Replay(){
        InitializeComponent();
        Loaded+=async (_,_)=>{
            if(File.Exists(Wave.Default))LoadClip(Wave.Default);
            else FileName.Text="请选择录制的 WAV 文件";
            await Scan(true);
            if(!closing)detect.Start();
        };
        detect.Tick+=async(_,_)=>await Scan(false);
        tick.Tick+=(_,_)=>ShowProgress();
        Closing+=(_,e)=>{
            closing=true;detect.Stop();
            if(playing!=null){e.Cancel=true;playing.Cancel();}
        };
        Track.SizeChanged+=(_,_)=>ShowProgress();
    }
    void LoadClip(string path){
        try{
            var clip=Wave.Load(path);wave=clip;
            Overview.SetData(wave.Data);FileName.ToolTip=path;
            FileName.Text=Path.GetFileName(path);
            position=0;ShowProgress();Status.Text="已加载波形。";
        }catch(Exception ex){Status.Text="打开失败，"+ex.Message;}
        Sync();
    }
    void ShowProgress(){
        var p=Math.Clamp(Volatile.Read(ref position),0,1);var duration=wave?.Seconds??0;
        Marker.X=Math.Max(0,Track.ActualWidth-2)*p;
        Time.Text=$"{duration*p:0.00} / {duration:0.00} s";
    }
    void Sync(){
        bool idle=playing==null;
        Gain.IsEnabled=Reset.IsEnabled=Devices.IsEnabled=Refresh.IsEnabled=Browse.IsEnabled=idle;
        Play.IsEnabled=idle&&Selected!=null&&wave!=null;
        Stop.IsEnabled=!idle;
        string label=Selected?.Pad!=null?"蓝牙":Selected?.Usb!=null?"USB":"";
        Play.Content=idle?(label==""?"等待手柄":$"▶    {label} 播放一次"):$"{label} 回放中…";
        Codec.Text=Selected?.Pad!=null?"蓝牙   ·   3 kHz 有符号 PCM   /   左右独立":Selected?.Usb!=null?"USB   ·   48 kHz   /   第 3、4 声道":"未连接";
    }
    async Task Scan(bool force){
        if(scanning||playing!=null||closing)return;
        scanning=true;
        try{
            var items=await Task.Run(()=>{
                var x=Hid.Find().Select((pad,i)=>new Route(pad,null,i+1)).ToList();
                x.AddRange(Loopback.UsbPads().Select((ep,i)=>new Route(null,ep,i+1)));return x;
            });
            if(closing||playing!=null||(!force&&routes.SequenceEqual(items)))return;
            var old=Selected;
            switching=true;routes=items;Devices.ItemsSource=items;
            Devices.SelectedItem=items.FirstOrDefault(i=>i==old)??items.FirstOrDefault();
            switching=false;
            Ready();
        }catch(Exception ex){Status.Text="读取设备失败，"+ex.Message;}
        finally{scanning=false;Sync();}
    }
    void Ready(){
        Status.Text=Selected==null?"未检测到手柄。请通过蓝牙连接或插入 USB 数据线。":
            wave==null?"请打开 HapticScope 的 WAV 文件。":$"{(Selected.Pad==null?"USB":"蓝牙")} 已就绪，点击播放或按空格。";
        Help.Text=routes.Count>1?"已检测到多个输出，请在上方选定目标。使用蓝牙时请拔掉手柄 USB 线。":
            "空格播放或停止。切换连接方式后自动检测，保持同一强度再试一次。";
    }
    void Changed(object sender,SelectionChangedEventArgs e){if(!switching){Ready();Sync();}}
    async void RefreshClicked(object sender,RoutedEventArgs e)=>await Scan(true);
    void GainReset(object sender,RoutedEventArgs e)=>Gain.Value=65;
    void SelectFile(object sender,RoutedEventArgs e){
        var box=new OpenFileDialog{InitialDirectory=Path.Combine(AppContext.BaseDirectory,"Samples"),Filter="HapticScope WAV|*.wav"};
        if(box.ShowDialog(this)==true)LoadClip(box.FileName);
    }
    void OnKey(object sender,KeyEventArgs e){
        if(Devices.IsDropDownOpen)return;
        if(e.Key==Key.Escape){playing?.Cancel();e.Handled=true;}
        if(e.Key==Key.Space){
            e.Handled=true;
            if(!e.IsRepeat){if(playing==null)Start();else playing.Cancel();}
        }
    }
    void PlayClicked(object sender,RoutedEventArgs e)=>Start();
    void StopClicked(object sender,RoutedEventArgs e)=>playing?.Cancel();
    async void Start(){
        if(playing!=null||Selected is not Route route||wave is not Wave clip)return;
        using var cts=new CancellationTokenSource();playing=cts;
        double gain=Gain.Value/100;position=0;ShowProgress();Sync();tick.Start();
        Status.Text=$"正在回放    ·    {gain:P0}    ·    按 Esc 停止";
        void Report(double value)=>Volatile.Write(ref position,value);
        try{
            var result=await Task.Run(()=>{
                var d=clip.Scale(gain);
                return route.Pad!=null?Bluetooth.Play(route.Pad,d,16,cts.Token,Report):Loopback.Play(route.Usb!,d,cts.Token,Report);
            });
            position=1;Status.Text=result;
        }catch(OperationCanceledException){Status.Text="已停止。按空格从头回放。";}
        catch(Exception ex){Status.Text="回放失败，"+ex.Message+" 请确认连接并刷新。";}
        finally{tick.Stop();ShowProgress();playing=null;Sync();if(closing)Close();}
    }
    public void Preview(){
        LoadClip(Wave.Default);
        routes=Hid.Find().Select((pad,i)=>new Route(pad,null,i+1)).ToList();Devices.ItemsSource=routes;
        if(routes.Count>0)Devices.SelectedIndex=0;
        var content=(FrameworkElement)Content;
        content.Measure(new Size(816,586));content.Arrange(new Rect(0,0,816,586));content.UpdateLayout();
        var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(816,586,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){
            dc.DrawRectangle(Background,null,new Rect(0,0,816,586));dc.DrawRectangle(new VisualBrush(content),null,new Rect(24,17,768,554));
        }
        bmp.Render(visual);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"Replay-preview.png"));png.Save(file);
    }
}
