using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

// Scope file operations to the recognized WSLg chat window. No keyboard hook.
sealed class ChatInput : IDisposable {
    const int PasteId=0x5341;
    readonly Form owner;
    readonly Func<IntPtr,int> identify;
    readonly System.Windows.Forms.Timer timer=new(){Interval=32};
    IntPtr registered, moving, last, maximized;
    Point start;
    Rectangle original, normal;
    bool down, fromExplorer, busy;
    DropZone zone;
    long restoreAfter;
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int l,t,r,b; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int ht,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder b,int size);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    static Rectangle Bounds(IntPtr h) => GetWindowRect(h,out var r)?Rectangle.FromLTRB(r.l,r.t,r.r,r.b):Rectangle.Empty;
    static bool Explorer(IntPtr h){
        var b=new StringBuilder(128);GetClassName(h,b,b.Capacity);
        return b.ToString() is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
    }
    public ChatInput(Form owner,Func<IntPtr,int> identify){
        this.owner=owner;this.identify=identify;
        timer.Tick+=(_,_)=>{try{Tick();}catch(Exception){Release();}};
        timer.Start();
    }
    void Release(){
        if(registered!=0){UnregisterHotKey(owner.Handle,PasteId);registered=0;}
    }
    public void Dispose(){timer.Dispose();Release();zone?.Dispose();}
    public bool HotKey(int id){
        if(id!=PasteId)return false;
        var h=registered;
        if(h!=0 && h==GetForegroundWindow() && identify(h)>=0 && !busy){
            try{Submit(h,Clipboard.GetFileDropList().Cast<string>().ToArray(),null);}
            catch(ExternalException){Notice("暂时无法读取剪贴板，请重试。");}
        }
        return true;
    }
    void Tick(){
        var fg=GetForegroundWindow();
        // The tray has no visible window and may receive no mouse messages.
        // Query only the current left button, independent of its message queue.
        bool left=GetAsyncKeyState(1)<0;
        int interval=left||identify(fg)>=0?16:32;
        if(timer.Interval!=interval)timer.Interval=interval;
        var pos=Cursor.Position;
        bool files=IsClipboardFormatAvailable(15);
        if(registered!=0 && (fg!=registered||!files||identify(fg)<0))Release();
        if(registered==0 && files && fg!=0 && identify(fg)>=0 &&
           RegisterHotKey(owner.Handle,PasteId,0x4002,0x56))registered=fg;

        if(fg!=last){last=fg;normal=Rectangle.Empty;maximized=0;restoreAfter=0;}
        if(fg!=0 && identify(fg)>=0 && !IsIconic(fg)){
            var r=Bounds(fg);
            if(IsZoomed(fg)){maximized=fg;restoreAfter=0;}
            else if(maximized==fg && !normal.IsEmpty){
                if(restoreAfter==0)restoreAfter=Environment.TickCount64+220;
                if(Environment.TickCount64>=restoreAfter){
                    maximized=0;restoreAfter=0;
                    if(r.Width>normal.Width+8 && r.Height>normal.Height+8){
                        _=Restore(fg,normal,r);
                    }
                }
            }else if(!left && r.Width>300 && r.Height>200)normal=r;
        }
        if(!left){
            down=false;moving=0;fromExplorer=false;
            if(zone!=null && !zone.Dropping){zone.Dispose();zone=null;}
            return;
        }
        var hit=GetAncestor(WindowFromPoint(pos),2);
        if(!down){
            down=true;start=pos;fromExplorer=Explorer(hit)||Explorer(fg);
            if(hit!=0 && identify(hit)>=0 && !IsIconic(hit) && !IsZoomed(hit)){
                var r=Bounds(hit);
                int x=pos.X-r.Left, y=pos.Y-r.Top;
                double scale=Math.Max(1,GetDpiForWindow(hit)/96.0);
                if(y>=2 && y<26*scale && x>=45*scale && x<r.Width-112*scale){
                    original=r;moving=hit;fromExplorer=false;
                }
            }
        }
        int dx=pos.X-start.X,dy=pos.Y-start.Y;
        if(Math.Abs(dx)+Math.Abs(dy)<6)return;
        if(moving!=0 && moving==fg && !IsZoomed(fg) && identify(fg)>=0){
            SetWindowPos(moving,0,original.X+dx,original.Y+dy,0,0,0x15);
            return;
        }
        if(!fromExplorer||busy||hit==0)return;
        if(zone!=null && (hit==zone.Handle || zone.Dropping))return;
        zone?.Dispose();zone=null;
        int app=identify(hit);
        if(app<0)return;
        var rect=Bounds(hit);
        if(!rect.Contains(pos))return;
        zone=new DropZone(hit,rect,app==0?"QQ":"微信",Submit);
        zone.Show();
    }

    sealed class DropZone:Form {
        public bool Dropping;
        protected override bool ShowWithoutActivation=>true;
        protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000080;return p;}}
        public DropZone(IntPtr h,Rectangle r,string name,Action<IntPtr,string[],Point?> submit){
            AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false;TopMost=true;BackColor=Color.SteelBlue;Opacity=.17;
            StartPosition=FormStartPosition.Manual;Bounds=r;AllowDrop=true;
            Text="拖入文件到 "+name;
            DragEnter+=(_,e)=>e.Effect=e.Data.GetDataPresent(DataFormats.FileDrop,false)?
                e.AllowedEffect & DragDropEffects.Copy:DragDropEffects.None;
            DragDrop+=(_,e)=>{
                Dropping=true;
                try{
                    Hide();
                    if(e.Data.GetData(DataFormats.FileDrop,false) is string[] paths){
                        e.Effect=DragDropEffects.Copy;
                        submit(h,paths,new Point(e.X,e.Y));
                    }
                }finally{Dropping=false;}
            };
        }
    }
    static async Task<bool> Invoke(int app,object data){
        var p=Tray.Wsl("./.local/bin/wsl-pod-import",app==0?"qq":"wechat");
        p.RedirectStandardInput=true;p.StandardInputEncoding=new UTF8Encoding(false);
        using var proc=Process.Start(p);
        await proc.StandardInput.WriteAsync(JsonSerializer.Serialize(data));
        proc.StandardInput.Close();
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        return proc.ExitCode==0;
    }
    async Task Restore(IntPtr h,Rectangle saved,Rectangle actual){
        try{
            int app=identify(h);
            if(app<0 || GetForegroundWindow()!=h)return;
            if(await Invoke(app,new{op="restore",x=(double)saved.Width/actual.Width,y=(double)saved.Height/actual.Height})
               && GetForegroundWindow()==h && !IsZoomed(h))
                SetWindowPos(h,0,saved.X,saved.Y,saved.Width,saved.Height,0x14);
        }catch(Exception e){Debug.WriteLine(e.GetType().Name);}
    }
    static void Notice(string text)=>MessageBox.Show(text,"文件导入",MessageBoxButtons.OK,MessageBoxIcon.Information);
    async void Submit(IntPtr h,string[] paths,Point? drop){
        if(busy||paths.Length==0)return;
        int app=identify(h);
        if(app<0)return;
        if(drop is Point pt){
            if(GetAncestor(WindowFromPoint(pt),2)!=h)return;
            SetForegroundWindow(h);
        }
        busy=true;
        try{
            string downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
            string[] files=await Task.Run(()=>Stage(downloads,app,paths));
            await Task.Delay(130);
            var rect=Bounds(h);
            if(GetForegroundWindow()!=h || identify(h)!=app || rect.IsEmpty ||
               (drop.HasValue && !rect.Contains(drop.Value))){
                Notice("目标窗口已切换。文件已复制到应用下载目录的「Windows 导入」，请从该处选择。");
                return;
            }
            var pos=drop??rect.Location;
            var request=new {op=drop.HasValue?"drop":"paste",files,
                x=(double)(pos.X-rect.X)/rect.Width,y=(double)(pos.Y-rect.Y)/rect.Height};
            if(!await Invoke(app,request))
                Notice("当前窗口未接收文件。副本已放在应用下载目录的「Windows 导入」，请打开聊天后重试。");
        }catch(Exception e){
            Debug.WriteLine(e.GetType().Name);
            Notice("无法导入。请选择本机普通文件，确认文件可读且磁盘有足够空间。");
        }finally{busy=false;}
    }

    internal static string[] Stage(string downloads,int app,string[] paths){
        if(paths.Length is <1 or >100 || app is <0 or >1)throw new IOException();
        const FileAttributes unsafeType=FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint;
        foreach(var p in paths){
            if(!Path.IsPathFullyQualified(p)||p.StartsWith(@"\\")||p.AsSpan(2).Contains(':')||
               (File.GetAttributes(p)&unsafeType)!=0)throw new IOException();
        }
        string key=app==0?"qq":"wechat";
        var root=ChatFiles.Resolve(downloads,key,".",out bool folder);
        if(root==null||!folder)throw new IOException();
        const string parent="Windows 导入";
        Directory.CreateDirectory(Path.Combine(root,parent));
        if(ChatFiles.Resolve(downloads,key,parent,out folder)==null||!folder)throw new IOException();
        var batch=parent+"/"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..10];
        Directory.CreateDirectory(Path.Combine(root,batch));
        var result=new List<string>();
        foreach(var src in paths){
            var dest=ChatFiles.Resolve(downloads,key,batch,out folder);
            if(dest==null||!folder)throw new IOException();
            string leaf=Path.GetFileName(src);
            for(int n=1;File.Exists(Path.Combine(dest,leaf));n++)
                leaf=Path.GetFileNameWithoutExtension(src)+" ("+n+")"+Path.GetExtension(src);
            File.Copy(src,Path.Combine(dest,leaf),false);
            result.Add(batch+"/"+leaf);
        }
        return result.ToArray();
    }
}
