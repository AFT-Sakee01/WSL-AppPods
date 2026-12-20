using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// WSLg supplies the remote windows and their taskbar groups. Only replace the
// small and large icons on the matching windows, never the shared RDP class.
sealed class WindowIcons : IDisposable {
    const string Suffix=" (Ubuntu-26.04)";
    const int GetIcon=0x7f, SetIcon=0x80;
    const uint Foreground=3, Restored=0x17, Shown=0x8002, Renamed=0x800c;
    readonly string root;
    readonly string[] keys;
    readonly HashSet<int> running=new();
    readonly Dictionary<(int app,int size),Icon> icons=new();
    readonly Dictionary<int,List<IntPtr>> hooks=new();
    readonly Dictionary<string,int> groupApps=new(StringComparer.Ordinal);
    readonly System.Windows.Forms.Timer timer=new(){Interval=120};
    readonly WinEvent events;
    int followups;
    bool disposed;

    delegate bool EnumProc(IntPtr h,IntPtr arg);
    delegate void WinEvent(IntPtr hook,uint kind,IntPtr hwnd,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")]static extern bool EnumWindows(EnumProc f,IntPtr arg);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")]static extern int GetWindowTextW(IntPtr h,[Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder text,int limit);
    [DllImport("user32.dll")]static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")]static extern int GetSystemMetricsForDpi(int index,uint dpi);
    [DllImport("user32.dll")]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr SendMessageTimeoutW(IntPtr h,int msg,IntPtr type,IntPtr icon,uint flags,uint timeout,out IntPtr result);

    [StructLayout(LayoutKind.Sequential,Pack=4)]struct Key {public Guid type; public uint id;}
    [StructLayout(LayoutKind.Explicit,Size=24)]struct Variant {
        [FieldOffset(0)]public ushort type;
        [FieldOffset(8)]public IntPtr value;
    }
    [ComImport,Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Store {
        uint Count(); void At(uint n,out Key k);
        [PreserveSig]int Get(ref Key k,out Variant v);
    }
    [DllImport("shell32.dll")]static extern int SHGetPropertyStoreForWindow(IntPtr h,ref Guid iid,out Store store);
    [DllImport("ole32.dll")]static extern int PropVariantClear(ref Variant value);

    // Use the current shell group to remember which app owns secondary windows,
    // even if a conversation or document changes the caption. Keep it in memory.
    static string RemoteGroup(IntPtr h){
        var iid=typeof(Store).GUID;
        if(SHGetPropertyStoreForWindow(h,ref iid,out var store)<0 || store==null)return null;
        try{
            var k=new Key{type=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),id=5};
            if(store.Get(ref k,out var v)<0)return null;
            try{
                string id=v.type==31 ? Marshal.PtrToStringUni(v.value) : null;
                return id?.StartsWith("Microsoft.RemoteApp.",StringComparison.Ordinal)==true?id:null;
            }finally{PropVariantClear(ref v);}
        }finally{Marshal.ReleaseComObject(store);}
    }
    internal static int Identify(string text){
        if(!text.EndsWith(Suffix,StringComparison.Ordinal))return -1;
        var title=text[..^Suffix.Length];
        if(title=="QQ"||title.StartsWith("QQ ",StringComparison.Ordinal))return 0;
        if(title is "微信" or "WeChat" || title.StartsWith("微信 ") || title.StartsWith("WeChat "))return 1;
        if(title.StartsWith("百度网盘",StringComparison.Ordinal)||title=="baidunetdisk")return 2;
        if(title.Contains("夸克网盘")||title.Contains("pan.quark.cn",StringComparison.OrdinalIgnoreCase))return 3;
        if(title.Contains("123云盘")||title.Contains("123网盘")||title.Contains("yun.123pan.cn",StringComparison.OrdinalIgnoreCase))return 4;
        return -1;
    }
    public int ChatWindow(IntPtr h){
        if(disposed||h==0||running.Count==0)return -1;
        GetWindowThreadProcessId(h,out uint pid);
        if(!hooks.ContainsKey((int)pid))return -1;
        var b=new StringBuilder(512);
        GetWindowTextW(h,b,b.Capacity);
        int app=Identify(b.ToString());
        if(app is not (0 or 1))return -1;
        return running.Contains(app)?app:-1;
    }
    public WindowIcons(string root,string[] keys){
        this.root=root;this.keys=keys;events=Changed;
        timer.Tick+=(_,_)=>Tick();
    }
    public void Running(int i,bool active){
        if(active)running.Add(i);else running.Remove(i);
        if(running.Count==0){timer.Stop();followups=0;Unhook();return;}
        Refresh();
    }
    public void Refresh(){
        if(disposed||running.Count==0)return;
        // A Podman start event can precede creation of msrdc and the shell group.
        // Bounded retries also cover the late default icon on initial mapping.
        followups=4;
        Schedule();
    }
    void Schedule(){
        if(!timer.Enabled||timer.Interval>120){timer.Interval=120;timer.Start();}
    }
    void Changed(IntPtr hook,uint kind,IntPtr h,int obj,int child,uint thread,uint time){
        // Only hooks for the WSL client are registered. Marshal no input events,
        // and coalesce duplicate show/name notifications on this STA thread.
        if(disposed||running.Count==0||obj!=0||child!=0||h==IntPtr.Zero)return;
        if(kind==Shown)followups=Math.Max(followups,2);
        Schedule();
    }
    void Tick(){
        timer.Stop();
        if(disposed||running.Count==0)return;
        try{Scan();}catch(Exception e){Debug.WriteLine(e.GetType().Name);}
        if(followups>0){
            timer.Interval=followups-- switch{4=>300,3=>800,2=>1600,_=>3200};
            timer.Start();
        }
    }
    void Unhook(){
        foreach(var list in hooks.Values)foreach(var h in list)UnhookWinEvent(h);
        hooks.Clear();
    }
    void Scan(){
        var ids=new HashSet<int>();
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WSL","msrdc.exe");
        foreach(var p in Process.GetProcessesByName("msrdc")){
            using(p)try{
                if(!string.Equals(p.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))continue;
                ids.Add(p.Id);
                if(hooks.ContainsKey(p.Id))continue;
                var list=new List<IntPtr>();
                foreach(uint kind in new[]{Foreground,Restored,Shown,Renamed}){
                    var hook=SetWinEventHook(kind,kind,IntPtr.Zero,events,(uint)p.Id,0,0);
                    if(hook!=IntPtr.Zero)list.Add(hook);
                }
                hooks[p.Id]=list;
            }catch(Exception e){Debug.WriteLine(e.GetType().Name);}
        }
        foreach(var id in hooks.Keys.Where(pid=>!ids.Contains(pid)).ToArray()){
            foreach(var h in hooks[id])UnhookWinEvent(h);
            hooks.Remove(id);
        }
        if(ids.Count==0)return;
        EnumWindows((h,unused)=>{
            try{
                if(!IsWindowVisible(h))return true;
                GetWindowThreadProcessId(h,out uint pid);
                if(!ids.Contains((int)pid))return true;
                var b=new StringBuilder(1024);GetWindowTextW(h,b,b.Capacity);
                string title=b.ToString();
                if(!title.EndsWith(Suffix,StringComparison.Ordinal)||title.StartsWith("sub-surface ",StringComparison.Ordinal))return true;
                int app=Identify(title);
                string group=RemoteGroup(h);
                if(group!=null&&groupApps.TryGetValue(group,out var known))app=known;
                if(!running.Contains(app))return true;
                if(group!=null)groupApps[group]=app;
                var dpi=GetDpiForWindow(h);if(dpi==0)dpi=96;
                for(int type=0;type<2;type++){
                    int size=Math.Clamp(GetSystemMetricsForDpi(type==0?49:11,dpi),16,256);
                    if(!icons.TryGetValue((app,size),out var icon)){
                        icon=new Icon(Path.Combine(root,keys[app]+".ico"),size,size);
                        icons[(app,size)]=icon;
                    }
                    // Never wait indefinitely for the remote client, or destroy
                    // its previous icons. Retain our shared HICONs for form lifetime.
                    if(SendMessageTimeoutW(h,GetIcon,type,0,0x22,75,out var old)==0 || old==icon.Handle)continue;
                    GetWindowThreadProcessId(h,out var current);if(current!=pid)break;
                    SendMessageTimeoutW(h,SetIcon,type,icon.Handle,0x22,75,out _);
                }
            }catch(Exception e){Debug.WriteLine(e.GetType().Name);}
            return true;
        },IntPtr.Zero);
    }
    public void Dispose(){
        disposed=true;timer.Dispose();Unhook();
        foreach(var icon in icons.Values)icon.Dispose();
        icons.Clear();
    }
}
