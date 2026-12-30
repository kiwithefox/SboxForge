using System.Numerics;
using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using Hexa.NET.ImGui.Backends.OpenGL3;
using Hexa.NET.ImGui.Backends.SDL2;
using Hexa.NET.ImGuizmo;
using Silk.NET.OpenGL;
using Silk.NET.SDL;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Renderer;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using Framebuffer = SboxForge.Renderer.Framebuffer;

namespace SboxForge.App;

/// <summary>Window, OpenGL context, ImGui frame loop and the 2x2 viewport grid.</summary>
public sealed unsafe partial class EditorApplication
{
    private Sdl _sdl = null!;
    private Window* _window;
    private void* _glCtx;
    private GL _gl = null!;
    private SceneRenderer _renderer = null!;
    private readonly EditorState _state = new();
    private bool _quit;
    private bool _layoutInitialized;
    private uint _dockId;
    private IntPtr _iniPathPtr;
    private ImGuiContextPtr _guiContext;
    private string _lastTitle = "";

    private readonly Camera[] _cameras = new Camera[4];
    private readonly Framebuffer[] _framebuffers = new Framebuffer[4];
    private readonly SceneRenderSettings _renderSettings = new();
    private static EditorTheme _theme => EditorThemes.Current;
    private string _pendingThemeNotice = "";
    private readonly List<SceneDrawItem> _drawItems = new();
    private readonly List<SceneDrawItem> _selectedItems = new();
    private readonly List<SceneBatchItem> _batchItems = new();
    private readonly List<RenderBatch> _batches = new();
    private readonly Dictionary<Guid, GpuEntry> _gpu = new();
    private List<OverlayLine> _overlays = new();
    private MapDocument? _overlayDoc;
    private long _overlayVersion = long.MinValue;

    private sealed class GpuEntry
    {
        public HalfEdgeMesh Mesh = null!;
        public long Revision;
        public GpuMesh? Gpu;
    }

    private sealed class RenderBatch
    {
        public GpuBatch? Gpu;
    }

    /// <summary>Growable float buffer used while merging static batches.</summary>
    private sealed class FloatBuffer
    {
        public float[] Data;
        public int Count;
        public FloatBuffer(int capacity) { Data = new float[capacity]; }
        public void Add(float v)
        {
            if (Count == Data.Length) Array.Resize(ref Data, Data.Length * 2);
            Data[Count++] = v;
        }
    }

    private readonly Dictionary<Guid, string?> _textureKeys = new();
    private readonly Dictionary<Guid, bool> _translucentCache = new();
    private readonly Dictionary<string, string?> _materialKeyCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _textureCacheValid;

    // Static batch cache: visible objects are merged into one draw call per texture. These fields are its cache key.
    private MapDocument? _batchDoc;
    private long _batchVersion = long.MinValue;
    private long _batchMeshRevision = long.MinValue;
    private Guid _batchLiveId = Guid.Empty;
    private int _batchAssetEpoch = -1;
    private long _lastSettledVersion = long.MinValue;
    private int _assetEpoch;
    private readonly TexturePrefetcher _prefetcher = new();
    private readonly HashSet<string> _requestedTextureKeys = new(StringComparer.OrdinalIgnoreCase);

    // Viewport render cache: a viewport re-renders only when its camera, size, scene or render settings changed;
    // otherwise the last framebuffer image is shown again (idle frames cost no scene draw calls).
    private readonly int[] _viewportRenderKeys = new int[4];
    private int _sceneStamp;

    // Draw-item cache: the per-object/per-entity item list is rebuilt only when the scene, selection or visibility changed.
    private bool _itemsValid;
    private MapDocument? _itemsDoc;
    private long _itemsVersion = long.MinValue;
    private long _itemsMeshRevision = long.MinValue;
    private Guid _itemsLiveId = Guid.Empty;
    private int _itemsAssetEpoch = -1;
    private int _itemsSelectionStamp;

    private int _activeViewport;
    private int _navViewport = -1;
    private int _gizmoOp;          // 0 = translate, 1 = rotate, 2 = scale
    private bool _gizmoWorldSpace;
    private bool _gizmoEditing;
    private Guid _gizmoObjectId;
    private string _hoverInfo = "";
    private double _lastFrameTime;

    public static int Run(string[] args)
    {
        var app = new EditorApplication();
        try
        {
            app.Init(args);
            app.Loop();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("SboxForge failed to start: " + ex);
            return 1;
        }
        finally
        {
            app.Shutdown();
        }
    }

    private void Shutdown()
    {
        try
        {
            ShutdownAutoSave();
            _prefetcher.Dispose();
            if (_importTask != null && !_importTask.IsCompleted) { try { _importTask.Wait(1500); } catch { } }
            if (_exportTask != null && !_exportTask.IsCompleted) { try { _exportTask.Wait(1500); } catch { } }
            _importJob?.Vfs?.Dispose();
            _exportJob?.Vfs?.Dispose();
            _state.Vfs?.Dispose();
            ClearGpuCache();
            for (int i = 0; i < 4; i++) _framebuffers[i]?.Dispose();
            _renderer?.Dispose();
            if (_glCtx != null)
            {
                try { ImGuiImplOpenGL3.Shutdown(); } catch { }
                try { ImGuiImplSDL2.Shutdown(); } catch { }
                try { ImGui.DestroyContext(); } catch { }
            }
            if (_window != null && _glCtx != null) _sdl.GLDeleteContext(_glCtx);
            if (_window != null) _sdl.DestroyWindow(_window);
            _sdl?.Quit();
            if (_iniPathPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_iniPathPtr); _iniPathPtr = IntPtr.Zero; }
        }
        catch { /* best effort teardown */ }
    }

    private void Init(string[] args)
    {
        PreloadSdlNative();
        _sdl = Sdl.GetApi();
        if (_sdl.Init(Sdl.InitVideo | Sdl.InitEvents | Sdl.InitTimer) != 0)
            throw new InvalidOperationException("SDL_Init failed: " + _sdl.GetErrorS());
        _sdl.GLSetAttribute(GLattr.ContextMajorVersion, 4);
        _sdl.GLSetAttribute(GLattr.ContextMinorVersion, 5);
        _sdl.GLSetAttribute(GLattr.ContextProfileMask, (int)GLprofile.Core);
        _sdl.GLSetAttribute(GLattr.Doublebuffer, 1);
        _sdl.GLSetAttribute(GLattr.DepthSize, 24);
        _sdl.GLSetAttribute(GLattr.StencilSize, 8);
        _sdl.GLSetAttribute(GLattr.Multisamplebuffers, 0);
        _window = _sdl.CreateWindow("SboxForge", Sdl.WindowposCentered, Sdl.WindowposCentered, 1480, 920,
            (uint)(WindowFlags.Opengl | WindowFlags.Resizable | WindowFlags.Shown | WindowFlags.AllowHighdpi));
        if (_window == null) throw new InvalidOperationException("SDL_CreateWindow failed: " + _sdl.GetErrorS());
        _glCtx = _sdl.GLCreateContext(_window);
        if (_glCtx == null) throw new InvalidOperationException("GL context creation failed: " + _sdl.GetErrorS());
        _sdl.GLMakeCurrent(_window, _glCtx);
        _sdl.GLSetSwapInterval(1);
        _gl = GL.GetApi(proc => (nint)_sdl.GLGetProcAddress(proc));

        _guiContext = ImGui.CreateContext();
        ImGui.SetCurrentContext(_guiContext);
        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        io.ConfigWindowsMoveFromTitleBarOnly = true;
        io.ConfigDockingWithShift = false;
        try
        {
            string iniDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SboxForge");
            Directory.CreateDirectory(iniDir);
            string iniPath = Path.Combine(iniDir, "imgui.ini");
            _needsDefaultLayout = !File.Exists(iniPath);
            _iniPathPtr = Marshal.StringToHGlobalAnsi(iniPath);
            io.IniFilename = (byte*)_iniPathPtr;
        }
        catch { io.IniFilename = null; }
        try
        {
            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "segoeui.ttf");
            if (File.Exists(font)) io.Fonts.AddFontFromFileTTF(font, 17f);
            else io.Fonts.AddFontDefault();
        }
        catch { try { io.Fonts.AddFontDefault(); } catch { } }

        string? requestedTheme = ArgValue(args, "--theme") ?? EditorPreferences.Load().Theme;
        ApplyTheme(EditorThemes.Find(requestedTheme), persist: false);
        if (!string.IsNullOrWhiteSpace(requestedTheme) && !string.Equals(requestedTheme.Trim(), _theme.Name, StringComparison.OrdinalIgnoreCase))
            _pendingThemeNotice = $"Unknown theme '{requestedTheme.Trim()}'; using '{_theme.Name}'. Available themes: {string.Join(", ", EditorThemes.All.Select(t => t.Name))}.";

        // Each Hexa backend DLL carries its own copy of the ImGui core, so the context must be handed to each of them.
        ImGuiImplSDL2.SetCurrentContext(_guiContext);
        if (!ImGuiImplSDL2.InitForOpenGL(new SDLWindowPtr((Hexa.NET.ImGui.Backends.SDL2.SDLWindow*)_window), _glCtx))
            throw new InvalidOperationException("ImGui SDL2 backend failed to initialize.");
        ImGuiImplOpenGL3.SetCurrentContext(_guiContext);
        if (!ImGuiImplOpenGL3.Init("#version 330 core"))
            throw new InvalidOperationException("ImGui OpenGL3 backend failed to initialize.");
        // ImGuizmo calls into the ImGui core from its own DLL, so it needs the current context as well.
        ImGuizmo.SetImGuiContext(_guiContext);

        _renderer = new SceneRenderer(_gl);
        for (int i = 0; i < 4; i++)
        {
            _cameras[i] = new Camera { Kind = (ViewportKind)i };
            _framebuffers[i] = new Framebuffer(_gl);
        }
        _cameras[0].Target = new Vector3(0, 0, 48);
        _cameras[0].Distance = 1100f;
        _cameras[0].YawDeg = -55f;
        _cameras[0].PitchDeg = -30f;
        for (int i = 1; i < 4; i++) { _cameras[i].Target = new Vector3(0, 0, 48); _cameras[i].OrthoSize = 900f; }

        _state.DocumentLoaded += OnDocumentLoaded;
        _state.Log.Add(new LogLine(DateTime.Now, LogLevel.Success, "SboxForge ready. Open a .bsp with File > Import BSP map, or start from the sample scene."));
        _state.CreateSampleScene();
        _state.ClearLog();
        try
        {
            // Mount every Source 1 game / Garry's Mod addon / workshop item installed on this machine.
            var scan = _state.ScanAutoMounts();
            if (scan.Mounts > 0)
                _state.Success($"Mounted {scan.Mounts} Source 1 content source(s): {scan.GameFolders} game VPK folders, {scan.LooseAddons} addon folders, {scan.GmaArchives} GMA archives, {scan.WorkshopItems} workshop items.");
        }
        catch (Exception ex) { _state.Warn("Steam content scan failed: " + ex.Message); }
        if (_pendingThemeNotice.Length > 0) { _state.Warn(_pendingThemeNotice); _pendingThemeNotice = ""; }
        _state.Info($"SboxForge ready. Made By Kiwi The Pscychedelic Fox. Theme: {_theme.Name}. Start from the sample scene or import a Source 1 BSP (File > Import BSP map).");
        OnDocumentLoaded();
        if (ArgValue(args, "--open") is { Length: > 0 } startupMap && File.Exists(startupMap)) OpenBspOnStartup(startupMap);
        _takeScreenshotPath = ArgValue(args, "--screenshot");
        _autoCloseFrames = ParseIntArg(args, "--frames", 0);
        _lastFrameTime = _sdl.GetTicks64() / 1000.0;
        InitAutoSave();
    }

    /// <summary>
    /// Loads the SDL2 native runtime asset (runtimes/&lt;rid&gt;/native) explicitly first, so Silk.NET and the native
    /// ImGui SDL2 backend share the same loaded SDL2 module instead of loading two separate copies.
    /// </summary>
    private static void PreloadSdlNative()
    {
        try
        {
            bool win = OperatingSystem.IsWindows(), mac = OperatingSystem.IsMacOS();
            var arch = RuntimeInformation.ProcessArchitecture;
            string rid = win ? (arch == Architecture.X64 ? "win-x64" : arch == Architecture.X86 ? "win-x86" : "win-arm64")
                : mac ? (arch == Architecture.Arm64 ? "osx-arm64" : "osx-x64")
                : (arch == Architecture.Arm64 ? "linux-arm64" : "linux-x64");
            string name = win ? "SDL2.dll" : mac ? "libSDL2.dylib" : "libSDL2-2.0.so.0";
            string path = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", name);
            if (File.Exists(path)) NativeLibrary.Load(path);
        }
        catch { /* fall back to the default probing logic */ }
    }

    /// <summary>Synchronously imports a Source 1 BSP at startup (--open &lt;map.bsp&gt; command line option).</summary>
    private void OpenBspOnStartup(string path)
    {
        if (path.EndsWith(SboxForge.Core.Project.SboxForgeProject.Extension, StringComparison.OrdinalIgnoreCase))
        {
            _state.OpenProject(path);
            return;
        }
        try
        {
            // The editor VFS already holds every content mount; reuse it instead of mounting all sources a second time.
            // ApplyImportResult mounts the map pakfile into it afterwards.
            var vfs = _state.Vfs ?? CreateImportVfs();
            var importer = new BspImporter(vfs, null, _state.Mappings);
            var result = importer.ImportFile(path, CloneImportSettings(_importSettings));
            if (!result.Report.Succeeded)
            {
                _state.ApplyImportResult(result, vfs, result.Bsp?.PakfileBytes);
                _state.Error($"BSP {Path.GetFileName(path)} imported with {result.Report.Errors.Count} error(s): {string.Join(" | ", result.Report.Errors.Take(3))}");
                return;
            }
            _state.ApplyImportResult(result, vfs, result.Bsp?.PakfileBytes);
            _state.Success($"Opened BSP {Path.GetFileName(path)}: {result.Report.BspVersion} version, {result.Report.ImportedObjectCount} objects, {result.Report.ImportedTriangleCount} triangles, sky '{result.SkyName}'.");
        }
        catch (Exception ex)
        {
            _state.Error("Could not open BSP at startup: " + ex.Message);
        }
    }

    /// <summary>Applies a colour theme to the whole editor and, when chosen by the user, stores it in the preferences file.</summary>
    private void ApplyTheme(EditorTheme theme, bool persist)
    {
        EditorThemes.Current = theme;
        theme.Apply();
        _renderSettings.ClearTop = theme.ViewTop;
        _renderSettings.ClearBottom = theme.ViewBottom;
        _renderSettings.SelectionColor = theme.Selection;
        if (persist)
        {
            var prefs = EditorPreferences.Load();
            prefs.Theme = theme.Name;
            prefs.Save();
            _state.Info("Theme: " + theme.Name);
        }
    }
    private void OnDocumentLoaded()
    {
        ClearGpuCache();
        InvalidateAssetCaches();
        _assetListKey = "";
        _assetSelected = "";
        _gizmoEditing = false;
        FrameAll();
    }

    /// <summary>Single place that drops every material/texture cache (GPU meshes excluded).</summary>
    private void InvalidateAssetCaches()
    {
        _textureKeys.Clear();
        _translucentCache.Clear();
        _materialKeyCache.Clear();
        _prefetcher.Reset();
        _requestedTextureKeys.Clear();
        _textureCacheValid = false;
        _assetEpoch++;
        _renderer.Textures.Clear();
    }

    private void ClearGpuCache()
    {
        foreach (var e in _gpu.Values) e.Gpu?.Dispose();
        _gpu.Clear();
    }

    private void FrameAll()
    {
        var b = _state.Document.WorldBounds;
        if (!b.IsValid) return;
        var cam = _cameras[0];
        cam.Frame(b);
        cam.YawDeg = -55f;
        cam.PitchDeg = -28f;
        for (int i = 1; i < 4; i++)
        {
            _cameras[i].Target = b.Center.ToVector3();
            _cameras[i].OrthoSize = System.Math.Clamp((float)b.Size.Length * 1.15f, 128f, 30000f);
        }
    }

    private void FrameSelection()
    {
        var sel = _state.SelectedObjects;
        var b = Core.Math.DBounds.Empty;
        foreach (var o in sel) b.Include(o.WorldBounds);
        if (b.IsValid) _cameras[0].Frame(b);
    }

    private void Loop()
    {
        while (!_quit)
        {
            HandleSdlEvents();
            if (_quit) break;
            PollBackgroundJobs();
            PollAppendJob();
            TickAutoSave();

            ImGuiImplOpenGL3.NewFrame();
            ImGuiImplSDL2.NewFrame();
            ImGui.NewFrame();

            UpdateWindowTitle();
            HandleShortcuts();
            DrawMainMenuBar();
            if (_needsDefaultLayout)
            {
                BuildDefaultLayout(_dockId);
                _needsDefaultLayout = false;
                _layoutInitialized = true;
            }

            var io = ImGui.GetIO();
            double now = _sdl.GetTicks64() / 1000.0;
            io.DeltaTime = (float)System.Math.Clamp(now - _lastFrameTime, 0.0001, 0.1);
            _lastFrameTime = now;

            RebuildDrawItems();
            ImGuizmo.BeginFrame();
            DrawUi();
            DrawDialogs();
            PollScheduledActions();

            ImGui.Render();
            int dw = 0, dh = 0;
            _sdl.GLGetDrawableSize(_window, &dw, &dh);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.Viewport(0, 0, (uint)System.Math.Max(1, dw), (uint)System.Math.Max(1, dh));
            ImGuiImplOpenGL3.RenderDrawData(ImGui.GetDrawData());
            _frameCount++;
            if (_autoCloseFrames > 0 && _frameCount >= _autoCloseFrames)
            {
                // Read the finished frame back before the swap, while the back buffer still holds it.
                if (!string.IsNullOrEmpty(_takeScreenshotPath)) CaptureScreenshot(_takeScreenshotPath!, dw, dh);
                _quit = true;
            }
            _sdl.GLSwapWindow(_window);
        }
    }

    private int _frameCount;
    private string? _takeScreenshotPath;
    private int _autoCloseFrames;
    private bool _needsDefaultLayout;

    /// <summary>Builds the initial dock layout: viewports in the centre with outliner/layers on the left, inspector/tools/assets on the right and the log at the bottom.</summary>
    private static void BuildDefaultLayout(uint dockId)
    {
        const ImGuiDockNodeFlags dockSpaceFlag = (ImGuiDockNodeFlags)(1 << 10); // ImGuiDockNodeFlags_DockSpace (internal)
        var vp = ImGui.GetMainViewport();
        ImGuiP.DockBuilderRemoveNode(dockId);
        ImGuiP.DockBuilderAddNode(dockId, dockSpaceFlag);
        ImGuiP.DockBuilderSetNodeSize(dockId, vp.WorkSize);
        uint center = dockId;
        uint left = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Left, 0.19f, null, &center);
        uint right = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Right, 0.25f, null, &center);
        uint bottom = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Down, 0.24f, null, &center);
        uint leftBottom = ImGuiP.DockBuilderSplitNode(left, ImGuiDir.Down, 0.30f, null, &left);
        uint rightBottom = ImGuiP.DockBuilderSplitNode(right, ImGuiDir.Down, 0.42f, null, &right);
        ImGuiP.DockBuilderDockWindow("Viewports", center);
        ImGuiP.DockBuilderDockWindow("Outliner", left);
        ImGuiP.DockBuilderDockWindow("Layers", leftBottom);
        ImGuiP.DockBuilderDockWindow("Inspector", right);
        ImGuiP.DockBuilderDockWindow("Tools", right);
        ImGuiP.DockBuilderDockWindow("Asset Browser", rightBottom);
        ImGuiP.DockBuilderDockWindow("Materials", rightBottom);
        ImGuiP.DockBuilderDockWindow("Logic", rightBottom);
        ImGuiP.DockBuilderDockWindow("Log", bottom);
        ImGuiP.DockBuilderFinish(dockId);
    }

    private void CaptureScreenshot(string path, int dw, int dh)
    {
        try
        {
            if (dw <= 0 || dh <= 0) return;
            byte[] pixels = new byte[dw * dh * 3];
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
            fixed (byte* p = pixels) _gl.ReadPixels(0, 0, (uint)dw, (uint)dh, Silk.NET.OpenGL.PixelFormat.Rgb, Silk.NET.OpenGL.PixelType.UnsignedByte, p);
            // GL rows are bottom-up; flip vertically into a BMP file (no external dependencies).
            int rowSize = (dw * 3 + 3) & ~3;
            int dataSize = rowSize * dh;
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            bw.Write((byte)'B'); bw.Write((byte)'M');
            bw.Write(54 + dataSize); bw.Write(0); bw.Write(54);
            bw.Write(40); bw.Write(dw); bw.Write(dh); bw.Write((short)1); bw.Write((short)24);
            bw.Write(0); bw.Write(dataSize); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
            byte[] row = new byte[rowSize];
            for (int y = 0; y < dh; y++)
            {
                for (int x = 0; x < dw; x++)
                {
                    int s = (y * dw + x) * 3;
                    row[x * 3] = pixels[s + 2]; row[x * 3 + 1] = pixels[s + 1]; row[x * 3 + 2] = pixels[s];
                }
                bw.Write(row);
            }
            Console.WriteLine("Screenshot saved: " + path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Screenshot failed: " + ex.Message);
        }
    }

    private void UpdateWindowTitle()
    {
        string name = _state.Document.Name;
        string title = $"SboxForge - {name}{(_state.Dirty ? " *" : "")}";
        if (_state.ProjectPath is { Length: > 0 }) title += " [" + Path.GetFileName(_state.ProjectPath) + "]";
        if (title == _lastTitle) return;
        _lastTitle = title;
        _sdl.SetWindowTitle(_window, title);
    }

    private void HandleSdlEvents()
    {
        Event ev;
        while (_sdl.PollEvent(&ev) != 0)
        {
            ImGuiImplSDL2.ProcessEvent(new SDLEventPtr((Hexa.NET.ImGui.Backends.SDL2.SDLEvent*)&ev));
            if (ev.Type == (uint)EventType.Quit) _quit = true;
            else if (ev.Type == (uint)EventType.Windowevent && ev.Window.Event == (byte)WindowEventID.Close) _quit = true;
        }
    }

    private void HandleShortcuts()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || io.WantCaptureKeyboard) return;
        if (_fileDialog.IsOpen || _importDialogOpen || _exportDialogOpen || _confirmOpen || _aboutOpen || _creditsOpen
            || _undoHistoryOpen || _updateDialogOpen || _autoSaveDialogOpen) return;
        bool ctrl = io.KeyCtrl, shift = io.KeyShift;
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z)) { if (shift) _state.RedoStep(); else _state.UndoStep(); }
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.N)) Schedule(() => ConfirmDiscard("New empty map", () => _state.NewEmpty()));
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.E)) RequestExportDialog();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Y)) _state.RedoStep();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.S) && shift) RequestSaveAs();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.S)) RequestSave();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.O)) RequestOpenProject();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.D)) _state.DuplicateSelection();
        else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.A)) _state.SelectAll();
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.Delete)) _state.DeleteSelection();
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.F)) FrameSelection();
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.W)) _gizmoOp = 0;
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.E)) _gizmoOp = 1;
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.R)) _gizmoOp = 2;
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.X)) _gizmoWorldSpace = !_gizmoWorldSpace;
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.F5)) _renderSettings.Wireframe = !_renderSettings.Wireframe;
        else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.Escape)) _state.ClearSelection();
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private static int ParseIntArg(string[] args, string name, int fallback)
        => int.TryParse(ArgValue(args, name), out int v) ? v : fallback;

    // ------------------------------------------------------------------ Scene draw items / GPU cache

    private void RebuildDrawItems()
    {
        if (!_textureCacheValid)
        {
            _textureKeys.Clear();
            _translucentCache.Clear();
            _textureCacheValid = true;
        }
        var doc = _state.Document;

        // A live edit (gizmo drag or inspector drag) changes one object every frame. Keep the batch cache frozen during
        // the drag and leave the edited object out of the batches, so batches rebuild only when the drag starts and ends.
        Guid liveId = Guid.Empty;
        if (_gizmoEditing) liveId = _gizmoObjectId;
        else if (_state.IsEditingLive && _state.SingleObject is { } liveObject) liveId = liveObject.Id;
        else if (_state.IsSculpting && _state.SingleObject is { } sculptObject) liveId = sculptObject.Id;
        bool liveEdit = _gizmoEditing || _state.IsEditingLive || _state.IsSculpting;
        if (!liveEdit) _lastSettledVersion = _state.Version;
        if (!ReferenceEquals(_batchDoc, doc) || _batchVersion != _lastSettledVersion || _batchMeshRevision != _state.MeshRevision
            || _batchLiveId != liveId || _batchAssetEpoch != _assetEpoch)
            RebuildBatches(doc, liveId, _lastSettledVersion);
        UploadDecodedTextures();

        int selectionStamp = SelectionStamp();
        bool itemsValid = _itemsValid && !liveEdit && ReferenceEquals(_itemsDoc, doc) && _itemsVersion == _state.Version
            && _itemsMeshRevision == _state.MeshRevision && _itemsLiveId == liveId && _itemsAssetEpoch == _assetEpoch
            && _itemsSelectionStamp == selectionStamp;
        if (itemsValid)
        {
            UpdateSceneStamp();
            return;
        }
        _drawItems.Clear();
        _selectedItems.Clear();

        bool wantSelectionOverlay = _state.Selection.Count <= 64;
        var keep = new HashSet<Guid>();
        foreach (var o in doc.Objects)
        {
            bool selected = _state.Selection.Contains(o.Id);
            if (o.Mesh.IsEmpty)
            {
                if (!o.Visible || !IsLayerVisible(o.Layer)) continue;
                _drawItems.Add(new SceneDrawItem
                {
                    HasMarker = true, MarkerBounds = EditorState.MarkerBoundsForObject(o),
                    MarkerColor = MarkerColorForKind(o.Kind), Selected = selected,
                });
                continue;
            }
            if (!o.Visible || !IsLayerVisible(o.Layer)) continue;
            bool translucent = IsTranslucent(o);
            if (o.Id == liveId)
            {
                // The object being edited live is not in the batches; draw it on its own with its current transform.
                var gpu = GetGpu(o);
                if (gpu == null) continue;
                keep.Add(o.Id);
                string? tex = ResolveTextureKey(o);
                if (translucent)
                {
                    _drawItems.Add(new SceneDrawItem { Mesh = gpu, Transform = o.Transform, TextureKey = tex, Tint = Vector4.One, Alpha = TranslucentAlphaFor(o), Selected = selected, Translucent = true });
                }
                else
                {
                    _drawItems.Add(new SceneDrawItem { Mesh = gpu, Transform = o.Transform, TextureKey = tex, Tint = Vector4.One });
                    if (selected && wantSelectionOverlay)
                        _selectedItems.Add(new SceneDrawItem { Mesh = gpu, Transform = o.Transform, TextureKey = tex, Tint = Vector4.One, Selected = true });
                }
            }
            else if (translucent)
            {
                var gpu = GetGpu(o);
                if (gpu == null) continue;
                keep.Add(o.Id);
                _drawItems.Add(new SceneDrawItem { Mesh = gpu, Transform = o.Transform, TextureKey = ResolveTextureKey(o), Tint = Vector4.One, Alpha = TranslucentAlphaFor(o), Selected = selected, Translucent = true });
            }
            else if (selected && wantSelectionOverlay)
            {
                // Selected objects are re-drawn per object on top of their batch to show the selection tint and wireframe.
                var gpu = GetGpu(o);
                if (gpu == null) continue;
                keep.Add(o.Id);
                _selectedItems.Add(new SceneDrawItem { Mesh = gpu, Transform = o.Transform, TextureKey = ResolveTextureKey(o), Tint = Vector4.One, Selected = true });
            }
        }
        foreach (var e in doc.Entities)
        {
            if (e.SourceModelIndex > 0 || !e.Visible || !IsLayerVisible(e.Layer)) continue;
            _drawItems.Add(new SceneDrawItem
            {
                HasMarker = true, MarkerBounds = EditorState.MarkerBoundsForEntity(e),
                MarkerColor = MarkerColorForEntity(e), Selected = _state.SelectedEntityId == e.Id,
            });
        }
        // Drop GPU meshes of objects that are no longer drawn on their own (they live in the static batches).
        if (_gpu.Count > 0)
        {
            foreach (var id in _gpu.Keys.Where(id => !keep.Contains(id)).ToList())
            {
                _gpu[id].Gpu?.Dispose();
                _gpu.Remove(id);
            }
        }
        _itemsValid = !liveEdit;
        _itemsDoc = doc; _itemsVersion = _state.Version; _itemsMeshRevision = _state.MeshRevision;
        _itemsLiveId = liveId; _itemsAssetEpoch = _assetEpoch; _itemsSelectionStamp = selectionStamp;
        UpdateSceneStamp();
    }

    private static void AddMatrix(ref HashCode hc, in Matrix4x4 m)
    {
        hc.Add(m.M11); hc.Add(m.M12); hc.Add(m.M13); hc.Add(m.M14);
        hc.Add(m.M21); hc.Add(m.M22); hc.Add(m.M23); hc.Add(m.M24);
        hc.Add(m.M31); hc.Add(m.M32); hc.Add(m.M33); hc.Add(m.M34);
        hc.Add(m.M41); hc.Add(m.M42); hc.Add(m.M43); hc.Add(m.M44);
    }

    /// <summary>Changes whenever the object or entity selection changes (order independent).</summary>
    private int SelectionStamp()
    {
        int h = _state.Selection.Count * 397 ^ (_state.SelectedEntityId?.GetHashCode() ?? 0);
        foreach (var id in _state.Selection) h ^= id.GetHashCode();
        return h;
    }

    /// <summary>Hash of everything the viewports draw. When it does not change, cached viewport images are reused.</summary>
    /// <summary>Rebuilds the viewport helper lines (lights, sun, triggers, clips) when the document changed.</summary>
    private void EnsureOverlays()
    {
        var doc = _state.Document;
        if (ReferenceEquals(_overlayDoc, doc) && _overlayVersion == _state.Version) return;
        if (_state.IsSculpting && ReferenceEquals(_overlayDoc, doc)) return; // mesh dabs do not move lights, triggers or clips
        _overlayDoc = doc;
        _overlayVersion = _state.Version;
        _overlays = EntityOverlayBuilder.Build(doc);
    }

    private void UpdateSceneStamp()
    {
        EnsureOverlays();
        var hc = new HashCode();
        hc.Add(_state.Version); hc.Add(_state.MeshRevision); hc.Add(_assetEpoch);
        hc.Add(_overlays.Count); hc.Add(_renderSettings.ShowEntityOverlays);
        hc.Add(_drawItems.Count); hc.Add(_selectedItems.Count); hc.Add(_batchItems.Count); hc.Add(_renderer.Textures.Count);
        hc.Add(_state.SelectedEntityId); hc.Add(_state.Selection.Count);
        int selHash = 0;
        foreach (var id in _state.Selection) selHash ^= id.GetHashCode();
        hc.Add(selHash);
        hc.Add(_renderSettings.ShowGrid); hc.Add(_renderSettings.Wireframe);
        hc.Add(_renderSettings.GridStep); hc.Add(_renderSettings.GridExtent);
        hc.Add(_renderSettings.ClearTop); hc.Add(_renderSettings.ClearBottom); hc.Add(_renderSettings.SelectionColor);
        hc.Add(_state.Document.GetHashCode());
        _sceneStamp = hc.ToHashCode();
    }

    private MapDocument? _layerCacheDoc;
    private long _layerCacheVersion = long.MinValue;
    private readonly Dictionary<string, bool> _layerVisible = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Layer visibility lookup without rescanning the layer list for every object.</summary>
    private bool IsLayerVisible(string layerName)
    {
        var doc = _state.Document;
        if (!ReferenceEquals(_layerCacheDoc, doc) || _layerCacheVersion != _state.Version)
        {
            _layerCacheDoc = doc;
            _layerCacheVersion = _state.Version;
            _layerVisible.Clear();
            var layers = doc.Layers;
            for (int i = 0; i < layers.Count; i++) _layerVisible[layers[i].Name] = layers[i].Visible;
        }
        return !_layerVisible.TryGetValue(layerName, out bool visible) || visible;
    }

    /// <summary>Merges all visible opaque objects into one world-space vertex buffer per texture (one draw call per material).</summary>
    private void RebuildBatches(MapDocument doc, Guid liveId, long batchVersion)
    {
        _batchDoc = doc;
        _batchVersion = batchVersion;
        _batchMeshRevision = _state.MeshRevision;
        _batchLiveId = liveId;
        _batchAssetEpoch = _assetEpoch;
        _textureKeys.Clear();
        _translucentCache.Clear();
        _materialKeyCache.Clear();
        _prefetcher.Reset();
        _requestedTextureKeys.Clear();
        foreach (var b in _batches) b.Gpu?.Dispose();
        _batches.Clear();
        _batchItems.Clear();

        var groups = new Dictionary<string, FloatBuffer>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in doc.Objects)
        {
            if (o.Mesh.IsEmpty || !o.Visible || o.Id == liveId) continue;
            if (!IsLayerVisible(o.Layer) || IsTranslucent(o)) continue;
            var tris = o.Mesh.GetRenderTriangles(o.Transform);
            if (tris.Count == 0) continue;
            var xf = o.Transform;
            bool identity = xf.Position == Vector3.Zero && xf.Rotation == Quaternion.Identity && xf.Scale == Vector3.One;
            Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(xf.Rotation);
            var materials = o.Mesh.Materials;
            foreach (var t in tris)
            {
                string key = "";
                if ((uint)t.Material < (uint)materials.Count) key = MaterialTextureKey(materials[t.Material]) ?? "";
                if (!groups.TryGetValue(key, out var buffer)) groups[key] = buffer = new FloatBuffer(8192);
                AddBatchVertex(buffer, in t, identity, rotation, 0);
                AddBatchVertex(buffer, in t, identity, rotation, 1);
                AddBatchVertex(buffer, in t, identity, rotation, 2);
            }
        }
        var pending = new List<(string Key, string Id)>();
        foreach (var kv in groups.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var gpu = new GpuBatch(_gl, kv.Value.Data, kv.Value.Count);
            _batches.Add(new RenderBatch { Gpu = gpu });
            _batchItems.Add(new SceneBatchItem { Batch = gpu, TextureKey = kv.Key.Length == 0 ? null : kv.Key });
            if (kv.Key.Length > 0) pending.Add((kv.Key, kv.Key["mat:".Length..]));
        }
        // Decode the texture of every material batch that has no GPU texture yet on worker threads; results stream in
        // through UploadDecodedTextures. Textures already uploaded survive batch rebuilds, so edits do not reload them.
        var vfs = _state.Vfs;
        if (vfs != null)
            foreach (var (key, id) in pending)
                if (!_renderer.Textures.TryGetExisting(key, out _) && _requestedTextureKeys.Add(key))
                    _prefetcher.Enqueue(key, id, vfs, _assetEpoch);
    }

    private static void AddBatchVertex(FloatBuffer buffer, in MeshRenderTriangle t, bool identity, Matrix4x4 rotation, int corner)
    {
        DVector3 p;
        Vector2 uv;
        Vector4 color;
        Vector3 normal;
        switch (corner)
        {
            case 0: p = t.P0; uv = t.U0; color = t.C0; normal = t.N0; break;
            case 1: p = t.P1; uv = t.U1; color = t.C1; normal = t.N1; break;
            default: p = t.P2; uv = t.U2; color = t.C2; normal = t.N2; break;
        }
        if (!identity) normal = Vector3.TransformNormal(normal, rotation);
        buffer.Add((float)p.X); buffer.Add((float)p.Y); buffer.Add((float)p.Z);
        buffer.Add(normal.X); buffer.Add(normal.Y); buffer.Add(normal.Z);
        buffer.Add(uv.X); buffer.Add(uv.Y);
        buffer.Add(color.X); buffer.Add(color.Y); buffer.Add(color.Z); buffer.Add(color.W);
    }

    /// <summary>Uploads background-decoded textures to the GPU, bounded per frame so streaming in 1000+ textures stays smooth.</summary>
    private void UploadDecodedTextures()
    {
        int uploaded = 0;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (uploaded < 8 && _prefetcher.TryTake(out var result))
        {
            if (result.Epoch != _assetEpoch) continue; // result of an older document or VFS
            if (result.Rgba == null || result.Width <= 0 || result.Height <= 0 || result.Rgba.Length < result.Width * result.Height * 4) continue;
            uint texture = _renderer.Textures.Upload(result.Width, result.Height, result.Rgba);
            _renderer.Textures.Put(result.Key, texture);
            uploaded++;
            // Always take at least two so the queue keeps draining even when single uploads are slow.
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (uploaded >= 2 && elapsedMs >= 4.0) break;
        }
    }

    /// <summary>Texture key ("mat:&lt;source id&gt;") for a mesh material path such as "materials/wall/wall.vmat". Tool and generated materials stay untextured.</summary>
    private string? MaterialTextureKey(string material)
    {
        if (string.IsNullOrWhiteSpace(material)) return null;
        if (_materialKeyCache.TryGetValue(material, out string? cached)) return cached;
        string id = material.Replace('\\', '/').Trim();
        if (id.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)) id = id["materials/".Length..];
        if (id.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase)) id = id[..^5];
        string? key = null;
        if (id.Length > 0 && !id.StartsWith("sboxforge/", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("tools/", StringComparison.OrdinalIgnoreCase))
            key = "mat:" + id.ToLowerInvariant();
        _materialKeyCache[material] = key;
        return key;
    }

    private GpuMesh? GetGpu(MapObject o)
    {
        if (o.Mesh.IsEmpty) return null;
        if (_gpu.TryGetValue(o.Id, out var entry) && entry.Gpu != null && ReferenceEquals(entry.Mesh, o.Mesh) && entry.Revision == _state.MeshRevision)
            return entry.Gpu;
        entry?.Gpu?.Dispose();
        GpuMesh gpu = _renderer.Upload(o.Mesh);
        _gpu[o.Id] = new GpuEntry { Mesh = o.Mesh, Revision = _state.MeshRevision, Gpu = gpu };
        return gpu;
    }

    /// <summary>
    /// Texture key of an object drawn on its own (selected, translucent or being edited live). Uses the same key format
    /// as the static batches, so a texture already uploaded for a batch is reused and never decoded twice. A texture
    /// that is not uploaded yet is requested from the background prefetcher; the miss is not cached so the object picks
    /// the texture up as soon as it arrives.
    /// </summary>
    private string? ResolveTextureKey(MapObject o)
    {
        if (_textureKeys.TryGetValue(o.Id, out string? cached)) return cached;
        var vfs = _state.Vfs;
        if (vfs == null) return null;
        string? key = null;
        if (!string.IsNullOrWhiteSpace(o.SourceMaterial)) key = MaterialTextureKey(o.SourceMaterial);
        if (key == null)
        {
            foreach (string m in o.Mesh.Materials)
            {
                key = MaterialTextureKey(m);
                if (key != null) break;
            }
        }
        if (key == null)
        {
            _textureKeys[o.Id] = null;
            return null;
        }
        if (!_renderer.Textures.TryGetExisting(key, out _))
        {
            if (_requestedTextureKeys.Add(key)) _prefetcher.Enqueue(key, key["mat:".Length..], vfs, _assetEpoch);
            return null;
        }
        _textureKeys[o.Id] = key;
        return key;
    }

    /// <summary>Opacity suggested by the material preview (water ~0.70, refract ~0.45).</summary>
    private float TranslucentAlphaFor(MapObject o)
    {
        var mats = o.Mesh.Materials;
        return mats.Count == 0 ? 0f : MaterialPreviewResolver.Resolve(_state.Vfs, mats[0]).Alpha;
    }

    private bool IsTranslucent(MapObject o)
    {
        if (_translucentCache.TryGetValue(o.Id, out bool cached)) return cached;
        bool t = false;
        var vfs = _state.Vfs;
        foreach (string m in o.Mesh.Materials)
        {
            if (MaterialPreviewResolver.IsTranslucentMaterial(vfs, m)) { t = true; break; }
        }
        _translucentCache[o.Id] = t;
        return t;
    }

    private static Vector4 MarkerColorForKind(MapObjectKind kind) => kind switch
    {
        MapObjectKind.StaticProp => new Vector4(1.0f, 0.70f, 0.30f, 0.95f),
        MapObjectKind.Trigger => new Vector4(0.25f, 0.85f, 0.95f, 0.9f),
        MapObjectKind.Clip => new Vector4(0.55f, 0.60f, 0.80f, 0.9f),
        _ => new Vector4(0.80f, 0.85f, 0.95f, 0.9f),
    };

    private Vector4 MarkerColorForEntity(MapEntity e)
    {
        // Allocation-free comparisons: this runs for every entity marker on every frame.
        string cls = e.ClassName ?? "";
        if (cls.StartsWith("light", StringComparison.OrdinalIgnoreCase)) return new Vector4(1.0f, 0.90f, 0.35f, 1f);
        if (cls.StartsWith("info_player", StringComparison.OrdinalIgnoreCase)) return new Vector4(0.35f, 1.0f, 0.45f, 1f);
        if (cls.Equals("sky_camera", StringComparison.OrdinalIgnoreCase)) return new Vector4(0.35f, 0.85f, 1.0f, 1f);
        if (cls.StartsWith("logic_", StringComparison.OrdinalIgnoreCase)) return new Vector4(1.0f, 0.50f, 0.85f, 1f);
        if (cls.StartsWith("env_", StringComparison.OrdinalIgnoreCase)) return new Vector4(0.60f, 0.75f, 1.0f, 1f);
        if (cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase)) return new Vector4(0.25f, 0.85f, 0.95f, 1f);
        return new Vector4(0.95f, 0.55f, 0.55f, 1f);
    }

    private bool IsEntityVisible(MapEntity e) => _state.IsEntityVisible(e);

    // ------------------------------------------------------------------ Viewports window

    private void DrawViewportsWindow()
    {
        if (!_layoutInitialized) ImGui.SetNextWindowDockID(_dockId, ImGuiCond.FirstUseEver);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(4f, 4f));
        var flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (!ImGui.Begin("Viewports", flags))
        {
            ImGui.End();
            ImGui.PopStyleVar();
            return;
        }
        ImGui.PopStyleVar();
        Vector2 avail = ImGui.GetContentRegionAvail();
        if (avail.X < 80 || avail.Y < 80) { ImGui.End(); return; }
        const float gap = 4f;
        float w = MathF.Floor((avail.X - gap) * 0.5f), h = MathF.Floor((avail.Y - gap) * 0.5f);
        Vector2 start = ImGui.GetCursorScreenPos();
        DrawViewportCell(0, start, new Vector2(w, h));                                             // Perspective (top-left)
        DrawViewportCell(1, start + new Vector2(w + gap, 0), new Vector2(avail.X - w - gap, h));   // Top (top-right)
        DrawViewportCell(2, start + new Vector2(0, h + gap), new Vector2(w, avail.Y - h - gap));   // Front (bottom-left)
        DrawViewportCell(3, start + new Vector2(w + gap, h + gap), new Vector2(avail.X - w - gap, avail.Y - h - gap)); // Side
        ImGui.End();
    }

    private void DrawViewportCell(int index, Vector2 min, Vector2 size)
    {
        var io = ImGui.GetIO();
        size = new Vector2(MathF.Max(32f, size.X), MathF.Max(32f, size.Y));
        var cam = _cameras[index];
        int pw = Math.Max(32, (int)MathF.Round(size.X));
        int ph = Math.Max(32, (int)MathF.Round(size.Y));
        var fb = _framebuffers[index];
        fb.Resize(pw, ph);

        float aspect = size.X / MathF.Max(1f, size.Y);
        Matrix4x4 view = cam.GetView();
        Matrix4x4 proj = cam.GetProjection(aspect);
        // Re-render only when the view matrices, the size, the scene or the render settings changed; otherwise reuse the image.
        var hc = new HashCode();
        hc.Add(pw); hc.Add(ph); hc.Add(_sceneStamp);
        AddMatrix(ref hc, view);
        AddMatrix(ref hc, proj);
        int renderKey = hc.ToHashCode();
        if (_viewportRenderKeys[index] != renderKey)
        {
            fb.Bind();
            _renderer.Render(cam, pw, ph, _drawItems, _renderSettings, _batchItems, _selectedItems, _overlays);
            Framebuffer.Unbind(_gl);
            _viewportRenderKeys[index] = renderKey;
        }

        var dl = ImGui.GetWindowDrawList();
        ImGui.SetCursorScreenPos(min);
        ImGui.PushID(index);
        ImGui.Image(new ImTextureRef(null, new ImTextureID((ulong)fb.ColorTexture)), size, new Vector2(0f, 1f), new Vector2(1f, 0f));
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##viewport", size);
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked();
        ImGui.PopID();

        bool gizmoAvailable = _state.SubMode == SubObjectMode.Object && _state.SingleObject is { } so && !_state.IsObjectLocked(so) && !so.Mesh.IsEmpty;
        if (SculptToolActive) gizmoAvailable = false;
        bool gizmoHover = false, gizmoUsing = false;

        // Camera navigation.
        if (hovered)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
            {
                _navViewport = index;
                _activeViewport = index;
            }
            if (io.MouseWheel != 0f) cam.Zoom(io.MouseWheel);
        }
        if (_navViewport == index)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.IsMouseDown(ImGuiMouseButton.Middle)) _navViewport = -1;
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Middle) || (ImGui.IsMouseDragging(ImGuiMouseButton.Right) && (cam.IsOrthographic || io.KeyShift)))
                cam.Pan(io.MouseDelta.X, io.MouseDelta.Y, size.Y);
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Right) && !cam.IsOrthographic)
                cam.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
        }

        // Gizmo manipulation (object mode, single selection). Always drawn; ImGuizmo checks hover itself.
        if (gizmoAvailable)
        {
            var obj = _state.SingleObject!;
            // ImGuizmo works with row-vector math on flat float[16] arrays, which is exactly how System.Numerics stores its
            // matrices (translation in elements 12..14), so the matrices go in and come back without transposing.
            Matrix4x4 model = obj.Transform.Matrix;
            var op = _gizmoOp == 1 ? ImGuizmoOperation.Rotate : _gizmoOp == 2 ? ImGuizmoOperation.Scale : ImGuizmoOperation.Translate;
            var mode = _gizmoWorldSpace ? ImGuizmoMode.World : ImGuizmoMode.Local;
            ImGuizmo.PushID("viewport_" + index);
            ImGuizmo.SetDrawlist();
            ImGuizmo.SetRect(min.X, min.Y, size.X, size.Y);
            ImGuizmo.SetOrthographic(cam.IsOrthographic);
            ImGuizmo.SetGizmoSizeClipSpace(0.11f);
            ImGuizmo.Enable(true);
            if (ImGuizmo.Manipulate(ref view, ref proj, op, mode, ref model))
            {
                if (Matrix4x4.Decompose(model, out Vector3 scale, out Quaternion rotation, out Vector3 translation))
                {
                    if (!_gizmoEditing || _gizmoObjectId != obj.Id)
                    {
                        _gizmoObjectId = obj.Id;
                        _gizmoEditing = true;
                        _state.BeginGizmoEdit(_gizmoOp == 1 ? "Rotate object" : _gizmoOp == 2 ? "Scale object" : "Move object");
                    }
                    _state.SetObjectTransformLive(obj.Id, translation, Quaternion.Normalize(rotation), scale);
                }
            }
            gizmoHover = ImGuizmo.IsOver() || ImGuizmo.IsUsing();
            gizmoUsing = ImGuizmo.IsUsing();
            ImGuizmo.PopID();
            if (_gizmoEditing && _gizmoObjectId == obj.Id && !gizmoUsing)
            {
                _state.EndGizmoEdit();
                _gizmoEditing = false;
            }
        }
        else if (_gizmoEditing)
        {
            _state.EndGizmoEdit();
            _gizmoEditing = false;
        }

        // Sculpt brush (when sculpt mode is on, left-drag sculpts instead of picking).
        bool sculptHandled = HandleSculptViewportInput(index, cam, min, size, hovered, aspect);

        // Click picking (left button, not on the gizmo).
        if (clicked && hovered && !gizmoHover && !sculptHandled)
        {
            _activeViewport = index;
            Vector2 mouse = io.MousePos;
            float ndcX = (mouse.X - min.X) / size.X * 2f - 1f;
            float ndcY = 1f - (mouse.Y - min.Y) / size.Y * 2f;
            var pick = _state.Pick(cam, new Vector2(ndcX, ndcY), aspect);
            bool additive = io.KeyCtrl || io.KeyShift;
            bool wasSelected = pick.ObjectId.HasValue && _state.Selection.Contains(pick.ObjectId.Value);
            _state.HandlePick(pick, additive);
            if (pick.HasHit) _hoverInfo = DescribePick(pick);
            else _hoverInfo = "";
            if (pick.ObjectId.HasValue && wasSelected && !additive) FrameObjectOnViewport(pick.ObjectId.Value);
        }

        // Overlays: border, label, hint, hover info.
        uint border = index == _activeViewport
            ? HexCol(_theme.Accent.X, _theme.Accent.Y, _theme.Accent.Z, 1f)
            : HexCol(_theme.Border.X, _theme.Border.Y, _theme.Border.Z, 0.9f);
        dl.AddRect(min, min + size, border, 0f, index == _activeViewport ? 2f : 1f);
        string label = cam.Kind switch
        {
            ViewportKind.Perspective => $"Perspective  [{(cam.IsOrthographic ? "Ortho" : "Persp")}]",
            ViewportKind.Top => "Top (XY)",
            ViewportKind.Front => "Front (Y+)",
            _ => "Side (X-)",
        };
        dl.AddRectFilled(min + new Vector2(0, 0), min + new Vector2(ImGui.CalcTextSize(label).X + 18f, 24), _theme.IsLight ? 0xE6FFFFFFu : 0x66000000u, 0f);
        dl.AddText(min + new Vector2(8, 5), HexCol(_theme.Text.X, _theme.Text.Y, _theme.Text.Z, 1f), label);
        string sub = $"{_state.Document.Objects.Count} objects  {_state.Document.Entities.Count} entities";
        dl.AddText(min + new Vector2(8, size.Y - 22), HexCol(_theme.Text.X, _theme.Text.Y, _theme.Text.Z, 0.72f), sub);
        if (index == _activeViewport && _hoverInfo.Length > 0)
            dl.AddText(min + new Vector2(8, size.Y - 40), HexCol(_theme.Accent.X, _theme.Accent.Y, _theme.Accent.Z, 1f), _hoverInfo);
    }

    private void FrameObjectOnViewport(Guid id)
    {
        var o = _state.Document.FindObject(id);
        if (o == null) return;
        var b = o.WorldBounds;
        if (!b.IsValid) b = EditorState.MarkerBoundsForObject(o);
        if (b.IsValid) _cameras[0].Frame(b);
    }

    private string DescribePick(PickResult pick)
    {
        if (pick.ObjectId.HasValue)
        {
            var o = _state.Document.FindObject(pick.ObjectId.Value);
            if (o != null)
            {
                string extra = pick.FaceId >= 0 ? $"  face {pick.FaceId}" : "";
                return $"{o.Name} ({o.Kind}){extra}";
            }
        }
        if (pick.EntityId.HasValue)
        {
            var e = _state.Document.Entities.FirstOrDefault(x => x.Id == pick.EntityId.Value);
            if (e != null) return $"{e.ClassName} -> {e.MappedClass}";
        }
        return "";
    }
}
