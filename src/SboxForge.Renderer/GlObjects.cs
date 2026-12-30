using System.Numerics;
using Silk.NET.OpenGL;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Renderer;

/// <summary>Small GLSL program wrapper with cached uniform lookups.</summary>
public sealed class ShaderProgram : IDisposable
{
    private readonly GL _gl;
    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);
    public uint Handle { get; }

    public ShaderProgram(GL gl, string vertexSource, string fragmentSource, string name = "shader")
    {
        _gl = gl;
        uint vs = Compile(ShaderType.VertexShader, vertexSource, name);
        uint fs = Compile(ShaderType.FragmentShader, fragmentSource, name);
        Handle = gl.CreateProgram();
        gl.AttachShader(Handle, vs);
        gl.AttachShader(Handle, fs);
        gl.LinkProgram(Handle);
        gl.GetProgram(Handle, ProgramPropertyARB.LinkStatus, out int ok);
        if (ok == 0)
        {
            string log = gl.GetProgramInfoLog(Handle);
            gl.DeleteShader(vs);
            gl.DeleteShader(fs);
            gl.DeleteProgram(Handle);
            throw new InvalidOperationException($"Shader '{name}' link failed: {log}");
        }
        gl.DetachShader(Handle, vs);
        gl.DetachShader(Handle, fs);
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
    }

    private uint Compile(ShaderType type, string source, string name)
    {
        uint sh = _gl.CreateShader(type);
        _gl.ShaderSource(sh, source);
        _gl.CompileShader(sh);
        _gl.GetShader(sh, ShaderParameterName.CompileStatus, out int ok);
        if (ok == 0)
        {
            string log = _gl.GetShaderInfoLog(sh);
            _gl.DeleteShader(sh);
            throw new InvalidOperationException($"Shader '{name}' {type} compile failed: {log}");
        }
        return sh;
    }

    public void Use() => _gl.UseProgram(Handle);

    public int Location(string name)
    {
        if (_uniforms.TryGetValue(name, out int loc)) return loc;
        loc = _gl.GetUniformLocation(Handle, name);
        _uniforms[name] = loc;
        return loc;
    }

    public unsafe void SetMatrix(string name, in Matrix4x4 m)
    {
        int loc = Location(name);
        if (loc < 0) return;
        fixed (float* p = &m.M11) _gl.UniformMatrix4(loc, 1, false, p);
    }

    public void SetInt(string name, int v) { int l = Location(name); if (l >= 0) _gl.Uniform1(l, v); }
    public void SetFloat(string name, float v) { int l = Location(name); if (l >= 0) _gl.Uniform1(l, v); }
    public void SetVec2(string name, float x, float y) { int l = Location(name); if (l >= 0) _gl.Uniform2(l, x, y); }
    public void SetVec3(string name, Vector3 v) { int l = Location(name); if (l >= 0) _gl.Uniform3(l, v.X, v.Y, v.Z); }
    public void SetVec4(string name, Vector4 v) { int l = Location(name); if (l >= 0) _gl.Uniform4(l, v.X, v.Y, v.Z, v.W); }

    public void Dispose() => _gl.DeleteProgram(Handle);
}

public readonly record struct GpuSubmesh(int Material, int FirstIndex, int IndexCount);

/// <summary>Indexed render mesh uploaded from a HalfEdgeMesh, grouped into one submesh per material.</summary>
public sealed class GpuMesh : IDisposable
{
    private readonly GL _gl;
    public uint Vao { get; }
    public uint Vbo { get; }
    public uint Ebo { get; }
    public IReadOnlyList<GpuSubmesh> Submeshes { get; }
    public IReadOnlyList<string> Materials { get; }
    public int IndexCount { get; }
    public DBounds LocalBounds { get; }
    public int TriangleCount { get; }

    public GpuMesh(GL gl, HalfEdgeMesh mesh)
    {
        _gl = gl;
        Materials = mesh.Materials.ToList();
        LocalBounds = mesh.Bounds;
        var tris = mesh.GetRenderTriangles();
        TriangleCount = tris.Count;
        // Interleaved vertex: position(3) normal(3) uv(2) color(4) = 12 floats.
        const int stride = 12;
        var byMaterial = new Dictionary<int, List<uint>>();
        var vertices = new List<float>(tris.Count * 3 * stride);
        uint next = 0;
        foreach (var t in tris)
        {
            if (!byMaterial.TryGetValue(t.Material, out var indices)) byMaterial[t.Material] = indices = new List<uint>();
            indices.Add(next++); indices.Add(next++); indices.Add(next++);
            Append(vertices, t.P0, t.N0, t.U0, t.C0);
            Append(vertices, t.P1, t.N1, t.U1, t.C1);
            Append(vertices, t.P2, t.N2, t.U2, t.C2);
        }
        var indexList = new List<uint>(vertices.Count / stride);
        var subs = new List<GpuSubmesh>();
        foreach (var kv in byMaterial.OrderBy(k => k.Key))
        {
            int first = indexList.Count;
            indexList.AddRange(kv.Value);
            subs.Add(new GpuSubmesh(kv.Key, first, kv.Value.Count));
        }
        Submeshes = subs;
        IndexCount = indexList.Count;

        Vao = gl.GenVertexArray();
        Vbo = gl.GenBuffer();
        Ebo = gl.GenBuffer();
        gl.BindVertexArray(Vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, Vbo);
        float[] vdata = vertices.ToArray();
        uint[] idata = indexList.ToArray();
        unsafe
        {
            fixed (float* vp = vdata) gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(vdata.Length * sizeof(float)), vp, BufferUsageARB.StaticDraw);
            gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, Ebo);
            fixed (uint* ip = idata) gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(idata.Length * sizeof(uint)), ip, BufferUsageARB.StaticDraw);
            uint sb = (uint)(stride * sizeof(float));
            gl.EnableVertexAttribArray(0);
            gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, sb, (void*)0);
            gl.EnableVertexAttribArray(1);
            gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, sb, (void*)(3 * sizeof(float)));
            gl.EnableVertexAttribArray(2);
            gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, sb, (void*)(6 * sizeof(float)));
            gl.EnableVertexAttribArray(3);
            gl.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, sb, (void*)(8 * sizeof(float)));
        }
        gl.BindVertexArray(0);
    }

    private static void Append(List<float> v, DVector3 p, Vector3 n, Vector2 uv, Vector4 c)
    {
        v.Add((float)p.X); v.Add((float)p.Y); v.Add((float)p.Z);
        v.Add(n.X); v.Add(n.Y); v.Add(n.Z);
        v.Add(uv.X); v.Add(uv.Y);
        v.Add(c.X); v.Add(c.Y); v.Add(c.Z); v.Add(c.W);
    }

    public void Dispose()
    {
        _gl.DeleteVertexArray(Vao);
        _gl.DeleteBuffer(Vbo);
        _gl.DeleteBuffer(Ebo);
    }
}

/// <summary>One merged static draw batch: triangles of many objects that share a texture, already in world space.</summary>
public sealed class GpuBatch : IDisposable
{
    private readonly GL _gl;
    public uint Vao { get; }
    public uint Vbo { get; }
    public int VertexCount { get; }

    public GpuBatch(GL gl, float[] vertices, int floatCount)
    {
        _gl = gl;
        VertexCount = floatCount / 12;
        Vao = gl.GenVertexArray();
        Vbo = gl.GenBuffer();
        gl.BindVertexArray(Vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, Vbo);
        unsafe
        {
            fixed (float* p = vertices) gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(floatCount * sizeof(float)), p, BufferUsageARB.StaticDraw);
            // Same interleaved layout as GpuMesh: position(3) normal(3) uv(2) color(4).
            uint stride = 12 * sizeof(float);
            gl.EnableVertexAttribArray(0);
            gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            gl.EnableVertexAttribArray(1);
            gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
            gl.EnableVertexAttribArray(2);
            gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
            gl.EnableVertexAttribArray(3);
            gl.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, (void*)(8 * sizeof(float)));
        }
        gl.BindVertexArray(0);
    }

    public void Dispose()
    {
        _gl.DeleteVertexArray(Vao);
        _gl.DeleteBuffer(Vbo);
    }
}

/// <summary>Offscreen render target shown inside an ImGui viewport panel.</summary>
public sealed class Framebuffer : IDisposable
{
    private readonly GL _gl;
    public uint Handle { get; private set; }
    public uint ColorTexture { get; private set; }
    private uint _depth;
    public int Width { get; private set; }
    public int Height { get; private set; }

    public Framebuffer(GL gl)
    {
        _gl = gl;
        Handle = gl.GenFramebuffer();
        ColorTexture = gl.GenTexture();
        _depth = gl.GenRenderbuffer();
    }

    public void Resize(int width, int height)
    {
        width = System.Math.Clamp(width, 16, 8192);
        height = System.Math.Clamp(height, 16, 8192);
        if (width == Width && height == Height) return;
        Width = width; Height = height;
        _gl.BindTexture(TextureTarget.Texture2D, ColorTexture);
        unsafe { _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null); }
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depth);
        _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.Depth24Stencil8, (uint)width, (uint)height);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Handle);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, ColorTexture, 0);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, _depth);
        var status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        if (status != GLEnum.FramebufferComplete) throw new InvalidOperationException($"Framebuffer incomplete: {status}");
    }

    public void Bind()
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Handle);
        _gl.Viewport(0, 0, (uint)Width, (uint)Height);
    }

    public static void Unbind(GL gl)
    {
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public void Dispose()
    {
        _gl.DeleteFramebuffer(Handle);
        _gl.DeleteTexture(ColorTexture);
        _gl.DeleteRenderbuffer(_depth);
    }
}

/// <summary>GPU texture cache keyed by material or asset id. Textures are created on demand from RGBA bytes.</summary>
public sealed class GlTextureCache : IDisposable
{
    private readonly GL _gl;
    private readonly Dictionary<string, uint> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    public uint White { get; }

    public GlTextureCache(GL gl)
    {
        _gl = gl;
        White = Upload(1, 1, new byte[] { 255, 255, 255, 255 }, mipmaps: false);
    }

    public int Count => _textures.Count;

    public uint Upload(int width, int height, byte[] rgba, bool mipmaps = true)
    {
        width = System.Math.Max(1, width); height = System.Math.Max(1, height);
        uint id = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, id);
        unsafe
        {
            fixed (byte* p = rgba) _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        }
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.Repeat);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.Repeat);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        if (mipmaps)
        {
            _gl.GenerateMipmap(TextureTarget.Texture2D);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.LinearMipmapLinear);
        }
        else _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        return id;
    }

    /// <summary>Returns the texture only if it is already cached. Never invokes a loader and never marks the key missing.</summary>
    public bool TryGetExisting(string key, out uint texture)
    {
        if (string.IsNullOrWhiteSpace(key)) { texture = 0; return false; }
        return _textures.TryGetValue(key, out texture);
    }

    /// <summary>Returns the texture for a key, invoking the loader once when it is not cached.</summary>
    public bool TryGet(string key, Func<(int Width, int Height, byte[] Rgba)?> loader, out uint texture)
    {
        texture = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (_textures.TryGetValue(key, out texture)) return true;
        if (_missing.Contains(key)) return false;
        var data = loader();
        if (data == null || data.Value.Rgba.Length < data.Value.Width * data.Value.Height * 4)
        {
            _missing.Add(key);
            texture = 0;
            return false;
        }
        texture = Upload(data.Value.Width, data.Value.Height, data.Value.Rgba);
        _textures[key] = texture;
        return true;
    }

    public void Put(string key, uint texture)
    {
        if (_textures.TryGetValue(key, out uint old) && old != texture) _gl.DeleteTexture(old);
        _textures[key] = texture;
    }

    public void Clear()
    {
        foreach (uint t in _textures.Values) _gl.DeleteTexture(t);
        _textures.Clear();
        _missing.Clear();
    }

    public void Dispose()
    {
        Clear();
        _gl.DeleteTexture(White);
    }
}
