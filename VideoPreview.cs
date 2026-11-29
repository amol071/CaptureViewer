using System.Runtime.InteropServices;
using DirectShowLib;

namespace CaptureViewer;

public sealed record VideoFormat(int CapsIndex, int Width, int Height, double MaxFps, string Subtype)
{
    public override string ToString() => $"{Width}x{Height} @ {MaxFps:0.##} fps  {Subtype}";
}

/// <summary>
/// DirectShow preview: capture pin -> (decoder if needed) -> sample grabber -> VMR9 drawn straight into a WinForms control.
/// No reference clock is set on the graph, so frames are shown the moment they arrive (no scheduling delay).
/// The grabber hands raw frames to screenshots and recording; it does no work when nobody is listening.
/// </summary>
public sealed class VideoPreview : IDisposable
{
    IFilterGraph2? graph;
    IBaseFilter? source;
    IBaseFilter? renderer;
    ISampleGrabber? grabber;
    FrameGrabberCallback? callback;
    TaskCompletionSource<byte[]?>? pendingShot;

    /// <summary>Format of frames delivered to <see cref="FrameSink"/> and screenshots. Null if frame capture is unavailable.</summary>
    public FrameFormat? Frame { get; private set; }

    /// <summary>Called on the capture thread for every frame. Must copy the data and return quickly.</summary>
    public Action<IntPtr, int>? FrameSink { get; set; }

    public static List<DsDevice> GetDevices() =>
        DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice).ToList();

    public static List<VideoFormat> GetFormats(DsDevice device)
    {
        var result = new List<VideoFormat>();
        var g = (IFilterGraph2)new FilterGraph();
        var builder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
        IBaseFilter? src = null;
        try
        {
            builder.SetFiltergraph(g);
            if (g.AddSourceFilterForMoniker(device.Mon, null, device.Name, out src) < 0) return result;

            var cfg = GetStreamConfig(builder, src);
            if (cfg == null) return result;

            cfg.GetNumberOfCapabilities(out int count, out int size);
            IntPtr caps = Marshal.AllocCoTaskMem(size);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (cfg.GetStreamCaps(i, out AMMediaType mt, caps) < 0) continue;
                    try
                    {
                        if (mt.formatType != FormatType.VideoInfo || mt.formatPtr == IntPtr.Zero) continue;

                        var vih = Marshal.PtrToStructure<VideoInfoHeader>(mt.formatPtr)!;
                        var scc = Marshal.PtrToStructure<VideoStreamConfigCaps>(caps)!;
                        long interval = scc.MinFrameInterval > 0 ? scc.MinFrameInterval : vih.AvgTimePerFrame;
                        double fps = interval > 0 ? 10_000_000.0 / interval : 0;

                        var f = new VideoFormat(i, vih.BmiHeader.Width, Math.Abs(vih.BmiHeader.Height), fps, SubtypeName(mt.subType));
                        if (!result.Any(x => x.ToString() == f.ToString())) result.Add(f);
                    }
                    finally { DsUtils.FreeAMMediaType(mt); }
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(caps);
                Marshal.ReleaseComObject(cfg);
            }
        }
        finally
        {
            if (src != null) Marshal.ReleaseComObject(src);
            Marshal.ReleaseComObject(builder);
            Marshal.ReleaseComObject(g);
        }
        return result;
    }

    public void Start(DsDevice device, VideoFormat? format, Control host, bool keepAspectRatio = true)
    {
        // Prefer YUY2 frames (cheap to record), then RGB32, then no frame capture at all.
        Exception? last = null;
        foreach (var subtype in new Guid?[] { MediaSubType.YUY2, MediaSubType.RGB32, null })
        {
            string mode = subtype == null ? "no frame capture" : subtype == MediaSubType.YUY2 ? "YUY2 frames" : "RGB32 frames";
            try
            {
                Build(device, format, host, keepAspectRatio, subtype);
                Log.Info($"Video graph running with {mode}");
                return;
            }
            catch (Exception ex)
            {
                Log.Warn($"Video graph with {mode} failed: {ex.Message}");
                last = ex;
                Stop();
            }
        }
        throw last ?? new InvalidOperationException("Could not start video.");
    }

    void Build(DsDevice device, VideoFormat? format, Control host, bool keepAspectRatio, Guid? grabSubtype)
    {
        Stop();
        graph = (IFilterGraph2)new FilterGraph();
        var builder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
        try
        {
            Check(builder.SetFiltergraph(graph), "SetFiltergraph");
            Check(graph.AddSourceFilterForMoniker(device.Mon, null, device.Name, out source), "Open video device");

            if (format != null) ApplyFormat(builder, source, format);

            IBaseFilter? grabFilter = null;
            if (grabSubtype is Guid subtype)
            {
                grabber = (ISampleGrabber)new SampleGrabber();
                var mt = new AMMediaType { majorType = MediaType.Video, subType = subtype, formatType = FormatType.VideoInfo };
                try { Check(grabber.SetMediaType(mt), "Grabber media type"); }
                finally { DsUtils.FreeAMMediaType(mt); }
                grabber.SetBufferSamples(false);
                grabber.SetOneShot(false);
                callback = new FrameGrabberCallback(this);
                Check(grabber.SetCallback(callback, 1), "Grabber callback");
                grabFilter = (IBaseFilter)grabber;
                Check(graph.AddFilter(grabFilter, "Frame grabber"), "Add grabber");
            }

            renderer = (IBaseFilter)new VideoMixingRenderer9();
            Check(graph.AddFilter(renderer, "VMR9"), "Add renderer");

            // Render the capture pin directly (no Smart Tee / preview pin, which adds latency on some cards).
            Check(builder.RenderStream(PinCategory.Capture, MediaType.Video, source, grabFilter, renderer), "Connect video");

            if (grabber != null) Frame = ReadGrabberFormat(grabber);

            (renderer as IVMRAspectRatioControl9)?.SetAspectRatioMode(keepAspectRatio ? VMRAspectRatioMode.LetterBox : VMRAspectRatioMode.None);

            // Key for low latency: no reference clock -> renderer presents each frame immediately.
            Check(((IMediaFilter)graph).SetSyncSource(null), "SetSyncSource");

            var window = (IVideoWindow)graph;
            Check(window.put_Owner(host.Handle), "put_Owner");
            Check(window.put_WindowStyle(WindowStyle.Child | WindowStyle.ClipSiblings | WindowStyle.ClipChildren), "put_WindowStyle");
            window.put_MessageDrain(host.Handle); // forward mouse/keyboard from the video window to our panel
            Resize(host.ClientSize);
            window.put_Visible(OABool.True);

            Check(((IMediaControl)graph).Run(), "Run graph");
        }
        finally
        {
            Marshal.ReleaseComObject(builder);
        }
    }

    static FrameFormat? ReadGrabberFormat(ISampleGrabber g)
    {
        var mt = new AMMediaType();
        if (g.GetConnectedMediaType(mt) < 0) return null;
        try
        {
            if (mt.formatType != FormatType.VideoInfo || mt.formatPtr == IntPtr.Zero) return null;
            var vih = Marshal.PtrToStructure<VideoInfoHeader>(mt.formatPtr)!;
            bool yuy2 = mt.subType == MediaSubType.YUY2;
            int width = vih.BmiHeader.Width;
            int height = Math.Abs(vih.BmiHeader.Height);
            if (width <= 0 || height <= 0) return null;

            int stride = width * (yuy2 ? 2 : 4);
            if (mt.sampleSize > 0 && mt.sampleSize / height > stride) stride = mt.sampleSize / height;
            double fps = vih.AvgTimePerFrame > 0 ? 10_000_000.0 / vih.AvgTimePerFrame : 60;

            return new FrameFormat(width, height, stride,
                yuy2 ? FramePixelFormat.Yuy2 : FramePixelFormat.Bgra32,
                BottomUp: !yuy2 && vih.BmiHeader.Height > 0, fps);
        }
        finally { DsUtils.FreeAMMediaType(mt); }
    }

    internal void OnFrame(IntPtr buffer, int length)
    {
        try
        {
            FrameSink?.Invoke(buffer, length);
            var shot = Interlocked.Exchange(ref pendingShot, null);
            if (shot != null)
            {
                var data = new byte[length];
                Marshal.Copy(buffer, data, 0, length);
                shot.TrySetResult(data);
            }
        }
        catch { }
    }

    /// <summary>Copies the next frame. Returns null if no frame arrives in time or capture is unavailable.</summary>
    public async Task<byte[]?> GrabFrameAsync(int timeoutMs = 1500)
    {
        if (graph == null || Frame == null) return null;
        var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref pendingShot, tcs)?.TrySetResult(null);
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (done != tcs.Task) tcs.TrySetResult(null);
        return await tcs.Task;
    }

    public void Resize(Size size)
    {
        if (graph is IVideoWindow w)
            w.SetWindowPosition(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height));
    }

    /// <summary>Hides or shows the mouse pointer while it is over the video.</summary>
    public void HideCursor(bool hide)
    {
        if (graph is IVideoWindow w)
            try { w.HideCursor(hide ? OABool.True : OABool.False); } catch { }
    }

    public void Stop()
    {
        if (graph != null)
        {
            try { ((IMediaControl)graph).Stop(); } catch { }
            try
            {
                var w = (IVideoWindow)graph;
                w.put_Visible(OABool.False);
                w.put_MessageDrain(IntPtr.Zero);
                w.put_Owner(IntPtr.Zero);
            }
            catch { }
        }
        if (grabber != null)
        {
            try { grabber.SetCallback(null, 1); } catch { }
            Marshal.ReleaseComObject(grabber);
            grabber = null;
        }
        callback = null;
        Frame = null;
        Interlocked.Exchange(ref pendingShot, null)?.TrySetResult(null);
        if (renderer != null) { Marshal.ReleaseComObject(renderer); renderer = null; }
        if (source != null) { Marshal.ReleaseComObject(source); source = null; }
        if (graph != null) { Marshal.ReleaseComObject(graph); graph = null; }
    }

    public void Dispose() => Stop();

    static void ApplyFormat(ICaptureGraphBuilder2 builder, IBaseFilter src, VideoFormat f)
    {
        var cfg = GetStreamConfig(builder, src);
        if (cfg == null) return;
        cfg.GetNumberOfCapabilities(out _, out int size);
        IntPtr caps = Marshal.AllocCoTaskMem(size);
        try
        {
            Check(cfg.GetStreamCaps(f.CapsIndex, out AMMediaType mt, caps), "GetStreamCaps");
            try
            {
                var vih = Marshal.PtrToStructure<VideoInfoHeader>(mt.formatPtr)!;
                var scc = Marshal.PtrToStructure<VideoStreamConfigCaps>(caps)!;
                if (scc.MinFrameInterval > 0) vih.AvgTimePerFrame = scc.MinFrameInterval; // highest fps for this mode
                Marshal.StructureToPtr(vih, mt.formatPtr, false);
                Check(cfg.SetFormat(mt), "Set video format");
            }
            finally { DsUtils.FreeAMMediaType(mt); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(caps);
            Marshal.ReleaseComObject(cfg);
        }
    }

    static IAMStreamConfig? GetStreamConfig(ICaptureGraphBuilder2 builder, IBaseFilter src)
    {
        int hr = builder.FindInterface(PinCategory.Capture, MediaType.Video, src, typeof(IAMStreamConfig).GUID, out object o);
        return hr >= 0 ? o as IAMStreamConfig : null;
    }

    static string SubtypeName(Guid g)
    {
        if (g == MediaSubType.MJPG) return "MJPG";
        if (g == MediaSubType.YUY2) return "YUY2";
        if (g == MediaSubType.NV12) return "NV12";
        if (g == MediaSubType.RGB24) return "RGB24";
        if (g == MediaSubType.RGB32) return "RGB32";
        var b = g.ToByteArray();
        string fourcc = System.Text.Encoding.ASCII.GetString(b, 0, 4);
        return fourcc.All(c => c >= 32 && c < 127) ? fourcc.Trim() : "Other";
    }

    static void Check(int hr, string step)
    {
        if (hr < 0) throw new InvalidOperationException($"{step} failed (0x{hr:X8}). {DsError.GetErrorText(hr)}");
    }
}

/// <summary>Receives frames from the DirectShow sample grabber (called on the capture thread).</summary>
[ComVisible(true)]
public sealed class FrameGrabberCallback : ISampleGrabberCB
{
    readonly VideoPreview owner;

    public FrameGrabberCallback(VideoPreview owner) => this.owner = owner;

    public int SampleCB(double sampleTime, IMediaSample sample) => 0;

    public int BufferCB(double sampleTime, IntPtr buffer, int bufferLength)
    {
        owner.OnFrame(buffer, bufferLength);
        return 0;
    }
}
