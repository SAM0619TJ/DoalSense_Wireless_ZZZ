using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace HapticScope;
static class Entry {
    [STAThread] public static void Main(string[] args) {
        if(args.Contains("--probe")||args.Contains("--list")||args.Contains("--save-probe")){Probe.Run(args).GetAwaiter().GetResult();return;}
        if(args.Contains("--test")){Checks.Run();return;}
        var app=new Application();
        try{
            var shell=new Shell();
            if(args.Contains("--combo")){shell.LengthBox.SelectedItem=15;shell.LabelA.Text="角色 A · 平A";}
            if(args.Contains("--preview")){shell.Preview();return;}
            if(args is ["--resume",string folder])shell.Resume(folder);
            app.Run(shell);
        }catch(Exception ex){MessageBox.Show(ex.ToString(),"HapticScope");}
    }
}
public partial class Shell : Window
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd,int id);
    readonly string root=Path.Combine(AppContext.BaseDirectory,"Samples");
    readonly List<Take> takes=new();
    string? dir;
    const int limit=15;
    nint hwnd;
    readonly Touchpad pad=new();
    string? PadSide=>PadTarget.SelectedIndex switch {0=>"A",1=>"B",_=>null};
    void PadChanged(object sender,SelectionChangedEventArgs e){if(loaded)UpdatePad();}
    void UpdatePad(){
        if(loaded&&!review&&Device?.Ready==true&&PadSide!=null)pad.Enable(Dispatcher,ShowTip,()=>{
            if(PadSide is string side&&!busy&&!review&&!scanning&&!closing.IsCancellationRequested)
                Start(side);
        });
        else pad.Dispose();
        ShowTip();
    }
    void ShowTip(){
        if(review){Tip.Text="只读预览。点「新对比」返回采样。";return;}
        if(Device?.Ready!=true){Tip.Text="连接 USB 手柄后刷新，仅录制四声道播放设备的第 3、4 声道。";return;}
        string key=canKey?"F8 录 A，F9 录 B":Hotkeys.IsChecked==true?"F8 / F9 已被占用":"键盘快捷键已关闭";
        string state=PadSide==null?"触控板已关闭":pad.Problem??$"按下触控板录 {PadSide} 组";
        Tip.Text=$"{state}   ·   {key}   ·   等半秒再出招，连续录 {Seconds} 秒。";
    }
    bool busy,review,scanning,loaded,canKey;
    readonly CancellationTokenSource closing=new();
    Endpoint? Device=>Devices.SelectedItem as Endpoint;
    int Seconds=>LengthBox.SelectedItem is int s ? s : 5;
    void LengthChanged(object sender,SelectionChangedEventArgs e){
        if(loaded){Replot();BindKeys();}
    }
    public Shell(){
        InitializeComponent();Mode.SelectedIndex=0;
        LengthBox.ItemStringFormat="每次 {0} 秒";LengthBox.ItemsSource=new[]{5,10,15,20,30};LengthBox.SelectedItem=5;
        Loaded+=async (_,_)=>{
            hwnd=new WindowInteropHelper(this).Handle;HwndSource.FromHwnd(hwnd)!.AddHook(Hook);
            loaded=true;BindKeys();UpdateList();await Scan();
        };
        Closed+=(_,_)=>{closing.Cancel();pad.Dispose();Unbind();};
    }
    nint Hook(nint h,int msg,nint w,nint l,ref bool handled){
        if(msg==0x312&&(w==8||w==9)){
            handled=true;Dispatcher.BeginInvoke(()=>Start(w==8?"A":"B"));
        }return 0;
    }
    void Unbind(){if(hwnd!=0){UnregisterHotKey(hwnd,8);UnregisterHotKey(hwnd,9);}canKey=false;}
    void BindKeys(){
        Unbind();
        if(loaded&&!review&&Device?.Ready==true&&Hotkeys.IsChecked==true){
            if(!RegisterHotKey(hwnd,8,0x4000,0x77)||!RegisterHotKey(hwnd,9,0x4000,0x78))Unbind();else canKey=true;
        }
        UpdatePad();
    }
    void Toggle(object sender,RoutedEventArgs e)=>BindKeys();
    async void Rescan(object sender,RoutedEventArgs e)=>await Scan();
    async Task Scan(){
        if(busy||scanning)return;scanning=true;Controls();
        var old=Device?.Id;
        try{
            var devices=await Task.Run(Loopback.List);
            Devices.ItemsSource=devices;
            Devices.SelectedItem=devices.FirstOrDefault(d=>d.Id==old&&d.Ready)??devices.FirstOrDefault(d=>d.LikelyPad&&d.Ready)??devices.FirstOrDefault(d=>d.LikelyPad);
            DeviceInfo();
        }catch(Exception ex){Status.Text="读取设备失败  "+ex.Message;}
        finally{scanning=false;Controls();BindKeys();}
    }
    void SelectDevice(object sender,SelectionChangedEventArgs e){
        if(!loaded||scanning)return;
        DeviceInfo();Controls();BindKeys();
    }
    void DeviceInfo(){
        Status.Text=Device is null?"未找到手柄播放设备。请用 USB 数据线连接 DualSense，然后点「刷新设备」。":
            !Device.Ready?"需要四声道。请在 mmsys.cpl 的播放页配置手柄扬声器，完成后刷新。":
            !Device.LikelyPad?"请确认所选四声道设备为手柄。设备混音可能包含其他程序的信号。":
            "已就绪    ·    只录第 3、4 声道。修改下方动作名称，保持其他程序不向手柄播放声音。";
    }
    int Count(string side)=>takes.Count(t=>t.Side==side);
    void Controls(){
        bool free=!busy&&!scanning,enable=free&&!review;
        LengthBox.IsEnabled=Devices.IsEnabled=enable&&takes.Count==0;Refresh.IsEnabled=enable&&takes.Count==0;
        RecA.IsEnabled=enable&&Device?.Ready==true&&Count("A")<limit;
        RecB.IsEnabled=enable&&Device?.Ready==true&&Count("B")<limit;
        LabelA.IsEnabled=enable&&Count("A")==0;LabelB.IsEnabled=enable&&Count("B")==0;
        NewTest.IsEnabled=LoadTest.IsEnabled=Demo.IsEnabled=free;
        ExcludeA.IsEnabled=enable&&ListA.SelectedIndex>=0;ExcludeB.IsEnabled=enable&&ListB.SelectedIndex>=0;
        PadTarget.IsEnabled=Hotkeys.IsEnabled=enable;
    }
    // Explicit local session continuation for a recorder restart. Normal history stays read-only.
    internal void Resume(string folder){
        if(!System.Text.RegularExpressions.Regex.IsMatch(folder,@"^[0-9]{8}_[0-9]{6}_[0-9]{3}$"))throw new InvalidDataException();
        var path=Path.Combine(root,folder);
        var items=JsonSerializer.Deserialize<Storage.Info[]>(File.ReadAllText(Path.Combine(path,"session.json")))!;
        if(items.Length is <1 or >30)throw new InvalidDataException();
        var existing=items.Select(i=>Storage.LoadWave(path,i)).ToList();
        if(existing.Any(t=>t.L.Length!=existing[0].L.Length||t.Rate!=existing[0].Rate))throw new InvalidDataException();
        LengthBox.SelectedItem=existing[0].L.Length/existing[0].Rate;
        LabelA.Text=existing.FirstOrDefault(t=>t.Side=="A")?.Label??LabelA.Text;
        LabelB.Text=existing.FirstOrDefault(t=>t.Side=="B")?.Label??LabelB.Text;
        takes.AddRange(existing);dir=path;
    }
    void RecordA(object sender,RoutedEventArgs e)=>Start("A");
    void RecordB(object sender,RoutedEventArgs e)=>Start("B");
    async void Start(string side)
    {
        if(busy||scanning||review||Device is not {Ready:true} dev)return;
        if(Count(side)>=limit){Status.Text="本组已有 15 条，请新建对比。";return;}
        var label=(side=="A"?LabelA:LabelB).Text.Trim();
        if(label.Length==0){Status.Text="请填入动作名称。";return;}
        int seconds=Seconds;Progress.Maximum=seconds;
        busy=true;Controls();var clock=Stopwatch.StartNew();
        var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
        tick.Tick+=(_,_)=>{Progress.Value=Math.Min(seconds,clock.Elapsed.TotalSeconds);Status.Text=$"正在录制 {side}    {label}     {Progress.Value:0.0} / {seconds}.0 秒";};
        tick.Start();
        try{
            var s=await Task.Run(()=>Loopback.Record(dev,seconds,closing.Token));
            tick.Stop();Progress.Value=seconds;Status.Text="正在分析…";
            string file=side+"_"+DateTime.Now.ToString("HHmmss_fff")+".wav";
            var t=await Task.Run(()=>new Take(s,side,label,file,dev.ToString()));
            if(!t.Valid){
                Status.Text=s.Packets==0?"没有收到播放数据包。检查游戏震动开关、设备和 USB 连接，录制时请攻击目标。":
                    s.FrontPeak>1e-5?"仅前两声道有信号，触觉声道无有效输出。本次未计入对比。":
                    "触觉声道静音或信号过低。本次未计入，请换一个有明显震感的动作。";
                return;
            }
            dir??=Path.Combine(root,DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            Directory.CreateDirectory(dir);
            Storage.SaveWave(t,Path.Combine(dir,file));takes.Add(t);UpdateList();
            Storage.Report(dir,takes);
            Status.Text=$"已保存 {side} 组第 {Count(side)} 次    ·    {label}    {t.Notes}    可继续录制。";
        }catch(OperationCanceledException){}
        catch(Exception ex){Status.Text=$"采集或保存失败  0x{ex.HResult:X8}    {ex.Message}   请检查连接和文件占用。";}
        finally{tick.Stop();Progress.Value=0;busy=false;Controls();}
    }
    Take? Selected(string side)=>takes.Where(t=>t.Side==side).ElementAtOrDefault((side=="A"?ListA:ListB).SelectedIndex);
    void UpdateList(){
        foreach(string side in new[]{"A","B"}){
            var list=side=="A"?ListA:ListB;
            list.ItemsSource=takes.Where(t=>t.Side==side).Select((t,i)=>$"第 {i+1} 次    /    共 {Count(side)} 次   {t.Notes}").ToList();
            list.SelectedIndex=list.Items.Count-1;
        }
        Summary.Text=Take.Summary(takes);Replot();Controls();
    }
    void ViewTake(object sender,SelectionChangedEventArgs e){if(loaded)Replot();}
    void Replot(){
        var a=Selected("A");var b=Selected("B");
        int m=Mode.SelectedIndex;
        double scale(Take? t)=>t==null?0:m==0?t.Peak:m==1?t.Env.Max():t.Power.Max();
        double full=Math.Max(scale(a),scale(b));
        ChartA.Draw(a,m,full,Seconds);ChartB.Draw(b,m,full,Seconds);
        StatsA.Text=a?.Stats??"A 组  ·  输入角色和招式名，录制后自动保存。";
        StatsB.Text=b?.Stats??"B 组  ·  建议只改变一个条件，例如角色或招式。";
    }
    void Exclude(object sender,RoutedEventArgs e){
        var t=Selected(sender==ExcludeA?"A":"B");if(t==null||dir==null||review||busy)return;
        int idx=takes.IndexOf(t);
        takes.Remove(t);
        try{Storage.Report(dir,takes);Status.Text="已从本组排除 "+t.File+"，原 WAV 文件仍保留。";}
        catch(Exception ex){takes.Insert(idx,t);Status.Text="请先关闭表格后再试。"+ex.Message;try{Storage.Report(dir,takes);}catch{}}
        UpdateList();
    }
    async void Reset(object sender,RoutedEventArgs e){
        takes.Clear();dir=null;review=false;LabelA.Text="角色 A · 普攻";LabelB.Text="角色 B · 普攻";
        UpdateList();await Scan();
    }
    void Folder(object sender,RoutedEventArgs e){
        try{Directory.CreateDirectory(root);Process.Start(new ProcessStartInfo(dir??root){UseShellExecute=true});}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async void Import(object sender,RoutedEventArgs e){
        var pick=new OpenFileDialog{Title="打开采样目录里的 session.json",Filter="采样记录|session.json",InitialDirectory=Directory.Exists(root)?root:AppContext.BaseDirectory};
        if(pick.ShowDialog()!=true)return;
        busy=true;Controls();Status.Text="正在读取波形…";
        try{
            var folder=Path.GetDirectoryName(pick.FileName)!;
            var items=JsonSerializer.Deserialize<Storage.Info[]>(File.ReadAllText(pick.FileName))!;
            if(items.Length is <1 or >30)throw new InvalidDataException("记录为空或条目过多。");
            var data=await Task.Run(()=>items.Select(i=>Storage.LoadWave(folder,i)).ToList());
            OpenReview(data,folder,"历史记录    ·    "+Path.GetFileName(folder)+"    ·    "+data.First().Device);
        }catch(Exception ex){Status.Text="无法打开记录。"+ex.Message;}
        finally{busy=false;Controls();}
    }
    void OpenReview(List<Take> data,string? folder,string status){
        if(data.Count>0)LengthBox.SelectedItem=data[0].L.Length/data[0].Rate;
        review=true;dir=folder;takes.Clear();takes.AddRange(data);Devices.SelectedIndex=-1;
        LabelA.Text=takes.FirstOrDefault(t=>t.Side=="A")?.Label??"无数据";
        LabelB.Text=takes.FirstOrDefault(t=>t.Side=="B")?.Label??"无数据";
        Status.Text=status;UpdateList();BindKeys();
    }
    async void ShowDemo(object sender,RoutedEventArgs e){
        busy=true;Controls();
        try{OpenReview(await Task.Run(Checks.Demo),null,"模拟示例    ·    合成脉冲，仅供检查界面和算法，不是游戏实测。");}
        finally{busy=false;Controls();}
    }
    public void Preview(){
        loaded=true;OpenReview(Checks.Demo(),null,"模拟示例    ·    合成脉冲，仅供检查界面和算法，不是游戏实测。");
        var content=(FrameworkElement)Content;
        content.Measure(new Size(980,710));content.Arrange(new Rect(0,0,980,710));content.UpdateLayout();
        var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(980,710,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var visual=new System.Windows.Media.DrawingVisual();
        using(var ctx=visual.RenderOpen()){
            ctx.DrawRectangle(Background,null,new Rect(0,0,980,710));
            ctx.DrawRectangle(new System.Windows.Media.VisualBrush(content),null,new Rect(22,15,936,681));
        }
        bmp.Render(visual);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f=File.Create(Path.Combine(AppContext.BaseDirectory,"preview.png"));png.Save(f);
    }
}
