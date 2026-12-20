using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class Tray : Form {
    static readonly string Root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    static readonly string[] Keys={"qq","wechat","baidu","quark","123pan"};
    static readonly string[] Names={"QQ","微信","百度网盘","夸克网盘","123云盘"};
    const int Callback=0x8042;
    const uint IconFlags=1|2|4|32|128;
    static readonly uint TaskbarCreated=RegisterWindowMessage("TaskbarCreated");
    readonly Dictionary<int,Icon> icons=new();
    readonly HashSet<int> stopping=new();
    ContextMenuStrip menu;
    readonly WindowIcons taskbar=new(Root,Keys);
    Process watcher;
    ChatInput input;
    bool closing;

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Data {
        public int Size;
        public IntPtr Hwnd;
        public uint Id,Flags,Msg;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Tip;
        public uint State,Mask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct Identity {public int Size;public IntPtr Hwnd;public uint Id;public Guid Guid;}
    [DllImport("shell32.dll",EntryPoint="Shell_NotifyIconW")]static extern bool Notify(uint op,ref Data data);
    [DllImport("shell32.dll")]static extern int Shell_NotifyIconGetRect(ref Identity id,out Rectangle rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr window);

    // Assign one stable shell identity per application, independent of the order of launches.
    static Guid Id(int i)=>new Guid("82b5a196-7f6b-47a9-b5da-39381d7d51d"+i);
    static int Registered(){
        int result=0;
        for(int i=0;i<Keys.Length;i++){
            var id=new Identity{Size=Marshal.SizeOf<Identity>(),Guid=Id(i)};
            if(Shell_NotifyIconGetRect(ref id,out var _)>=0)result|=1<<i;
        }
        return result;
    }
    Data Make(int i)=>new Data{Size=Marshal.SizeOf<Data>(),Hwnd=Handle,Id=(uint)i+1,
        Flags=IconFlags,Msg=Callback,Guid=Id(i),Tip=Names[i]+" (WSL)",Icon=icons[i].Handle,Version=4};
    void Add(int i){
        var d=Make(i);
        if(Notify(0,ref d)||Notify(1,ref d))Notify(4,ref d);
    }
    void Set(int i,bool on){
        if(on==icons.ContainsKey(i))return;
        taskbar.Running(i,on);
        if(on){
            // The repository does not redistribute third-party artwork.
            try { icons[i]=new Icon(Path.Combine(Root,Keys[i]+".ico"),SystemInformation.SmallIconSize); }
            catch (Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException) {
                icons[i]=(Icon)SystemIcons.Application.Clone();
            }
            Add(i);
        }else{
            var d=Make(i);Notify(2,ref d);
            icons[i].Dispose();icons.Remove(i);
        }
    }
    void Line(string line){
        var parts=line.Split(' ',2);
        if(parts.Length!=2)return;
        int chat=parts[0] switch { "qq-reveal"=>0, "wechat-reveal"=>1, _=>-1 };
        if(chat>=0){
            if(icons.ContainsKey(chat)) ChatFiles.Reveal(Keys[chat],parts[1]);
            return;
        }
        if(!parts[1].StartsWith("gui-",StringComparison.Ordinal))return;
        int i=Array.IndexOf(Keys,parts[1][4..]);
        if(i<0)return;
        // Exec sessions (file checks etc.) end independently of the main container.
        if(parts[0] is "start" or "restart" or "unpause")Set(i,true);
        if(parts[0] is "died" or "stop" or "remove" or "exited")Set(i,false);
    }
    internal static ProcessStartInfo Wsl(params string[] cmd){
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"wsl.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory};
        foreach(string arg in new[]{"-d","Ubuntu-26.04","--cd","~","--"}.Concat(cmd))p.ArgumentList.Add(arg);
        return p;
    }
    async void Watch(){
        try{
            var p=Wsl("./.local/bin/wsl-pod-tray-events");
            p.RedirectStandardOutput=true;
            watcher=Process.Start(p);
            while(!closing && await watcher.StandardOutput.ReadLineAsync() is string line){
                if(!closing)Line(line);
            }
        }catch(Exception e){Debug.WriteLine(e.GetType().Name);}
        // A deliberate wsl --shutdown must not be undone by an automatic reconnect.
        finally{if(!closing)Close();}
    }
    static void Launch(int i){
        try{using var p=Process.Start(new ProcessStartInfo(Path.Combine(Root,"launch","WslApp.exe"),Keys[i]){UseShellExecute=true});}
        catch{MessageBox.Show("无法打开 Windows 启动器。","WSL 应用");}
    }
    static void Downloads(int i){
        try{Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","WSL",Names[i])){UseShellExecute=true});}
        catch{MessageBox.Show("未找到下载文件夹。",Names[i]);}
    }
    async void StopApp(int i){
        if(!icons.ContainsKey(i)||!stopping.Add(i))return;
        try{
            if(MessageBox.Show("退出"+Names[i]+"？未完成的传输或通话可能中断。",Names[i]+" (WSL)",
               MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            if(!icons.ContainsKey(i))return;
            using var p=Process.Start(Wsl("/usr/bin/podman","stop","-t","12","gui-"+Keys[i]));
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
            if(p.ExitCode!=0)throw new InvalidOperationException();
        }catch{MessageBox.Show("未能确认退出，请检查应用状态。",Names[i]);}
        finally{stopping.Remove(i);}
    }
    void MenuFor(int i){
        menu?.Dispose();
        menu=new ContextMenuStrip{ShowImageMargin=false};
        menu.Items.Add("打开"+Names[i],null,(_,_)=>Launch(i));
        menu.Items.Add("打开下载文件夹",null,(_,_)=>Downloads(i));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出"+Names[i]+"…",null,(_,_)=>StopApp(i));
        SetForegroundWindow(Handle);
        menu.Show(Cursor.Position);
    }
    protected override void WndProc(ref Message m){
        if(m.Msg==0x312 && input?.HotKey((int)m.WParam)==true)return;
        if(m.Msg==TaskbarCreated&&!closing){
            foreach(int i in icons.Keys)Add(i);
            taskbar.Refresh();
        }
        if(m.Msg==Callback && !closing){
            int data=(int)m.LParam.ToInt64();
            int i=((data>>16)&65535)-1,evt=data&65535;
            if(icons.ContainsKey(i)){
                if(evt==0x400||evt==0x401)Launch(i);
                if(evt==0x7b)MenuFor(i);
            }
            return;
        }
        base.WndProc(ref m);
    }
    protected override void OnFormClosing(FormClosingEventArgs e){
        closing=true;
        foreach(int i in icons.Keys.ToArray())Set(i,false);
        menu?.Dispose();
        input?.Dispose();
        taskbar.Dispose();
        watcher?.Dispose();
        base.OnFormClosing(e);
    }
    protected override void SetVisibleCore(bool value)=>base.SetVisibleCore(false);
    [STAThread] static int Main(string[] args){
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if(args.Contains("--test-qq-files"))return ChatFiles.Test()?0:61;
        if(args.Contains("--status"))return Registered();
        using var gate=new Mutex(true,@"Local\WSL-AppPods-Tray-9235",out bool owner);
        if(!owner)return 0;
        using var tray=new Tray {ShowInTaskbar=false,FormBorderStyle=FormBorderStyle.None};
        _=tray.Handle;
        if(args.Contains("--test")){
            foreach(var k in Keys)tray.Line("start gui-"+k);
            tray.Line("exec_died gui-baidu");
            tray.Line("start gui-qq");
            tray.Line("start gui-unknown");
            int before=Registered();
            foreach(var k in Keys)tray.Line("died gui-"+k);
            return before==31 && Registered()==0 ? 0 : 64+before;
        }
        tray.input=new ChatInput(tray,tray.taskbar.ChatWindow);
        tray.BeginInvoke(new Action(tray.Watch));
        Application.Run(tray);
        return 0;
    }
}
