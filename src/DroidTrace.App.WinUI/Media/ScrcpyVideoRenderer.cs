using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D10;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace DroidTrace.App.WinUI.Media;

/// <summary>
/// 基于 Windows 原生 Media Foundation (H.264/H.265 低延迟硬件解码) + Direct3D 11 VideoProcessor (GPU NV12→BGRA)
/// + DXGI Composition SwapChain + WinUI 3 <see cref="SwapChainPanel"/> 的低延迟零拷贝渲染器。
/// </summary>
public sealed unsafe class ScrcpyVideoRenderer : IDisposable
{
    private static readonly Guid IidSwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");
    private static readonly Guid ClsidMsH264DecoderMft = new("62CE7E72-4C71-4D20-B15D-452831A87D9D");
    private static readonly Guid CodecApiAvLowLatencyMode = new("9C27891A-ED7A-40E1-88E8-B22727A024EE");
    private static readonly HRESULT MfENotAccepting = new(unchecked((int)0xC00D36B5));
    private static readonly HRESULT MfETransformNeedMoreInput = new(unchecked((int)0xC00D6D72));
    private static readonly HRESULT MfETransformStreamChange = new(unchecked((int)0xC00D6D61));

    private static int _mfRefCount;
    private static readonly object _mfInitGate = new();

    private readonly object _renderGate = new();
    private bool _disposed;
    private bool _mfStarted;

    // D3D11 & DXGI
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private ID3D11VideoDevice* _videoDevice;
    private ID3D11VideoContext* _videoContext;
    private IDXGISwapChain1* _swapChain;
    private ID3D11VideoProcessorEnumerator* _vpEnum;
    private ID3D11VideoProcessor* _vp;
    private ID3D11VideoProcessorOutputView* _vpOutputView;
    private ID3D11Texture2D* _uploadNv12Tex;
    private int _uploadW;
    private int _uploadH;
    private ID3D11Texture2D* _stagingBgraTex;
    private int _stagingW;
    private int _stagingH;
    private ID3D11Texture2D* _lastFrameBgraTex;
    private int _lastFrameW;
    private int _lastFrameH;

    // Media Foundation
    private IMFDXGIDeviceManager* _dxgiManager;
    private uint _resetToken;
    private IMFTransform* _decoder;
    private bool _decoderProvidesSamples;
    private bool _isHardwareDecoder;
    private bool _d3dManagerBound;
    private Guid _videoSubtype;

    // 尺寸与码流状态
    private int _swapWidth;
    private int _swapHeight;
    private double _panelDipWidth;
    private double _panelDipHeight;
    private int _codedWidth;
    private int _codedHeight;
    private int _displayWidth;
    private int _displayHeight;
    private int _cropX;
    private int _cropY;
    private byte[]? _codecConfig;
    private bool _awaitingKeyFrame = true;

    // FPS 统计
    private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
    private int _fpsFrameCount;
    private double _currentFps;
    private long _totalFrames;

    // 当前绑定的 SwapChainPanel（弱引用，避免阻止 UI 回收）
    private WeakReference<SwapChainPanel>? _attachedPanel;

    public int VideoWidth => Volatile.Read(ref _displayWidth);
    public int VideoHeight => Volatile.Read(ref _displayHeight);
    public double CurrentFps => Volatile.Read(ref _currentFps);
    public long TotalFrames => Volatile.Read(ref _totalFrames);
    public bool IsHardwareAccelerated => _isHardwareDecoder && _d3dManagerBound;
    public string DecoderName { get; private set; } = "MediaFoundation";

    /// <summary>首帧或分辨率变化 / FPS 刷新时回调。</summary>
    public event Action<int, int, double, bool>? FrameMetricsUpdated;

    /// <summary>初始化 D3D11 设备、DXGI SwapChain 与 Media Foundation H.264/H.265 低延迟解码器。</summary>
    public void Initialize(int initialWidth, int initialHeight, string codecId = "h264")
    {
        lock (_renderGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureMfStarted();

            _videoSubtype = codecId.Equals("h265", StringComparison.OrdinalIgnoreCase)
                            || codecId.Equals("hevc", StringComparison.OrdinalIgnoreCase)
                ? PInvoke.MFVideoFormat_HEVC
                : PInvoke.MFVideoFormat_H264;

            var w = Math.Max(16, initialWidth);
            var h = Math.Max(16, initialHeight);
            _codedWidth = w;
            _codedHeight = h;
            _displayWidth = w;
            _displayHeight = h;

            CreateD3D11AndSwapChain(w, h);
            CreateDecoder(w, h);
        }
    }

    /// <summary>将 DXGI Composition SwapChain 绑定到 WinUI 3 <see cref="SwapChainPanel"/>（必须在 UI 线程调用）。</summary>
    public void AttachToPanel(SwapChainPanel? panel)
    {
        IDXGISwapChain1* sc;
        lock (_renderGate)
        {
            if (_disposed || _swapChain is null)
                return;
            sc = _swapChain;
            sc->AddRef();
        }

        try
        {
            // 先从旧面板解绑（如果已切换）
            if (_attachedPanel is not null && _attachedPanel.TryGetTarget(out var prev) && !ReferenceEquals(prev, panel))
                SetPanelSwapChain(prev, IntPtr.Zero);

            if (panel is not null)
            {
                SetPanelSwapChain(panel, (IntPtr)sc);
                _attachedPanel = new WeakReference<SwapChainPanel>(panel);
                if (panel.ActualWidth > 0 && panel.ActualHeight > 0)
                    UpdatePanelTransform(panel.ActualWidth, panel.ActualHeight);
            }
            else
            {
                _attachedPanel = null;
            }
        }
        finally
        {
            sc->Release();
        }
    }

    /// <summary>
    /// 根据 <see cref="SwapChainPanel"/> 当前 DIP 布局尺寸设置 <c>IDXGISwapChain2::SetMatrixTransform</c>，
    /// 使完整视频缓冲区精准缩放铺满面板（兼容任意高 DPI 与窗口缩放，零裁切、零拉伸）。
    /// </summary>
    public void UpdatePanelTransform(double panelDipWidth, double panelDipHeight)
    {
        if (panelDipWidth <= 0 || panelDipHeight <= 0)
            return;

        lock (_renderGate)
        {
            var changed = Math.Abs(_panelDipWidth - panelDipWidth) > 0.5
                       || Math.Abs(_panelDipHeight - panelDipHeight) > 0.5;
            _panelDipWidth = panelDipWidth;
            _panelDipHeight = panelDipHeight;
            ApplySwapChainMatrixLocked();
            if (changed && Volatile.Read(ref _totalFrames) > 0)
                RepresentLastFrameLocked();
        }
    }

    private void RepresentLastFrameLocked()
    {
        if (_disposed || _swapChain is null || _context is null || _lastFrameBgraTex is null
            || _lastFrameW != _swapWidth || _lastFrameH != _swapHeight)
        {
            return;
        }

        ID3D11Texture2D* backBuffer = null;
        try
        {
            var texIid = typeof(ID3D11Texture2D).GUID;
            if (_swapChain->GetBuffer(0, &texIid, (void**)&backBuffer).Succeeded && backBuffer is not null)
            {
                _context->CopyResource((ID3D11Resource*)backBuffer, (ID3D11Resource*)_lastFrameBgraTex);
                _swapChain->Present(0, 0);
            }
        }
        finally
        {
            Release(ref backBuffer);
        }
    }

    private void SaveLastFrameLocked()
    {
        if (_disposed || _swapChain is null || _device is null || _context is null || _swapWidth <= 0 || _swapHeight <= 0)
            return;

        if (_lastFrameBgraTex is null || _lastFrameW != _swapWidth || _lastFrameH != _swapHeight)
        {
            Release(ref _lastFrameBgraTex);
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)_swapWidth,
                Height = (uint)_swapHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = 0,
                CPUAccessFlags = 0,
                MiscFlags = 0,
            };
            ID3D11Texture2D* tex = null;
            if (_device->CreateTexture2D(&desc, null, &tex).Succeeded && tex is not null)
            {
                _lastFrameBgraTex = tex;
                _lastFrameW = _swapWidth;
                _lastFrameH = _swapHeight;
            }
        }

        if (_lastFrameBgraTex is null)
            return;

        ID3D11Texture2D* backBuffer = null;
        try
        {
            var texIid = typeof(ID3D11Texture2D).GUID;
            if (_swapChain->GetBuffer(0, &texIid, (void**)&backBuffer).Succeeded && backBuffer is not null)
                _context->CopyResource((ID3D11Resource*)_lastFrameBgraTex, (ID3D11Resource*)backBuffer);
        }
        finally
        {
            Release(ref backBuffer);
        }
    }

    private void ApplySwapChainMatrixLocked()
    {
        if (_disposed || _swapChain is null || _swapWidth <= 0 || _swapHeight <= 0
            || _panelDipWidth <= 0 || _panelDipHeight <= 0)
        {
            return;
        }

        IDXGISwapChain2* sc2 = null;
        try
        {
            var iid = typeof(IDXGISwapChain2).GUID;
            if (_swapChain->QueryInterface(&iid, (void**)&sc2).Failed || sc2 is null)
                return;

            var matrix = new DXGI_MATRIX_3X2_F
            {
                _11 = (float)(_panelDipWidth / _swapWidth),
                _12 = 0f,
                _21 = 0f,
                _22 = (float)(_panelDipHeight / _swapHeight),
                _31 = 0f,
                _32 = 0f,
            };
            sc2->SetMatrixTransform(&matrix);
        }
        finally
        {
            Release(ref sc2);
        }
    }

    /// <summary>将一包 scrcpy 视频帧（Config / IDR / P 帧）送入硬件解码器并立即渲染上屏。</summary>
    public void FeedPacket(byte[] payload, long ptsMicros, bool isConfig, bool isKeyFrame)
    {
        if (payload.Length == 0)
            return;

        bool notifyMetrics = false;
        int outW = 0, outH = 0;
        double outFps = 0;
        bool outHw = false;

        lock (_renderGate)
        {
            if (_disposed || _decoder is null || _swapChain is null)
                return;

            if (isConfig)
            {
                _codecConfig = payload;
                _awaitingKeyFrame = true;
                return;
            }

            if (_awaitingKeyFrame && !isKeyFrame)
                return;

            byte[] frameBytes = payload;
            if (isKeyFrame)
            {
                _awaitingKeyFrame = false;
                if (_codecConfig is { Length: > 0 })
                {
                    frameBytes = new byte[_codecConfig.Length + payload.Length];
                    System.Buffer.BlockCopy(_codecConfig, 0, frameBytes, 0, _codecConfig.Length);
                    System.Buffer.BlockCopy(payload, 0, frameBytes, _codecConfig.Length, payload.Length);
                }
            }

            var rendered = DecodeFrameInternal(frameBytes, ptsMicros, isKeyFrame);
            if (rendered)
            {
                var total = Interlocked.Increment(ref _totalFrames);
                _fpsFrameCount++;
                var elapsedMs = _fpsWatch.ElapsedMilliseconds;
                if (total == 1 || elapsedMs >= 500)
                {
                    if (elapsedMs >= 500)
                    {
                        var fps = _fpsFrameCount * 1000.0 / elapsedMs;
                        Volatile.Write(ref _currentFps, fps);
                        _fpsFrameCount = 0;
                        _fpsWatch.Restart();
                    }
                    notifyMetrics = true;
                    outW = _displayWidth;
                    outH = _displayHeight;
                    outFps = Volatile.Read(ref _currentFps);
                    outHw = IsHardwareAccelerated;
                }
            }
        }

        if (notifyMetrics)
            FrameMetricsUpdated?.Invoke(outW, outH, outFps, outHw);
    }

    /// <summary>当设备旋转或视频流尺寸改变（收到 scrcpy session 包）时重置解码流尺寸。</summary>
    public void HandleResolutionChanged(int newWidth, int newHeight)
    {
        if (newWidth <= 0 || newHeight <= 0)
            return;

        lock (_renderGate)
        {
            if (_disposed || _decoder is null)
                return;

            _codedWidth = newWidth;
            _codedHeight = newHeight;
            _displayWidth = newWidth;
            _displayHeight = newHeight;
            _cropX = 0;
            _cropY = 0;
            _awaitingKeyFrame = true;

            _decoder->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_FLUSH, 0);
            EnsureSwapChainSize(newWidth, newHeight);
        }

        FrameMetricsUpdated?.Invoke(newWidth, newHeight, Volatile.Read(ref _currentFps), IsHardwareAccelerated);
    }

    /// <summary>从当前 SwapChain BackBuffer 零等待截取最新一帧 PNG（供 Agent get_screen 秒级观屏）。</summary>
    public Task<byte[]?> CaptureLatestPngAsync(CancellationToken ct = default)
    {
        var bgra = CopyBackBufferBgra(out var w, out var h);
        if (bgra is null || w <= 0 || h <= 0)
            return Task.FromResult<byte[]?>(null);

        return BgraPngEncoder.EncodeAsync(bgra, w, h, ct);
    }

    private byte[]? CopyBackBufferBgra(out int w, out int h)
    {
        w = 0;
        h = 0;
        lock (_renderGate)
        {
            if (_disposed || _swapChain is null || _device is null || _context is null || Volatile.Read(ref _totalFrames) == 0)
                return null;

            w = _swapWidth;
            h = _swapHeight;
            if (w <= 0 || h <= 0)
                return null;

            ID3D11Texture2D* backBuffer = null;
            try
            {
                var texIid = typeof(ID3D11Texture2D).GUID;
                var hr = _swapChain->GetBuffer(0, &texIid, (void**)&backBuffer);
                if (hr.Failed || backBuffer is null)
                    return null;

                EnsureStagingTexture(w, h);
                if (_stagingBgraTex is null)
                    return null;

                _context->CopyResource((ID3D11Resource*)_stagingBgraTex, (ID3D11Resource*)backBuffer);

                D3D11_MAPPED_SUBRESOURCE mapped = default;
                hr = _context->Map((ID3D11Resource*)_stagingBgraTex, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped);
                if (hr.Failed || mapped.pData is null)
                    return null;

                try
                {
                    var rowBytes = w * 4;
                    var bgra = new byte[rowBytes * h];
                    var srcBase = (byte*)mapped.pData;
                    fixed (byte* dstBase = bgra)
                    {
                        for (var y = 0; y < h; y++)
                        {
                            System.Buffer.MemoryCopy(
                                srcBase + (long)y * mapped.RowPitch,
                                dstBase + (long)y * rowBytes,
                                rowBytes,
                                rowBytes);
                        }
                    }
                    return bgra;
                }
                finally
                {
                    _context->Unmap((ID3D11Resource*)_stagingBgraTex, 0);
                }
            }
            finally
            {
                Release(ref backBuffer);
            }
        }
    }

    // ---------------- D3D11 & DXGI 初始化 ----------------

    private void CreateD3D11AndSwapChain(int width, int height)
    {
        D3D_FEATURE_LEVEL[] levels =
        [
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1,
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0,
            D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_1,
        ];

        var flags = D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT
                  | D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT;

        ID3D11Device* dev = null;
        ID3D11DeviceContext* ctx = null;
        D3D_FEATURE_LEVEL actualLevel = default;
        HRESULT hr;

        fixed (D3D_FEATURE_LEVEL* pLevels = levels)
        {
            hr = PInvoke.D3D11CreateDevice(
                null,
                D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE,
                HMODULE.Null,
                flags,
                pLevels,
                (uint)levels.Length,
                PInvoke.D3D11_SDK_VERSION,
                &dev,
                &actualLevel,
                &ctx);

            if (hr.Failed)
            {
                // 虚拟机 / 无硬件 GPU 时优雅回退到 WARP
                hr = PInvoke.D3D11CreateDevice(
                    null,
                    D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP,
                    HMODULE.Null,
                    D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT
                    | D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
                    pLevels,
                    (uint)levels.Length,
                    PInvoke.D3D11_SDK_VERSION,
                    &dev,
                    &actualLevel,
                    &ctx);
            }
        }

        ThrowIfFailed(hr, "创建 Direct3D 11 设备失败");
        _device = dev;
        _context = ctx;

        // 启用 D3D11 多线程保护（MF 硬件解码线程与渲染线程共享设备必需）
        ID3D10Multithread* mt = null;
        var mtIid = typeof(ID3D10Multithread).GUID;
        if (_device->QueryInterface(&mtIid, (void**)&mt).Succeeded && mt is not null)
        {
            mt->SetMultithreadProtected(true);
            mt->Release();
        }

        // 查询 VideoDevice / VideoContext（用于 GPU 硬件 NV12 -> BGRA 色彩转换）
        ID3D11VideoDevice* vd = null;
        var vdIid = typeof(ID3D11VideoDevice).GUID;
        if (_device->QueryInterface(&vdIid, (void**)&vd).Succeeded)
            _videoDevice = vd;

        ID3D11VideoContext* vc = null;
        var vcIid = typeof(ID3D11VideoContext).GUID;
        if (_context->QueryInterface(&vcIid, (void**)&vc).Succeeded)
            _videoContext = vc;

        if (_videoDevice is null || _videoContext is null)
            throw new InvalidOperationException("当前图形环境不支持 D3D11 视频处理（远程桌面/虚拟机常见），无法上屏；请核对显示适配器后重连。");

        // 创建 MF DXGI Device Manager 并绑定 D3D11 设备
        IMFDXGIDeviceManager* mgr = null;
        uint token = 0;
        if (PInvoke.MFCreateDXGIDeviceManager(&token, &mgr).Succeeded && mgr is not null)
        {
            if (mgr->ResetDevice((IUnknown*)_device, token).Succeeded)
            {
                _dxgiManager = mgr;
                _resetToken = token;
            }
            else
            {
                mgr->Release();
            }
        }

        // 获取 IDXGIFactory2 并创建 Composition SwapChain
        IDXGIDevice* dxgiDev = null;
        IDXGIAdapter* adapter = null;
        IDXGIFactory2* factory = null;
        try
        {
            var dxgiDevIid = typeof(IDXGIDevice).GUID;
            ThrowIfFailed(_device->QueryInterface(&dxgiDevIid, (void**)&dxgiDev), "查询 IDXGIDevice 失败");
            ThrowIfFailed(dxgiDev->GetAdapter(&adapter), "获取 IDXGIAdapter 失败");
            var factoryIid = typeof(IDXGIFactory2).GUID;
            ThrowIfFailed(adapter->GetParent(&factoryIid, (void**)&factory), "获取 IDXGIFactory2 失败");

            var desc = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                Stereo = false,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE,
                Flags = 0,
            };

            IDXGISwapChain1* sc = null;
            ThrowIfFailed(factory->CreateSwapChainForComposition((IUnknown*)_device, &desc, null, &sc), "创建 Composition SwapChain 失败");
            _swapChain = sc;
            _swapWidth = width;
            _swapHeight = height;
            ApplySwapChainMatrixLocked();
        }
        finally
        {
            Release(ref factory);
            Release(ref adapter);
            Release(ref dxgiDev);
        }
    }

    // ---------------- Media Foundation 解码器创建与低延迟配置 ----------------

    private void CreateDecoder(int width, int height)
    {
        IMFTransform* mft = TryActivateHardwareDecoder(out var name);
        if (mft is not null)
        {
            _isHardwareDecoder = true;
            DecoderName = name;
        }
        else
        {
            // 回退到 Windows 内置 Microsoft H.264/HEVC Video Decoder MFT（同样支持 DXVA/D3D11）
            var clsid = ClsidMsH264DecoderMft;
            var mftIid = typeof(IMFTransform).GUID;
            ThrowIfFailed(
                PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &mftIid, (void**)&mft),
                "无法创建 Windows 内置 H.264 Media Foundation 解码器");
            _isHardwareDecoder = false;
            DecoderName = "MS-H264-MFT";
        }

        _decoder = mft;

        // 配置 D3D11 硬解管理器与超低延迟模式
        IMFAttributes* attrs = null;
        if (_decoder->GetAttributes(&attrs).Succeeded && attrs is not null)
        {
            try
            {
                // 开启低延迟模式（收到关键帧/P帧立刻吐出，不攒 B 帧重排队列）
                attrs->SetUINT32(PInvoke.MF_LOW_LATENCY, 1);

                uint d3d11Aware = 0;
                uint d3dAware = 0;
                var aware11 = attrs->GetUINT32(PInvoke.MF_SA_D3D11_AWARE, out d3d11Aware).Succeeded && d3d11Aware != 0;
                var aware = attrs->GetUINT32(PInvoke.MF_SA_D3D_AWARE, out d3dAware).Succeeded && d3dAware != 0;

                if ((aware11 || aware) && _dxgiManager is not null && _videoDevice is not null)
                {
                    if (_decoder->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_SET_D3D_MANAGER, (nuint)_dxgiManager).Succeeded)
                    {
                        _d3dManagerBound = true;
                        _isHardwareDecoder = true;
                    }
                }
            }
            finally
            {
                attrs->Release();
            }
        }

        // 同时通过 ICodecAPI 设置 CODECAPI_AVLowLatencyMode = true
        ICodecAPI* codecApi = null;
        var codecApiIid = typeof(ICodecAPI).GUID;
        if (_decoder->QueryInterface(&codecApiIid, (void**)&codecApi).Succeeded && codecApi is not null)
        {
            try
            {
                VARIANT v = default;
                v.Anonymous.Anonymous.vt = VARENUM.VT_BOOL;
                v.Anonymous.Anonymous.Anonymous.boolVal = new VARIANT_BOOL(-1); // VARIANT_TRUE
                var lowLatencyGuid = CodecApiAvLowLatencyMode;
                codecApi->SetValue(&lowLatencyGuid, &v);
            }
            finally
            {
                codecApi->Release();
            }
        }

        ConfigureDecoderInputType(width, height);
        ConfigureDecoderOutputType();

        ThrowIfFailed(_decoder->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0), "MFT BEGIN_STREAMING 失败");
        ThrowIfFailed(_decoder->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0), "MFT START_OF_STREAM 失败");
    }

    private IMFTransform* TryActivateHardwareDecoder(out string decoderName)
    {
        decoderName = "Hardware-MFT";
        var inInfo = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = PInvoke.MFMediaType_Video,
            guidSubtype = _videoSubtype,
        };
        var outInfo = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = PInvoke.MFMediaType_Video,
            guidSubtype = PInvoke.MFVideoFormat_NV12,
        };

        IMFActivate** activates = null;
        uint count = 0;
        var flags = MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE
                  | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER;

        var hr = PInvoke.MFTEnumEx(
            PInvoke.MFT_CATEGORY_VIDEO_DECODER,
            flags,
            inInfo,
            outInfo,
            out activates,
            out count);

        if (hr.Failed || activates is null || count == 0)
            return null;

        IMFTransform* result = null;
        var mftIid = typeof(IMFTransform).GUID;
        try
        {
            for (uint i = 0; i < count; i++)
            {
                if (activates[i] is null)
                    continue;
                void* obj = null;
                if (activates[i]->ActivateObject(&mftIid, &obj).Succeeded && obj is not null)
                {
                    result = (IMFTransform*)obj;
                    decoderName = $"HW-MFT#{i}";
                    break;
                }
            }
        }
        finally
        {
            for (uint i = 0; i < count; i++)
            {
                if (activates[i] is not null)
                    activates[i]->Release();
            }
            PInvoke.CoTaskMemFree(activates);
        }

        return result;
    }

    private void ConfigureDecoderInputType(int width, int height)
    {
        IMFMediaType* inType = null;
        try
        {
            ThrowIfFailed(PInvoke.MFCreateMediaType(&inType), "创建输入 IMFMediaType 失败");
            ThrowIfFailed(inType->SetGUID(PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video), "设置输入 MajorType 失败");
            ThrowIfFailed(inType->SetGUID(PInvoke.MF_MT_SUBTYPE, _videoSubtype), "设置输入 Subtype 失败");
            ThrowIfFailed(inType->SetUINT64(PInvoke.MF_MT_FRAME_SIZE, PackUInt64((uint)width, (uint)height)), "设置输入尺寸失败");
            inType->SetUINT32(PInvoke.MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
            ThrowIfFailed(_decoder->SetInputType(0, inType, 0), "设置解码器输入格式失败");
        }
        finally
        {
            Release(ref inType);
        }
    }

    private void ConfigureDecoderOutputType()
    {
        IMFMediaType* chosen = null;
        try
        {
            for (uint idx = 0; ; idx++)
            {
                IMFMediaType* candidate = null;
                var hr = _decoder->GetOutputAvailableType(0, idx, &candidate);
                if (hr.Failed || candidate is null)
                    break;

                if (candidate->GetGUID(PInvoke.MF_MT_SUBTYPE, out var subtype).Succeeded && subtype == PInvoke.MFVideoFormat_NV12)
                {
                    chosen = candidate;
                    break;
                }

                candidate->Release();
            }

            if (chosen is null)
                throw new InvalidOperationException("Media Foundation 解码器不支持 NV12 输出格式。");

            ThrowIfFailed(_decoder->SetOutputType(0, chosen, 0), "设置解码器 NV12 输出格式失败");

            // 更新解码后真实帧尺寸与有效显示裁剪区域（避免 16px 宏块对齐边缘绿线）
            ReadOutputGeometry(chosen);

            MFT_OUTPUT_STREAM_INFO info = default;
            if (_decoder->GetOutputStreamInfo(0, &info).Succeeded)
            {
                var provides = (uint)(_MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES
                                    | _MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES);
                _decoderProvidesSamples = (info.dwFlags & provides) != 0;
            }
        }
        finally
        {
            Release(ref chosen);
        }
    }

    private void ReadOutputGeometry(IMFMediaType* mediaType)
    {
        if (mediaType->GetUINT64(PInvoke.MF_MT_FRAME_SIZE, out var packed).Succeeded && packed != 0)
        {
            var cw = (int)(packed >> 32);
            var ch = (int)(packed & 0xFFFFFFFF);
            if (cw > 0 && ch > 0)
            {
                _codedWidth = cw;
                _codedHeight = ch;
            }
        }

        // 读取有效可视区域（去掉 H.264 16 字节对齐 padding）
        MFVideoArea area = default;
        uint blobSize = 0;
        var minApKey = PInvoke.MF_MT_MINIMUM_DISPLAY_APERTURE;
        var hasAperture = mediaType->GetBlob(
            &minApKey,
            (byte*)&area,
            (uint)sizeof(MFVideoArea),
            &blobSize).Succeeded && area.Area.cx > 0 && area.Area.cy > 0;

        if (!hasAperture)
        {
            var geoApKey = PInvoke.MF_MT_GEOMETRIC_APERTURE;
            hasAperture = mediaType->GetBlob(
                &geoApKey,
                (byte*)&area,
                (uint)sizeof(MFVideoArea),
                &blobSize).Succeeded && area.Area.cx > 0 && area.Area.cy > 0;
        }

        if (hasAperture)
        {
            _cropX = Math.Max(0, (int)area.OffsetX.value);
            _cropY = Math.Max(0, (int)area.OffsetY.value);
            _displayWidth = area.Area.cx;
            _displayHeight = area.Area.cy;
        }
        else if (_codedWidth > 0 && _codedHeight > 0)
        {
            _cropX = 0;
            _cropY = 0;
            _displayWidth = _codedWidth;
            _displayHeight = _codedHeight;
        }

        EnsureSwapChainSize(_displayWidth, _displayHeight);
    }

    // ---------------- 解码与 GPU 上屏 ----------------

    private bool DecodeFrameInternal(byte[] frameBytes, long ptsMicros, bool isKeyFrame)
    {
        IMFSample* inputSample = null;
        IMFMediaBuffer* inputBuffer = null;
        try
        {
            ThrowIfFailed(PInvoke.MFCreateSample(&inputSample), "MFCreateSample 失败");
            ThrowIfFailed(PInvoke.MFCreateMemoryBuffer((uint)frameBytes.Length, &inputBuffer), "MFCreateMemoryBuffer 失败");

            byte* dst = null;
            uint maxLen = 0, curLen = 0;
            ThrowIfFailed(inputBuffer->Lock(&dst, &maxLen, &curLen), "锁定输入缓冲失败");
            try
            {
                fixed (byte* src = frameBytes)
                    System.Buffer.MemoryCopy(src, dst, maxLen, frameBytes.Length);
            }
            finally
            {
                inputBuffer->Unlock();
            }

            inputBuffer->SetCurrentLength((uint)frameBytes.Length);
            inputSample->AddBuffer(inputBuffer);
            inputSample->SetSampleTime(ptsMicros * 10); // 100ns ticks
            if (isKeyFrame)
            {
                // MFSampleExtension_CleanPoint
                var cleanPoint = new Guid("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
                inputSample->SetUINT32(&cleanPoint, 1);
            }

            var hr = _decoder->ProcessInput(0, inputSample, 0);
            if (hr == MfENotAccepting)
            {
                DrainOutputsInternal();
                hr = _decoder->ProcessInput(0, inputSample, 0);
            }

            if (hr.Failed)
                return false;

            return DrainOutputsInternal();
        }
        finally
        {
            Release(ref inputBuffer);
            Release(ref inputSample);
        }
    }

    private bool DrainOutputsInternal()
    {
        var anyPresented = false;
        for (var safety = 0; safety < 16; safety++)
        {
            IMFSample* outSample = null;
            IMFMediaBuffer* outBuf = null;
            try
            {
                if (!_decoderProvidesSamples)
                {
                    MFT_OUTPUT_STREAM_INFO info = default;
                    _decoder->GetOutputStreamInfo(0, &info);
                    var allocSize = info.cbSize > 0 ? info.cbSize : (uint)Math.Max(1, _codedWidth * _codedHeight * 3 / 2);
                    if (PInvoke.MFCreateSample(&outSample).Failed)
                        break;
                    if (PInvoke.MFCreateMemoryBuffer(allocSize, &outBuf).Failed)
                        break;
                    outSample->AddBuffer(outBuf);
                }

                var outputData = new MFT_OUTPUT_DATA_BUFFER
                {
                    dwStreamID = 0,
                    pSample = outSample,
                    dwStatus = 0,
                    pEvents = null,
                };
                uint status = 0;

                var hr = _decoder->ProcessOutput(0, 1, &outputData, &status);
                if (outputData.pEvents is not null)
                {
                    outputData.pEvents->Release();
                    outputData.pEvents = null;
                }

                if (hr == MfETransformNeedMoreInput)
                    break;

                if (hr == MfETransformStreamChange
                    || (outputData.dwStatus & (uint)_MFT_OUTPUT_DATA_BUFFER_FLAGS.MFT_OUTPUT_DATA_BUFFER_FORMAT_CHANGE) != 0)
                {
                    if (_decoderProvidesSamples && outputData.pSample is not null)
                        outputData.pSample->Release();
                    ConfigureDecoderOutputType();
                    continue;
                }

                if (hr.Failed)
                {
                    if (_decoderProvidesSamples && outputData.pSample is not null)
                        outputData.pSample->Release();
                    break;
                }

                var produced = outputData.pSample;
                if (produced is not null)
                {
                    try
                    {
                        if (RenderSampleToSwapChain(produced))
                            anyPresented = true;
                    }
                    finally
                    {
                        if (_decoderProvidesSamples)
                            produced->Release();
                    }
                }
            }
            finally
            {
                Release(ref outBuf);
                Release(ref outSample);
            }
        }

        return anyPresented;
    }

    private bool RenderSampleToSwapChain(IMFSample* sample)
    {
        IMFMediaBuffer* buffer = null;
        try
        {
            if (sample->ConvertToContiguousBuffer(&buffer).Failed || buffer is null)
            {
                if (sample->GetBufferByIndex(0, &buffer).Failed || buffer is null)
                    return false;
            }

            // 路径 A：GPU 零拷贝（IMFDXGIBuffer -> ID3D11Texture2D）
            IMFDXGIBuffer* dxgiBuf = null;
            var dxgiBufIid = typeof(IMFDXGIBuffer).GUID;
            if (buffer->QueryInterface(&dxgiBufIid, (void**)&dxgiBuf).Succeeded && dxgiBuf is not null)
            {
                ID3D11Texture2D* tex = null;
                try
                {
                    var texIid = typeof(ID3D11Texture2D).GUID;
                    if (dxgiBuf->GetResource(&texIid, (void**)&tex).Succeeded && tex is not null)
                    {
                        uint subresource = 0;
                        dxgiBuf->GetSubresourceIndex(&subresource);
                        return BltNv12TextureAndPresent(tex, subresource);
                    }
                }
                finally
                {
                    Release(ref tex);
                    dxgiBuf->Release();
                }
            }

            // 路径 B：系统内存 NV12（软解回退）-> 上传到 GPU NV12 纹理 -> VideoProcessor Blt
            return UploadCpuNv12AndPresent(buffer);
        }
        finally
        {
            Release(ref buffer);
        }
    }

    private bool UploadCpuNv12AndPresent(IMFMediaBuffer* buffer)
    {
        var w = Math.Max(16, _codedWidth);
        var h = Math.Max(16, _codedHeight);
        // NV12 要求偶数宽高
        w = (w + 1) & ~1;
        h = (h + 1) & ~1;

        EnsureUploadNv12Texture(w, h);
        if (_uploadNv12Tex is null || _context is null)
            return false;

        byte* srcPtr = null;
        int srcPitch = w;
        IMF2DBuffer* buf2d = null;
        var buf2dIid = typeof(IMF2DBuffer).GUID;
        var locked2d = false;
        var locked1d = false;

        try
        {
            if (buffer->QueryInterface(&buf2dIid, (void**)&buf2d).Succeeded && buf2d is not null)
            {
                if (buf2d->Lock2D(&srcPtr, &srcPitch).Succeeded && srcPtr is not null)
                    locked2d = true;
            }

            if (!locked2d)
            {
                uint maxLen = 0, curLen = 0;
                if (buffer->Lock(&srcPtr, &maxLen, &curLen).Failed || srcPtr is null)
                    return false;
                locked1d = true;
                srcPitch = w;
            }

            D3D11_MAPPED_SUBRESOURCE mapped = default;
            if (_context->Map((ID3D11Resource*)_uploadNv12Tex, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).Failed
                || mapped.pData is null)
            {
                return false;
            }

            try
            {
                var dstBase = (byte*)mapped.pData;
                var totalRows = h + h / 2;
                var copyWidth = Math.Min(w, Math.Abs(srcPitch));
                for (var row = 0; row < totalRows; row++)
                {
                    System.Buffer.MemoryCopy(
                        srcPtr + (long)row * srcPitch,
                        dstBase + (long)row * mapped.RowPitch,
                        mapped.RowPitch,
                        copyWidth);
                }
            }
            finally
            {
                _context->Unmap((ID3D11Resource*)_uploadNv12Tex, 0);
            }
        }
        finally
        {
            if (locked2d && buf2d is not null)
                buf2d->Unlock2D();
            if (locked1d)
                buffer->Unlock();
            Release(ref buf2d);
        }

        return BltNv12TextureAndPresent(_uploadNv12Tex, 0);
    }

    private bool BltNv12TextureAndPresent(ID3D11Texture2D* srcTexture, uint subresourceIndex)
    {
        if (_videoDevice is null || _videoContext is null || _swapChain is null)
            return false;

        D3D11_TEXTURE2D_DESC srcDesc = default;
        srcTexture->GetDesc(&srcDesc);

        var srcW = (int)srcDesc.Width;
        var srcH = (int)srcDesc.Height;
        var dstW = Math.Max(1, _displayWidth > 0 ? _displayWidth : srcW);
        var dstH = Math.Max(1, _displayHeight > 0 ? _displayHeight : srcH);
        if (dstW > srcW) dstW = srcW;
        if (dstH > srcH) dstH = srcH;

        EnsureSwapChainSize(dstW, dstH);
        EnsureVideoProcessor(srcW, srcH, dstW, dstH);
        if (_vp is null || _vpEnum is null || _vpOutputView is null)
        {
            ThrowIfDeviceRemoved();
            return false;
        }

        ID3D11VideoProcessorInputView* inputView = null;
        try
        {
            var inDesc = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
            {
                FourCC = 0,
                ViewDimension = D3D11_VPIV_DIMENSION.D3D11_VPIV_DIMENSION_TEXTURE2D,
            };
            inDesc.Anonymous.Texture2D.MipSlice = 0;
            inDesc.Anonymous.Texture2D.ArraySlice = subresourceIndex;

            if (_videoDevice->CreateVideoProcessorInputView((ID3D11Resource*)srcTexture, _vpEnum, &inDesc, &inputView).Failed
                || inputView is null)
            {
                ThrowIfDeviceRemoved();
                return false;
            }

            var srcRect = new RECT
            {
                left = _cropX,
                top = _cropY,
                right = Math.Min(srcW, _cropX + dstW),
                bottom = Math.Min(srcH, _cropY + dstH),
            };
            var dstRect = new RECT { left = 0, top = 0, right = dstW, bottom = dstH };

            _videoContext->VideoProcessorSetStreamSourceRect(_vp, 0, true, &srcRect);
            _videoContext->VideoProcessorSetStreamDestRect(_vp, 0, true, &dstRect);
            _videoContext->VideoProcessorSetOutputTargetRect(_vp, true, &dstRect);

            var stream = new D3D11_VIDEO_PROCESSOR_STREAM
            {
                Enable = true,
                OutputIndex = 0,
                InputFrameOrField = 0,
                PastFrames = 0,
                FutureFrames = 0,
                ppPastSurfaces = null,
                pInputSurface = inputView,
                ppFutureSurfaces = null,
                ppPastSurfacesRight = null,
                pInputSurfaceRight = null,
                ppFutureSurfacesRight = null,
            };

            if (_videoContext->VideoProcessorBlt(_vp, _vpOutputView, 0, 1, &stream).Failed)
            {
                ThrowIfDeviceRemoved();
                return false;
            }

            SaveLastFrameLocked();
            ApplySwapChainMatrixLocked();
            if (_swapChain->Present(0, 0).Failed)
            {
                ThrowIfDeviceRemoved();
                return false;
            }
            return true;
        }
        finally
        {
            Release(ref inputView);
        }
    }

    // GPU TDR / 驱动更新 / RDP 会话切换会使设备进入移除状态；抛出真实原因，
    // 让 RunVideoLoopAsync 的 catch 把镜像状态置 Error，用户重连即可重建资源。
    private void ThrowIfDeviceRemoved()
    {
        if (_device is null)
            return;
        var reason = _device->GetDeviceRemovedReason();
        if (reason.Failed)
            throw new COMException($"Direct3D 11 设备已移除 (0x{(uint)reason.Value:X8})，请点击重连重建渲染资源。", reason.Value);
    }

    private void EnsureSwapChainSize(int width, int height)
    {
        if (_swapChain is null || width <= 0 || height <= 0)
            return;
        if (_swapWidth == width && _swapHeight == height)
            return;

        ReleaseVideoProcessorResources();
        Release(ref _stagingBgraTex);
        Release(ref _lastFrameBgraTex);
        _stagingW = 0;
        _stagingH = 0;
        _lastFrameW = 0;
        _lastFrameH = 0;

        var hr = _swapChain->ResizeBuffers(2, (uint)width, (uint)height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        if (hr.Succeeded)
        {
            _swapWidth = width;
            _swapHeight = height;
            ApplySwapChainMatrixLocked();
        }
        else
        {
            ThrowIfDeviceRemoved();
        }
    }

    private int _vpSrcW;
    private int _vpSrcH;
    private int _vpDstW;
    private int _vpDstH;

    private void EnsureVideoProcessor(int srcW, int srcH, int dstW, int dstH)
    {
        if (_vp is not null && _vpOutputView is not null
            && _vpSrcW == srcW && _vpSrcH == srcH && _vpDstW == dstW && _vpDstH == dstH)
        {
            return;
        }

        ReleaseVideoProcessorResources();
        if (_videoDevice is null || _swapChain is null)
            return;

        var contentDesc = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            InputWidth = (uint)srcW,
            InputHeight = (uint)srcH,
            OutputWidth = (uint)dstW,
            OutputHeight = (uint)dstH,
            Usage = D3D11_VIDEO_USAGE.D3D11_VIDEO_USAGE_PLAYBACK_NORMAL,
        };

        ID3D11VideoProcessorEnumerator* vpEnum = null;
        ID3D11VideoProcessor* vp = null;
        ID3D11Texture2D* backBuffer = null;
        ID3D11VideoProcessorOutputView* outView = null;

        try
        {
            if (_videoDevice->CreateVideoProcessorEnumerator(&contentDesc, &vpEnum).Failed || vpEnum is null)
                return;
            if (_videoDevice->CreateVideoProcessor(vpEnum, 0, &vp).Failed || vp is null)
                return;

            var texIid = typeof(ID3D11Texture2D).GUID;
            if (_swapChain->GetBuffer(0, &texIid, (void**)&backBuffer).Failed || backBuffer is null)
                return;

            var outDesc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
            {
                ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D,
            };
            outDesc.Anonymous.Texture2D.MipSlice = 0;

            if (_videoDevice->CreateVideoProcessorOutputView((ID3D11Resource*)backBuffer, vpEnum, &outDesc, &outView).Failed
                || outView is null)
            {
                return;
            }

            _vpEnum = vpEnum; vpEnum = null;
            _vp = vp; vp = null;
            _vpOutputView = outView; outView = null;
            _vpSrcW = srcW; _vpSrcH = srcH; _vpDstW = dstW; _vpDstH = dstH;
        }
        finally
        {
            Release(ref outView);
            Release(ref backBuffer);
            Release(ref vp);
            Release(ref vpEnum);
        }
    }

    private void EnsureUploadNv12Texture(int width, int height)
    {
        if (_uploadNv12Tex is not null && _uploadW == width && _uploadH == height)
            return;

        Release(ref _uploadNv12Tex);
        if (_device is null)
            return;

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_NV12,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
            MiscFlags = 0,
        };

        ID3D11Texture2D* tex = null;
        if (_device->CreateTexture2D(&desc, null, &tex).Succeeded && tex is not null)
        {
            _uploadNv12Tex = tex;
            _uploadW = width;
            _uploadH = height;
        }
    }

    private void EnsureStagingTexture(int width, int height)
    {
        if (_stagingBgraTex is not null && _stagingW == width && _stagingH == height)
            return;

        Release(ref _stagingBgraTex);
        if (_device is null)
            return;

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };

        ID3D11Texture2D* tex = null;
        if (_device->CreateTexture2D(&desc, null, &tex).Succeeded && tex is not null)
        {
            _stagingBgraTex = tex;
            _stagingW = width;
            _stagingH = height;
        }
    }

    private void ReleaseVideoProcessorResources()
    {
        Release(ref _vpOutputView);
        Release(ref _vp);
        Release(ref _vpEnum);
        _vpSrcW = _vpSrcH = _vpDstW = _vpDstH = 0;
    }

    // ---------------- WinUI 3 ISwapChainPanelNative COM Interop ----------------

    private static void SetPanelSwapChain(SwapChainPanel panel, IntPtr swapChainPtr)
    {
        IntPtr inspectable = IntPtr.Zero;
        IntPtr nativePanel = IntPtr.Zero;
        try
        {
            inspectable = WinRT.MarshalInspectable<SwapChainPanel>.FromManaged(panel);
            if (inspectable == IntPtr.Zero)
                return;

            var iid = IidSwapChainPanelNative;
            var hr = Marshal.QueryInterface(inspectable, in iid, out nativePanel);
            if (hr < 0 || nativePanel == IntPtr.Zero)
                throw new COMException($"无法获取 WinUI 3 ISwapChainPanelNative 接口 (0x{hr:X8})。", hr);

            // ISwapChainPanelNative : IUnknown { HRESULT SetSwapChain(IDXGISwapChain* swapChain); } -> vtable slot 3
            var vtable = *(IntPtr**)nativePanel;
            var setSwapChain = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtable[3];
            var setHr = setSwapChain(nativePanel, swapChainPtr);
            if (setHr < 0)
                throw new COMException($"ISwapChainPanelNative.SetSwapChain 失败 (0x{setHr:X8})。", setHr);
        }
        finally
        {
            if (nativePanel != IntPtr.Zero)
                Marshal.Release(nativePanel);
            if (inspectable != IntPtr.Zero)
                Marshal.Release(inspectable);
        }
    }

    // ---------------- MF 全局引用计数与辅助 ----------------

    private void EnsureMfStarted()
    {
        if (_mfStarted)
            return;
        lock (_mfInitGate)
        {
            if (_mfRefCount == 0)
                ThrowIfFailed(PInvoke.MFStartup(PInvoke.MF_VERSION, PInvoke.MFSTARTUP_NOSOCKET), "MFStartup 失败");
            _mfRefCount++;
            _mfStarted = true;
        }
    }

    private static ulong PackUInt64(uint high, uint low) => ((ulong)high << 32) | low;

    private static void ThrowIfFailed(HRESULT hr, string message)
    {
        if (hr.Failed)
            throw new COMException($"{message} (0x{(uint)hr.Value:X8})", hr.Value);
    }

    private static void Release<T>(ref T* ptr) where T : unmanaged
    {
        if (ptr is null)
            return;
        ((IUnknown*)ptr)->Release();
        ptr = null;
    }

    public void Dispose()
    {
        lock (_renderGate)
        {
            if (_disposed)
                return;
            _disposed = true;

            Release(ref _decoder);
            Release(ref _dxgiManager);
            ReleaseVideoProcessorResources();
            Release(ref _uploadNv12Tex);
            Release(ref _stagingBgraTex);
            Release(ref _lastFrameBgraTex);
            Release(ref _swapChain);
            Release(ref _videoContext);
            Release(ref _videoDevice);
            Release(ref _context);
            Release(ref _device);

            if (_mfStarted)
            {
                _mfStarted = false;
                lock (_mfInitGate)
                {
                    if (_mfRefCount > 0 && --_mfRefCount == 0)
                        PInvoke.MFShutdown();
                }
            }
        }
    }
}

internal static class BgraPngEncoder
{
    public static async Task<byte[]?> EncodeAsync(byte[] bgra, int width, int height, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var ras = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras).AsTask(ct).ConfigureAwait(false);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            (uint)width,
            (uint)height,
            96,
            96,
            bgra);
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);

        var size = (int)ras.Size;
        var result = new byte[size];
        ras.Seek(0);
        await ras.ReadAsync(result.AsBuffer(), (uint)size, InputStreamOptions.None).AsTask(ct).ConfigureAwait(false);
        return result;
    }
}
