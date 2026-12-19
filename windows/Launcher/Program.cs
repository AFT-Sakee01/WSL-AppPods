using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class Launcher {
    delegate bool Visit(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,IntPtr p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr prev,int x,int y,int width,int height,int flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect r);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int length);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    static IntPtr Find(string app) {
        var ids=new HashSet<int>();
        foreach(var p in Process.GetProcessesByName("msrdc")) {using(p) ids.Add(p.Id);}
        IntPtr match=IntPtr.Zero;
        EnumWindows((h,_)=>{
            if(!IsWindowVisible(h))return true;
            GetWindowThreadProcessId(h,out uint id);
            if(!ids.Contains((int)id))return true;
            var title=new StringBuilder(512);GetWindowText(h,title,title.Capacity);
            var name=title.ToString();
            if(!name.EndsWith(" (Ubuntu-26.04)",StringComparison.Ordinal))return true;
            var ok=app switch{
                "qq"=>name.StartsWith("QQ ",StringComparison.Ordinal),
                "wechat"=>name.StartsWith("微信 ")||name.StartsWith("WeChat "),
                "baidu"=>name.StartsWith("百度网盘")||name=="Xwayland on :17417 (Ubuntu-26.04)",
                "123pan"=>name.Contains("123云盘")||name.Contains("123网盘")||name.Contains("yun.123pan.cn"),
                "quark"=>name.Contains("夸克网盘")||name.Contains("pan.quark.cn"),
                _=>false};
            if(!ok || (DwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked!=0))return true;
            match=h;return false;
        },IntPtr.Zero);
        return match;
    }
    static void Focus(IntPtr h,string app) {
        if(IsIconic(h)){ShowWindowAsync(h,9);Thread.Sleep(160);}
        // WSLg sometimes places the bottom of the login form off-screen at 200% scaling.
        if(GetWindowRect(h,out Rect r)){
            var a=Screen.FromHandle(h).WorkingArea;
            int w=r.Right-r.Left,k=r.Bottom-r.Top;
            // The private XWayland title bar sits above the client. Keep its buttons reachable at 200% DPI.
            if((app is "qq" or "baidu" or "wechat") && k+64<=a.Height) a=Rectangle.FromLTRB(a.Left,a.Top+64,a.Right,a.Bottom);
            if(w>0&&k>0&&w<=a.Width&&k<=a.Height&&!a.Contains(Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom)))
               SetWindowPos(h,IntPtr.Zero,Math.Clamp(r.Left,a.Left,a.Right-w),a.Top+(a.Height-k)/2,0,0,0x15);
        }
        SetForegroundWindow(h);
    }
    static bool BrokenDisplay(){
        // Do not stop or restart other WSL workloads on a display failure.
        using var p=Process.Start(new ProcessStartInfo("wsl.exe","-d Ubuntu-26.04 --cd ~ -- /usr/bin/grep -q \"use_gfxredir = 0\" /mnt/wslg/weston.log"){
            UseShellExecute=false, CreateNoWindow=true});
        return p!=null && p.WaitForExit(4000) && p.ExitCode==0;
    }
    static IntPtr AwaitWindow(string app) {
        for(int i=0;i<60;i++){Thread.Sleep(250);var h=Find(app);if(h!=IntPtr.Zero)return h;}
        return IntPtr.Zero;
    }
    [STAThread] static void Main(string[] args){
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if(args.Length!=1 || args[0] is not ("qq" or "wechat" or "baidu" or "quark" or "123pan"))return;
        string app=args[0];
        // After an explicit WSL shutdown, the next app launch restores the tray watcher.
        // Shell integration is optional. A tray failure must not prevent an app launch.
        try {
            if (Mutex.TryOpenExisting(@"Local\WSL-AppPods-Tray-9235",out var existing)) existing.Dispose();
            else {
                var tray=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","tray-bin","WslPodTray.exe"));
                if(File.Exists(tray)) {
                    using var helper=Process.Start(new ProcessStartInfo(tray){UseShellExecute=true});
                }
            }
        } catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
        // Concurrent double-clicks must not open two clients against the same profile.
        using var gate=new Mutex(true,@"Local\Ubuntu26-AppPods-"+app,out bool owns);
        if(!owns)return;
        try{
            var h=Find(app);
            if(h==IntPtr.Zero){
                using var child=Process.Start(new ProcessStartInfo(@"C:\Program Files\WSL\wslg.exe",
                    "-d Ubuntu-26.04 --cd ~ -- ./.local/bin/wsl-pod-app "+app){UseShellExecute=false, CreateNoWindow=true});
                h=AwaitWindow(app);
            }
            if(h!=IntPtr.Zero)Focus(h,app);
            if(BrokenDisplay())MessageBox.Show("WSLg 图形共享内存未启用，窗口可能透明。请先保存所有 WSL 任务，再在 PowerShell 执行 wsl --shutdown，然后重新打开应用。","Ubuntu 图形显示异常",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            else if(h==IntPtr.Zero){
                // An unseen window can also mean a tray session. Do not silently discard a call or file transfer.
                if(app=="qq"){
                    var answer=MessageBox.Show("启动后 15 秒内没有找到 QQ 窗口。要单独重启 QQ 吗？正在进行的 QQ 通话或传输会中断。","QQ (WSL)",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
                    if(answer==DialogResult.Yes && Find(app)==IntPtr.Zero){
                        using var retry=Process.Start(new ProcessStartInfo("wsl.exe","-d Ubuntu-26.04 --cd ~ -- /usr/bin/podman restart -t 8 gui-qq"){UseShellExecute=false,CreateNoWindow=true});
                        if(retry!=null && retry.WaitForExit(20000) && retry.ExitCode==0){
                            h=AwaitWindow(app);
                            if(h!=IntPtr.Zero){Focus(h,app);return;}
                        }
                        MessageBox.Show("重启 QQ 后仍未检测到窗口。请检查 Ubuntu-26.04 中的 gui-qq 容器。","QQ (WSL)");
                    }
                }else MessageBox.Show("15 秒内未检测到应用窗口。请先检查任务栏或系统托盘。","Ubuntu 应用 · "+app);
            }
        }catch(Exception e){MessageBox.Show("启动失败，请检查 Ubuntu-26.04 和 WSLg。错误码 "+e.HResult.ToString("X8"),"Ubuntu 应用");}
        finally{gate.ReleaseMutex();}
    }
}
