using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HapticScope;
record Pad(string Path,int Input,int Output,int Feature,ushort Pid){
    public override string ToString()=> $"DualSense{(Pid==0x0df2?" Edge":"")}   ·   Bluetooth   ·   {Input} / {Output} B";
}
static unsafe class Hid
{
    [DllImport("hid.dll")]static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_Interface_List_SizeW(out int n,ref Guid g,string? id,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_Interface_ListW(ref Guid g,string? id,[Out]char[] data,int n,uint flags);
    [DllImport("hid.dll")]static extern bool HidD_GetAttributes(SafeFileHandle file,ref Attr a);
    [DllImport("hid.dll")]static extern bool HidD_GetPreparsedData(SafeFileHandle file,out nint pp);
    [DllImport("hid.dll")]static extern bool HidD_FreePreparsedData(nint pp);
    [DllImport("hid.dll")]static extern int HidP_GetCaps(nint pp,ushort* caps);
    [DllImport("hid.dll")]static extern bool HidD_GetFeature(SafeFileHandle file,byte[] bytes,int n);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint sa,uint open,uint flags,nint template);
    [StructLayout(LayoutKind.Sequential)]struct Attr{public int Size;public ushort Vendor,Product,Version;}
    public static List<Pad> Find()=>Enumerate(false);
    public static List<Pad> InputPads()=>Enumerate(true);
    static List<Pad> Enumerate(bool inputOnly){
        HidD_GetHidGuid(out var g);
        if(CM_Get_Device_Interface_List_SizeW(out int n,ref g,null,0)!=0)throw new IOException("无法枚举 HID。");
        char[] list=new char[n];
        if(CM_Get_Device_Interface_ListW(ref g,null,list,n,0)!=0)throw new IOException("设备正在更改，请刷新。");
        List<Pad> output=new();ushort* caps=stackalloc ushort[64];
        foreach(string path in new string(list).Split('\0',StringSplitOptions.RemoveEmptyEntries)){
            if(!inputOnly&&!path.Contains("00001124-0000-1000-8000-00805f9b34fb",StringComparison.OrdinalIgnoreCase)||
                !path.Contains("054c",StringComparison.OrdinalIgnoreCase))continue;
            using var f=CreateFileW(path,0,3,0,3,0,0);Attr a=new(){Size=sizeof(Attr)};
            if(f.IsInvalid||!HidD_GetAttributes(f,ref a)||a.Vendor!=0x54c||a.Product is not (0x0ce6 or 0x0df2))continue;
            if(!HidD_GetPreparsedData(f,out var p))continue;
            try{
                if(HidP_GetCaps(p,caps)>=0&&caps[1]==1&&caps[0]==5&&
                    (inputOnly ? caps[2] is 64 or 78 : caps[3] is >=142 and <=1024))
                    output.Add(new(path,caps[2],caps[3],caps[4],a.Product));
            }finally{HidD_FreePreparsedData(p);}
        }
        return output;
    }
    public static SafeFileHandle Open(Pad p,uint access){
        var h=CreateFileW(p.Path,access,3,0,3,0x40000000,0);
        if(h.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());return h;
    }
    public static bool Activate(SafeFileHandle h,Pad p){
        if(p.Feature<41||p.Feature>1024)return false;
        byte[] b=new byte[p.Feature];b[0]=5;return HidD_GetFeature(h,b,b.Length);
    }
}

sealed unsafe class Channel(SafeFileHandle file) : IDisposable{
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool WriteFile(SafeFileHandle h,byte* b,int n,nint transferred,NativeOverlapped* ov);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool ReadFile(SafeFileHandle h,byte* b,int n,nint transferred,NativeOverlapped* ov);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetOverlappedResult(SafeFileHandle h,NativeOverlapped* ov,out int done,bool wait);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool CancelIoEx(SafeFileHandle h,NativeOverlapped* ov);
    readonly EventWaitHandle evt = new(false,EventResetMode.ManualReset);
    public int Transfer(byte[] bytes,bool write,int timeout=250){
        evt.Reset();
        NativeOverlapped ov=new(){EventHandle=evt.SafeWaitHandle.DangerousGetHandle()};
        fixed(byte* b=bytes){
            bool success=write?WriteFile(file,b,bytes.Length,0,&ov):ReadFile(file,b,bytes.Length,0,&ov);
            if(!success){
                int err=Marshal.GetLastWin32Error();
                if(err!=997)throw new Win32Exception(err);
                if(!evt.WaitOne(timeout)){
                    CancelIoEx(file,&ov);GetOverlappedResult(file,&ov,out _,true);
                    if(!write)return 0;throw new TimeoutException("蓝牙发送超时，检查连接后重试。");
                }
            }
            if(!GetOverlappedResult(file,&ov,out int done,true))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(write&&done!=bytes.Length)throw new IOException($"蓝牙写入不完整 {done} / {bytes.Length}");
            return done;
        }
    }
    public void Dispose()=>evt.Dispose();
}
