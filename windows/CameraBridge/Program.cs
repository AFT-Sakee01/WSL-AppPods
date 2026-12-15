using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

if (args.Length != 1 || (args[0] != "stream" && args[0] != "test")) return 64;
bool test = args[0] == "test";
// A closed control pipe or a missing heartbeat must release the camera even if the Linux process stalls.
long last = Environment.TickCount64;
if (!test) {
    var keepAlive = new Thread(() => {
        using var input = Console.OpenStandardInput();
        try {
            while (input.ReadByte() == 1) Interlocked.Exchange(ref last,Environment.TickCount64);
        } finally { Environment.Exit(0); }
    }) { IsBackground=true };
    keepAlive.Start();
}
using var guard = new Timer(_ => {
    if (Environment.TickCount64-Interlocked.Read(ref last) > (test?20000:5000)) Environment.Exit(4);
},null,1000,1000);
try {
    var groups = await MediaFrameSourceGroup.FindAllAsync();
    var group = groups.Where(g => g.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color &&
        (s.MediaStreamType==MediaStreamType.VideoPreview || s.MediaStreamType==MediaStreamType.VideoRecord)))
        .OrderByDescending(g => g.SourceInfos.Any(s=>s.DeviceInformation?.EnclosureLocation?.Panel==Windows.Devices.Enumeration.Panel.Front)).First();
    using var capture = new MediaCapture();
    await capture.InitializeAsync(new MediaCaptureInitializationSettings {
        SourceGroup=group, SharingMode=MediaCaptureSharingMode.SharedReadOnly,
        StreamingCaptureMode=StreamingCaptureMode.Video, MemoryPreference=MediaCaptureMemoryPreference.Cpu
    });
    var source = capture.FrameSources.Values.Where(s=>s.Info.SourceKind==MediaFrameSourceKind.Color)
        .OrderByDescending(s=>s.Info.MediaStreamType==MediaStreamType.VideoPreview).First();
    using var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Yuy2,
        new BitmapSize { Width=640, Height=480 });
    reader.AcquisitionMode=MediaFrameReaderAcquisitionMode.Realtime;
    // Follow the camera's cadence. Coalesce pending frames rather than queue private video in memory.
    using var ready=new SemaphoreSlim(0,1);
    void OnFrame(MediaFrameReader r,MediaFrameArrivedEventArgs e) {
        try { ready.Release(); } catch (SemaphoreFullException) {} catch (ObjectDisposedException) {}
    }
    reader.FrameArrived+=OnFrame;
    var status=await reader.StartAsync();
    if(status!=MediaFrameReaderStartStatus.Success) { Console.Error.WriteLine(status);return 2; }
    using var output = Console.OpenStandardOutput();
    byte[] data=new byte[640*480*2];
    var buffer=data.AsBuffer();
    int frames=0;
    long received=Environment.TickCount64;
    while(Environment.TickCount64-received < 6000) {
        if (!await ready.WaitAsync(1000)) continue;
        using var frame=reader.TryAcquireLatestFrame();
        using var bitmap=frame?.VideoMediaFrame?.SoftwareBitmap;
        if(bitmap==null) continue;
        if(bitmap.BitmapPixelFormat!=BitmapPixelFormat.Yuy2 || bitmap.PixelWidth!=640 || bitmap.PixelHeight!=480) {
            Console.Error.WriteLine($"Unexpected format {bitmap.BitmapPixelFormat} {bitmap.PixelWidth}x{bitmap.PixelHeight}");return 3;
        }
        bitmap.CopyToBuffer(buffer);
        received=Environment.TickCount64;
        if(!test) output.Write(data);
        else if(++frames==4) {
            Console.Error.WriteLine("Camera OK: 4 YUY2 frames 640x480 in memory");
            reader.FrameArrived-=OnFrame;
            await reader.StopAsync();return 0;
        }
    }
    return 5;
} catch(Exception e) { Console.Error.WriteLine($"{e.GetType().Name}: {e.HResult:X8}");return 1; }
