using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// A chat request contains only a relative path. Do not dispatch the file via ShellExecute.
internal static class ChatFiles {
    static readonly UTF8Encoding StrictUtf8 = new(false,true);
    static readonly Regex Device = new(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly string Downloads = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SHParseDisplayName(string path, IntPtr context, out IntPtr pidl, uint flags, IntPtr attributes);
    [DllImport("shell32.dll")]
    static extern int SHOpenFolderAndSelectItems(IntPtr pidl, uint count, IntPtr children, uint flags);

    static bool IsLocal(string path, out bool folder) {
        var attr=File.GetAttributes(path);
        folder=(attr & FileAttributes.Directory)!=0;
        return (attr & (FileAttributes.ReparsePoint|FileAttributes.Device))==0;
    }

    internal static string Resolve(string downloads,string app,string relative,out bool folder) {
        folder=false;
        var leaf=app switch { "qq"=>"QQ", "wechat"=>"微信", _=>null };
        if(leaf==null)return null;
        if(string.IsNullOrEmpty(relative) || relative.Length>3000 || relative.Contains('\\')) return null;
        var path=downloads;
        foreach(var name in new[]{"WSL",leaf}) {
            path=Path.Combine(path,name);
            if(!IsLocal(path,out folder)||!folder)return null;
        }
        if(relative==".")return path;
        foreach(var part in relative.Split('/')) {
            if(!folder || part.Length is 0 or >255 || part.EndsWith('.') || part.EndsWith(' ') ||
               part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || Device.IsMatch(part))return null;
            path=Path.Combine(path,part);
            if(!IsLocal(path,out folder))return null;
        }
        return path;
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    static int request;
    static void Release(object obj) {
        if(obj!=null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
    static IntPtr Match(object collection,string folder,string file) {
        dynamic windows=collection;
        int count=windows.Count;
        for(int i=0;i<count;i++){
            dynamic window=null,doc=null,items=null,item=null;
            try {
                window=windows.Item(i);
                if((object)window==null)continue;
                if(!Uri.TryCreate((string)window.LocationURL,UriKind.Absolute,out Uri url)
                    || !url.IsFile || url.IsUnc ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(url.LocalPath),folder,StringComparison.OrdinalIgnoreCase))
                    continue;
                var h=(IntPtr)(long)window.HWND;
                GetWindowThreadProcessId(h,out uint pid);
                using var process=Process.GetProcessById((int)pid);
                if(!string.Equals(process.MainModule?.FileName,Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),StringComparison.OrdinalIgnoreCase)) continue;
                if(file!=null){
                    doc=window.Document;
                    items=doc.SelectedItems();
                    if(items.Count!=1)continue;
                    item=items.Item(0);
                    if(!string.Equals((string)item.Path,file,StringComparison.OrdinalIgnoreCase))continue;
                }
                return h;
            }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            finally{Release((object)item);Release((object)items);Release((object)doc);Release((object)window);}
        }
        return IntPtr.Zero;
    }
    static async Task Present(string directory,string file,int serial,IntPtr origin) {
        dynamic shell=null,windows=null;
        try {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            windows=shell.Windows();
            // Explorer navigation is asynchronous. Only raise the actual matching selection.
            foreach(int delay in new[]{90,140,180,230,350,500,650,800}){
                await Task.Delay(delay);
                if(serial!=request)return;
                IntPtr h=Match((object)windows,directory,file);
                if(h==IntPtr.Zero)continue;
                if(IsIconic(h)){ShowWindowAsync(h,9);await Task.Delay(100);}
                if(serial!=request || GetForegroundWindow()==h)return;
                if(GetForegroundWindow()!=origin && GetForegroundWindow()!=IntPtr.Zero)return;
                SetForegroundWindow(h);
                if(GetForegroundWindow()!=h){
                    // The foreground lock may reject activation by a background tray.
                    // Raise this one window without leaving it always on top.
                    const uint flags=0x13; // NOSIZE | NOMOVE | NOACTIVATE
                    if(SetWindowPos(h,new IntPtr(-1),0,0,0,0,flags))
                        SetWindowPos(h,new IntPtr(-2),0,0,0,0,flags);
                }
                return;
            }
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        finally{Release((object)windows);Release((object)shell);}
    }

    internal static void Reveal(string app,string encoded) {
        if(encoded.Length is 0 or >4000)return;
        try {
            var relative=StrictUtf8.GetString(Convert.FromBase64String(encoded));
            var path=Resolve(Downloads,app,relative,out bool folder);
            if(path==null)return;
            var origin=GetForegroundWindow();
            int serial=++request;
            if(folder) {
                using var explorer=Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){
                    UseShellExecute=false,ArgumentList={path}});
                _=Present(path,null,serial,origin);
                return;
            }
            // Zero children: the absolute PIDL is the item to select in its parent.
            if(SHParseDisplayName(path,IntPtr.Zero,out var item,0,IntPtr.Zero)<0 || item==IntPtr.Zero)return;
            try { if(SHOpenFolderAndSelectItems(item,0,IntPtr.Zero,0)>=0)
                _=Present(Path.GetDirectoryName(path),path,serial,origin); }
            finally { Marshal.FreeCoTaskMem(item); }
        } catch(Exception ex) { Debug.WriteLine(ex.GetType().Name); }
    }

    internal static bool Test() {
        var temp=Directory.CreateTempSubdirectory("qq-files-");
        try {
        var dir=Directory.CreateDirectory(Path.Combine(temp.FullName,"WSL","QQ","中文 子目录"));
        string file=Path.Combine(dir.FullName,"a, b.txt");
        File.WriteAllText(file,"sample");
        var staged=ChatInput.Stage(temp.FullName,0,new[]{file,file});
        if(staged.Length!=2 || staged[0]==staged[1])return false;
        foreach(var name in staged)
            if(File.ReadAllText(Resolve(temp.FullName,"qq",name,out _))!="sample")return false;
        try{ChatInput.Stage(temp.FullName,0,new[]{dir.FullName});return false;}catch(IOException){}

        if(Resolve(temp.FullName,"qq","中文 子目录/a, b.txt",out var folder)!=file || folder)return false;
        if(Resolve(temp.FullName,"qq","中文 子目录",out folder)!=dir.FullName || !folder)return false;
        foreach(var bad in new[]{"../other","./x","/x","C:/Windows","x:y","\\\\host","NUL","x.","x "})
            if(Resolve(temp.FullName,"qq",bad,out _)!=null)return false;
        return true;
        } finally { temp.Delete(true); }
    }
}
