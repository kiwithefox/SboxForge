using System.Numerics;
using Silk.NET.OpenGL;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Renderer;

/// <summary>One drawable entry for a viewport frame.</summary>
public struct SceneDrawItem
{
    public GpuMesh? Mesh;
    public Transform3D Transform;
    public string? TextureKey;
    public Vector4 Tint;
    public bool Selected;
    public bool Wireframe;
    public bool Translucent;
    /// <summary>Opacity for the see-through pass (0 = pick the default translucency, 0.72).</summary>
    public float Alpha;
    public bool HasMarker;
    public DBounds MarkerBounds;
    public Vector4 MarkerColor;
}

/// <summary>One merged static batch draw: opaque world-space triangles that share a texture.</summary>
public struct SceneBatchItem
{
    public GpuBatch? Batch;
    public string? TextureKey;
}

public sealed class SceneRenderSettings
{
    public bool ShowGrid { get; set; } = true;
    public bool Wireframe { get; set; }
    /// <summary>Draw helper overlays for lights, the sun, triggers and player clips.</summary>
    public bool ShowEntityOverlays { get; set; } = true;
    public float GridStep { get; set; } = 64f;
    public float GridExtent { get; set; } = 2048f;
    public Vector3 ClearTop { get; set; } = new(0.16f, 0.19f, 0.26f);
    public Vector3 ClearBottom { get; set; } = new(0.05f, 0.06f, 0.09f);
    public Vector4 SelectionColor { get; set; } = new(1.0f, 0.62f, 0.18f, 1f);
}

/// <summary>Draws the editor scene into an offscreen framebuffer: background, grid, meshes, selection and markers.</summary>
public sealed class SceneRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly ShaderProgram _meshShader;
    private readonly ShaderProgram _lineShader;
    private readonly ShaderProgram _bgShader;
    private readonly uint _lineVao, _lineVbo;
    private readonly uint _bgVao;
    private float[] _lineData = new float[4096 * 7];
    private int _lineFloats;
    private readonly List<int> _translucentOrder = new();

    public GlTextureCache Textures { get; }

    public SceneRenderer(GL gl)
    {
        _gl = gl;
        Textures = new GlTextureCache(gl);
        _meshShader = new ShaderProgram(gl, MeshVertex, MeshFragment, "mesh");
        _lineShader = new ShaderProgram(gl, LineVertex, LineFragment, "line");
        _bgShader = new ShaderProgram(gl, BgVertex, BgFragment, "background");
        _lineVao = gl.GenVertexArray();
        _lineVbo = gl.GenBuffer();
        gl.BindVertexArray(_lineVao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        unsafe
        {
            uint stride = 7 * sizeof(float);
            gl.EnableVertexAttribArray(0);
            gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            gl.EnableVertexAttribArray(1);
            gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        }
        gl.BindVertexArray(0);
        _bgVao = gl.GenVertexArray();
    }

    public GpuMesh Upload(HalfEdgeMesh mesh) => new(_gl, mesh);

    public void Render(Camera camera, int width, int height, IReadOnlyList<SceneDrawItem> items, SceneRenderSettings? settings = null,
        IReadOnlyList<SceneBatchItem>? batches = null, IReadOnlyList<SceneDrawItem>? selected = null, IReadOnlyList<OverlayLine>? overlays = null)
    {
        settings ??= new SceneRenderSettings();
        width = System.Math.Max(1, width); height = System.Math.Max(1, height);
        float aspect = width / (float)height;
        Matrix4x4 view = camera.GetView();
        Matrix4x4 proj = camera.GetProjection(aspect);
        Matrix4x4 viewProj = view * proj;

        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.ClearColor(settings.ClearBottom.X, settings.ClearBottom.Y, settings.ClearBottom.Z, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit | ClearBufferMask.StencilBufferBit);

        // 1. Gradient background.
        _gl.Disable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.CullFace);
        _gl.Disable(EnableCap.Blend);
        _bgShader.Use();
        _bgShader.SetVec3("uTop", settings.ClearTop);
        _bgShader.SetVec3("uBottom", settings.ClearBottom);
        _gl.BindVertexArray(_bgVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.BindVertexArray(0);

        // 2. Grid (world XY plane at z = 0).
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.DepthMask(true);
        if (settings.ShowGrid) BuildGrid(settings);
        else _lineFloats = 0;

        // 3. Opaque geometry: merged static batches, then per-object items, then the selection tint overlay and wireframes.
        DrawLines(viewProj, 1f);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.Disable(EnableCap.CullFace);
        _meshShader.Use();
        _meshShader.SetInt("uTex", 0);
        _meshShader.SetVec3("uCamPos", camera.Position);
        _meshShader.SetInt("uWire", 0);
        if (batches != null)
        {
            for (int i = 0; i < batches.Count; i++) DrawBatch(batches[i], viewProj);
        }
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Translucent || it.Mesh == null) continue;
            DrawMesh(in it, viewProj, settings);
        }
        // Selected objects are drawn again with the selection tint, pulled slightly forward so they cover their batch.
        if (selected != null && selected.Count > 0)
        {
            _gl.Enable(EnableCap.PolygonOffsetFill);
            _gl.PolygonOffset(-1f, -1f);
            _gl.DepthMask(false);
            for (int i = 0; i < selected.Count; i++)
            {
                var it = selected[i];
                if (it.Mesh == null || it.Translucent) continue;
                DrawMesh(in it, viewProj, settings);
            }
            _gl.DepthMask(true);
            _gl.Disable(EnableCap.PolygonOffsetFill);
        }
        // Wireframe overlay for selected / wireframe objects.
        if (settings.Wireframe && batches != null)
        {
            for (int i = 0; i < batches.Count; i++) DrawBatchWire(batches[i], viewProj, settings.SelectionColor);
        }
        if (selected != null)
        {
            for (int i = 0; i < selected.Count; i++)
            {
                var it = selected[i];
                if (it.Translucent || it.Mesh == null) continue;
                DrawMeshWire(in it, viewProj, settings);
            }
        }
        if (settings.Wireframe)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.Translucent || it.Mesh == null) continue;
                DrawMeshWire(in it, viewProj, settings);
            }
        }
        // Translucent pass: blend from the farthest surface to the nearest so overlapping water/glass layers combine correctly.
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthMask(false);
        _meshShader.Use();
        _meshShader.SetInt("uTex", 0);
        _meshShader.SetVec3("uCamPos", camera.Position);
        _meshShader.SetInt("uWire", 0);
        _translucentOrder.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (!it.Translucent || it.Mesh == null) continue;
            if (it.Alpha > 0f && it.Alpha <= 0.004f) continue;
            _translucentOrder.Add(i);
        }
        if (_translucentOrder.Count > 1)
        {
            Vector3 camPos = camera.Position;
            _translucentOrder.Sort((a, b) =>
            {
                float da = (items[a].Transform.Position - camPos).LengthSquared();
                float db = (items[b].Transform.Position - camPos).LengthSquared();
                return db.CompareTo(da);
            });
        }
        for (int k = 0; k < _translucentOrder.Count; k++)
        {
            var it = items[_translucentOrder[k]];
            DrawMesh(in it, viewProj, settings);
        }
        _gl.DepthMask(true);

        // 4. Markers (entities, empty props), helper overlays (lights, sun, triggers, clips) and origin axes.
        _lineFloats = 0;
        BuildMarkers(items, settings);
        if (settings.ShowEntityOverlays && overlays != null && overlays.Count > 0) AppendOverlays(overlays);
        UploadLines();
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.DepthMask(true);
        DrawLines(viewProj, 1f);

        _gl.BindVertexArray(0);
        _gl.Disable(EnableCap.Blend);
        _gl.PolygonMode(GLEnum.FrontAndBack, PolygonMode.Fill);
        _gl.UseProgram(0);
    }

    private void DrawBatch(in SceneBatchItem it, Matrix4x4 viewProj)
    {
        var batch = it.Batch;
        if (batch == null || batch.VertexCount == 0) return;
        _meshShader.SetMatrix("uModel", Matrix4x4.Identity);
        _meshShader.SetMatrix("uViewProj", viewProj);
        _meshShader.SetVec4("uTint", Vector4.One);
        _meshShader.SetFloat("uSelected", 0f);
        _meshShader.SetFloat("uAlpha", 1f);
        _meshShader.SetInt("uTranslucent", 0);
        bool textured = false;
        if (!string.IsNullOrEmpty(it.TextureKey) && Textures.TryGetExisting(it.TextureKey!, out uint tex))
        {
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, tex);
            textured = true;
        }
        _meshShader.SetInt("uHasTex", textured ? 1 : 0);
        _meshShader.SetInt("uWire", 0);
        _gl.BindVertexArray(batch.Vao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)batch.VertexCount);
        _gl.BindVertexArray(0);
        if (textured)
        {
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, 0);
        }
    }

    private void DrawBatchWire(in SceneBatchItem it, Matrix4x4 viewProj, Vector4 color)
    {
        var batch = it.Batch;
        if (batch == null || batch.VertexCount == 0) return;
        _meshShader.Use();
        _meshShader.SetMatrix("uModel", Matrix4x4.Identity);
        _meshShader.SetMatrix("uViewProj", viewProj);
        _meshShader.SetVec4("uTint", new Vector4(color.X, color.Y, color.Z, 1f));
        _meshShader.SetFloat("uSelected", 0f);
        _meshShader.SetFloat("uAlpha", 1f);
        _meshShader.SetInt("uHasTex", 0);
        _meshShader.SetInt("uWire", 1);
        _gl.Enable(EnableCap.PolygonOffsetLine);
        _gl.PolygonOffset(-1.5f, -1.5f);
        _gl.PolygonMode(GLEnum.FrontAndBack, PolygonMode.Line);
        _gl.DepthMask(false);
        _gl.BindVertexArray(batch.Vao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)batch.VertexCount);
        _gl.BindVertexArray(0);
        _gl.PolygonMode(GLEnum.FrontAndBack, PolygonMode.Fill);
        _gl.Disable(EnableCap.PolygonOffsetLine);
        _gl.DepthMask(true);
        _meshShader.SetInt("uWire", 0);
    }

    private void DrawMesh(in SceneDrawItem it, Matrix4x4 viewProj, SceneRenderSettings settings)
    {
        var mesh = it.Mesh!;
        Matrix4x4 model = it.Transform.Matrix;
        _meshShader.SetMatrix("uModel", model);
        _meshShader.SetMatrix("uViewProj", viewProj);
        _meshShader.SetVec4("uTint", it.Tint == default ? Vector4.One : it.Tint);
        _meshShader.SetFloat("uSelected", it.Selected ? 1f : 0f);
        _meshShader.SetFloat("uAlpha", it.Translucent ? (it.Alpha > 0f ? it.Alpha : 0.72f) : 1f);
        _meshShader.SetInt("uTranslucent", it.Translucent ? 1 : 0);
        bool textured = false;
        if (!string.IsNullOrEmpty(it.TextureKey))
        {
            // The cache lookup has already happened in the App layer, which uploads on demand.
            if (Textures.TryGetExisting(it.TextureKey!, out uint tex))
            {
                _gl.ActiveTexture(TextureUnit.Texture0);
                _gl.BindTexture(TextureTarget.Texture2D, tex);
                textured = true;
            }
        }
        _meshShader.SetInt("uHasTex", textured ? 1 : 0);
        _gl.BindVertexArray(mesh.Vao);
        foreach (var sub in mesh.Submeshes)
        {
            if (sub.IndexCount <= 0) continue;
            unsafe { _gl.DrawElements(PrimitiveType.Triangles, (uint)sub.IndexCount, DrawElementsType.UnsignedInt, (void*)(sub.FirstIndex * sizeof(uint))); }
        }
        _gl.BindVertexArray(0);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    private void DrawMeshWire(in SceneDrawItem it, Matrix4x4 viewProj, SceneRenderSettings settings)
    {
        var mesh = it.Mesh!;
        _meshShader.Use();
        _meshShader.SetMatrix("uModel", it.Transform.Matrix);
        _meshShader.SetMatrix("uViewProj", viewProj);
        Vector4 color = it.Selected || settings.Wireframe ? settings.SelectionColor : new Vector4(0.6f, 0.85f, 1f, 1f);
        _meshShader.SetVec4("uTint", new Vector4(color.X, color.Y, color.Z, 1f));
        _meshShader.SetFloat("uSelected", 0f);
        _meshShader.SetFloat("uAlpha", 1f);
        _meshShader.SetInt("uHasTex", 0);
        _meshShader.SetInt("uWire", 1);
        _gl.Enable(EnableCap.PolygonOffsetLine);
        _gl.PolygonOffset(-1.5f, -1.5f);
        _gl.PolygonMode(GLEnum.FrontAndBack, PolygonMode.Line);
        _gl.DepthMask(false);
        _gl.BindVertexArray(mesh.Vao);
        foreach (var sub in mesh.Submeshes)
        {
            if (sub.IndexCount <= 0) continue;
            unsafe { _gl.DrawElements(PrimitiveType.Triangles, (uint)sub.IndexCount, DrawElementsType.UnsignedInt, (void*)(sub.FirstIndex * sizeof(uint))); }
        }
        _gl.BindVertexArray(0);
        _gl.PolygonMode(GLEnum.FrontAndBack, PolygonMode.Fill);
        _gl.Disable(EnableCap.PolygonOffsetLine);
        _gl.DepthMask(true);
        _meshShader.SetInt("uWire", 0);
    }

    private void BuildGrid(SceneRenderSettings s)
    {
        _lineFloats = 0;
        float step = MathF.Max(1f, s.GridStep);
        float extent = MathF.Max(step * 2, s.GridExtent);
        int half = (int)MathF.Round(extent / step);
        float minor = 0.24f, major = 0.40f;
        for (int i = -half; i <= half; i++)
        {
            float p = i * step;
            bool isMajor = i % 4 == 0;
            float c = isMajor ? major : minor;
            float a = isMajor ? 0.75f : 0.45f;
            if (i == 0)
            {
                AddLine(-extent, 0, 0, extent, 0, 0, 0.95f, 0.32f, 0.32f, 0.95f); // X axis (red)
                AddLine(0, -extent, 0, 0, extent, 0, 0.38f, 0.9f, 0.42f, 0.95f);  // Y axis (green)
            }
            else
            {
                AddLine(-extent, p, 0, extent, p, 0, c, c, c + 0.05f, a);
                AddLine(p, -extent, 0, p, extent, 0, c, c, c + 0.05f, a);
            }
        }
        UploadLines();
    }

    private void BuildMarkers(IReadOnlyList<SceneDrawItem> items, SceneRenderSettings settings)
    {
        _lineFloats = 0;
        foreach (var it in items)
        {
            if (!it.HasMarker) continue;
            var b = it.MarkerBounds;
            if (!b.IsValid) continue;
            // Ensure a visible minimum size so point entities show as small cubes.
            DVector3 c = b.Center, half = b.Size * 0.5;
            double minHalf = 6.0;
            double hx = System.Math.Max(half.X, minHalf), hy = System.Math.Max(half.Y, minHalf), hz = System.Math.Max(half.Z, minHalf);
            var mn = new DVector3(c.X - hx, c.Y - hy, c.Z - hz);
            var mx = new DVector3(c.X + hx, c.Y + hy, c.Z + hz);
            Vector4 col = it.Selected ? settings.SelectionColor : (it.MarkerColor == default ? new Vector4(0.95f, 0.75f, 0.35f, 1f) : it.MarkerColor);
            AddBoxLines(mn, mx, col.X, col.Y, col.Z, it.Selected ? 1f : 0.9f);
        }
    }

    /// <summary>Appends the document overlay lines (lights, sun, triggers, clips) to the marker line batch.</summary>
    private void AppendOverlays(IReadOnlyList<OverlayLine> overlays)
    {
        for (int i = 0; i < overlays.Count; i++)
        {
            var l = overlays[i];
            AddLine(l.A.X, l.A.Y, l.A.Z, l.B.X, l.B.Y, l.B.Z, l.Color.X, l.Color.Y, l.Color.Z, l.Color.W);
        }
    }

    private void AddBoxLines(DVector3 mn, DVector3 mx, float r, float g, float b, float a)
    {
        float x0 = (float)mn.X, y0 = (float)mn.Y, z0 = (float)mn.Z;
        float x1 = (float)mx.X, y1 = (float)mx.Y, z1 = (float)mx.Z;
        AddLine(x0, y0, z0, x1, y0, z0, r, g, b, a); AddLine(x1, y0, z0, x1, y1, z0, r, g, b, a);
        AddLine(x1, y1, z0, x0, y1, z0, r, g, b, a); AddLine(x0, y1, z0, x0, y0, z0, r, g, b, a);
        AddLine(x0, y0, z1, x1, y0, z1, r, g, b, a); AddLine(x1, y0, z1, x1, y1, z1, r, g, b, a);
        AddLine(x1, y1, z1, x0, y1, z1, r, g, b, a); AddLine(x0, y1, z1, x0, y0, z1, r, g, b, a);
        AddLine(x0, y0, z0, x0, y0, z1, r, g, b, a); AddLine(x1, y0, z0, x1, y0, z1, r, g, b, a);
        AddLine(x1, y1, z0, x1, y1, z1, r, g, b, a); AddLine(x0, y1, z0, x0, y1, z1, r, g, b, a);
    }

    private void AddLine(float x0, float y0, float z0, float x1, float y1, float z1, float r, float g, float b, float a)
    {
        int need = _lineFloats + 14;
        if (need > _lineData.Length) Array.Resize(ref _lineData, System.Math.Max(need, _lineData.Length * 2));
        float[] d = _lineData;
        int o = _lineFloats;
        d[o] = x0; d[o + 1] = y0; d[o + 2] = z0; d[o + 3] = r; d[o + 4] = g; d[o + 5] = b; d[o + 6] = a;
        d[o + 7] = x1; d[o + 8] = y1; d[o + 9] = z1; d[o + 10] = r; d[o + 11] = g; d[o + 12] = b; d[o + 13] = a;
        _lineFloats = need;
    }

    private void UploadLines()
    {
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        unsafe
        {
            fixed (float* p = _lineData) _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_lineFloats * sizeof(float)), _lineFloats > 0 ? p : null, BufferUsageARB.DynamicDraw);
        }
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);
    }

    private void DrawLines(Matrix4x4 viewProj, float alpha)
    {
        if (_lineFloats == 0) return;
        _lineShader.Use();
        _lineShader.SetMatrix("uViewProj", viewProj);
        _lineShader.SetFloat("uAlpha", alpha);
        _gl.BindVertexArray(_lineVao);
        _gl.DrawArrays(PrimitiveType.Lines, 0, (uint)(_lineFloats / 7));
        _gl.BindVertexArray(0);
    }

    public void Dispose()
    {
        Textures.Dispose();
        _meshShader.Dispose();
        _lineShader.Dispose();
        _bgShader.Dispose();
        _gl.DeleteVertexArray(_lineVao);
        _gl.DeleteBuffer(_lineVbo);
        _gl.DeleteVertexArray(_bgVao);
    }

    private const string MeshVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        uniform mat4 uModel;
        uniform mat4 uViewProj;
        out vec3 vNormal;
        out vec3 vWorldPos;
        out vec2 vUv;
        out vec4 vColor;
        void main()
        {
            vec4 world = uModel * vec4(aPos, 1.0);
            vWorldPos = world.xyz;
            vNormal = mat3(transpose(inverse(uModel))) * aNormal;
            vUv = aUv;
            vColor = aColor;
            gl_Position = uViewProj * world;
        }
        """;

    private const string MeshFragment = """
        #version 330 core
        in vec3 vNormal;
        in vec3 vWorldPos;
        in vec2 vUv;
        in vec4 vColor;
        uniform sampler2D uTex;
        uniform int uHasTex;
        uniform int uWire;
        uniform int uTranslucent;
        uniform float uSelected;
        uniform float uAlpha;
        uniform vec3 uCamPos;
        uniform vec4 uTint;
        out vec4 FragColor;
        void main()
        {
            vec3 N = normalize(vNormal);
            if (!gl_FrontFacing) N = -N;
            vec3 base;
            float alpha = uAlpha;
            if (uHasTex != 0)
            {
                vec4 t = texture(uTex, vec2(vUv.x, 1.0 - vUv.y));
                base = t.rgb * vColor.rgb * uTint.rgb;
                // Vertex alpha is a Source terrain blend weight, not opacity; only texture and object alpha apply.
                alpha *= t.a * uTint.a;
            }
            else if (uTranslucent != 0)
            {
                // Untextured water/glass gets a cool water tone instead of the flat grey used for opaque meshes.
                base = vec3(0.42, 0.66, 0.86) * mix(vec3(1.0), vColor.rgb, 0.25) * uTint.rgb;
            }
            else
            {
                base = vec3(0.58, 0.62, 0.70) * vColor.rgb * uTint.rgb;
            }
            vec3 col;
            if (uWire != 0)
            {
                col = uTint.rgb;
            }
            else
            {
                vec3 keyDir = normalize(vec3(0.45, 0.35, 0.82));
                vec3 fillDir = normalize(vec3(-0.6, -0.4, 0.35));
                float hemi = 0.42 + 0.30 * N.z;
                float key = max(dot(N, keyDir), 0.0) * 0.62;
                float fill = max(dot(N, fillDir), 0.0) * 0.22;
                vec3 V = normalize(uCamPos - vWorldPos);
                float spec = pow(max(dot(N, normalize(keyDir + V)), 0.0), 42.0) * 0.12;
                col = base * (hemi + key + fill) + vec3(spec);
                if (uSelected > 0.5) col = mix(col, vec3(1.0, 0.62, 0.18), 0.32);
            }
            FragColor = vec4(col, clamp(alpha, 0.0, 1.0));
        }
        """;

    private const string LineVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uViewProj;
        uniform float uAlpha;
        out vec4 vColor;
        void main()
        {
            vColor = vec4(aColor.rgb, aColor.a * uAlpha);
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string LineFragment = """
        #version 330 core
        in vec4 vColor;
        out vec4 FragColor;
        void main() { FragColor = vColor; }
        """;

    private const string BgVertex = """
        #version 330 core
        out vec2 vNdc;
        void main()
        {
            vec2 p = vec2((gl_VertexID == 1) ? 3.0 : -1.0, (gl_VertexID == 2) ? 3.0 : -1.0);
            vNdc = p;
            gl_Position = vec4(p, 0.9999, 1.0);
        }
        """;

    private const string BgFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform vec3 uTop;
        uniform vec3 uBottom;
        out vec4 FragColor;
        void main()
        {
            float t = clamp(vNdc.y * 0.5 + 0.5, 0.0, 1.0);
            FragColor = vec4(mix(uBottom, uTop, t), 1.0);
        }
        """;
}
