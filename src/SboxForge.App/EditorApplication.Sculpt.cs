using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Renderer;

namespace SboxForge.App;

/// <summary>Displacement / mesh sculpting: Tools panel section, viewport brush input and the brush ring overlay.</summary>
public sealed unsafe partial class EditorApplication
{
    private bool _sculptMode;
    private bool _sculpting;
    private HalfEdgeMesh? _sculptHitMesh;
    private int[] _sculptHitTris = Array.Empty<int>();
    private int _sculptHitVertexCount = -1;

    private static readonly string[] SculptModeNames = { "Raise", "Lower", "Smooth", "Flatten" };

    /// <summary>True when sculpt mode is on and the selected object can be sculpted (gizmo and click picking step aside).</summary>
    private bool SculptToolActive => _sculptMode && _state.CanSculpt;

    /// <summary>Tools panel section: sculpt mode toggle, brush mode and brush size. The lead calls this from DrawTools.</summary>
    private void DrawSculptPanelSection()
    {
        var flags = _sculptMode ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (ImGui.CollapsingHeader("Sculpt brush", flags))
        {
            bool mode = _sculptMode;
            if (ImGui.Checkbox("Sculpt mode", ref mode)) ToggleSculptMode(mode);
            if (_sculptMode)
            {
                if (!_state.CanSculpt)
                    ImGui.TextWrapped("Select one unlocked mesh object, then left-drag in a viewport. Imported displacements and terrain work too.");
                else
                    ImGui.TextDisabled("Left-drag in a viewport to sculpt. Esc clears the selection.");
                int current = (int)_state.SculptBrushMode;
                ImGui.SetNextItemWidth(120f);
                if (ImGui.BeginCombo("Brush", SculptModeNames[current]))
                {
                    for (int i = 0; i < SculptModeNames.Length; i++)
                        if (ImGui.Selectable(SculptModeNames[i], current == i)) _state.SculptBrushMode = (SculptMode)i;
                    ImGui.EndCombo();
                }
                float radius = _state.SculptRadius;
                ImGui.SetNextItemWidth(140f);
                if (ImGui.DragFloat("Brush radius", ref radius, 1f, 8f, 2048f, "%.0f", ImGuiSliderFlags.AlwaysClamp))
                    _state.SculptRadius = System.Math.Clamp(radius, 8f, 2048f);
                float strength = _state.SculptStrength;
                ImGui.SetNextItemWidth(140f);
                if (ImGui.DragFloat("Brush strength", ref strength, 0.01f, 0.05f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                    _state.SculptStrength = System.Math.Clamp(strength, 0.05f, 3f);
                ImGui.TextDisabled(_state.SculptBrushMode switch
                {
                    SculptMode.Raise => "Raise the surface along world up.",
                    SculptMode.Lower => "Lower the surface along world up.",
                    SculptMode.Smooth => "Relax bumps toward the neighbour average.",
                    _ => "Flatten toward the surface height under the cursor.",
                });
            }
        }
        ImGui.Separator();
    }

    private void ToggleSculptMode(bool on)
    {
        if (!on) FinishSculpt();
        _sculptMode = on;
    }

    private void FinishSculpt()
    {
        if (!_sculpting) return;
        _sculpting = false;
        _state.EndSculpt();
    }

    /// <summary>
    /// Viewport brush handling. The lead calls this in DrawViewportCell after the gizmo block and before click picking,
    /// skipping picking when it returns true. left-drag sculpts the selected object; right/middle navigation still works.
    /// </summary>
    private bool HandleSculptViewportInput(int index, Camera cam, Vector2 min, Vector2 size, bool hovered, float aspect)
    {
        if (_sculpting && !_state.IsSculpting) _sculpting = false; // the document or the stroke was reset elsewhere
        if (!_sculptMode)
        {
            FinishSculpt();
            return false;
        }

        bool active = _state.CanSculpt;
        if (_sculpting && !active && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) FinishSculpt();
        if (_sculpting && _state.SingleObject == null) FinishSculpt();

        var io = ImGui.GetIO();
        bool overViewport = hovered && _navViewport != index;
        bool hasHit = false;
        Vector3 hitWorld = default;
        if (active && overViewport && TrySculptHit(cam, io.MousePos, min, size, aspect, out hitWorld)) hasHit = true;

        // End a stroke as soon as the left button is released, even when the pointer left the viewport.
        if (_sculpting && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) FinishSculpt();

        if (_sculpting && active && hasHit && ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _state.SculptAt(hitWorld);

        if (!_sculpting && active && overViewport && hasHit && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (_state.BeginSculpt())
            {
                _sculpting = true;
                _state.SculptAt(hitWorld);
            }
        }

        if (active && overViewport && hasHit) DrawSculptRing(cam, min, size, aspect, hitWorld);
        return (active && overViewport) || _sculpting;
    }

    /// <summary>Ray-casts the mouse ray against the selected object's triangles only (no BVH rebuild while sculpting).</summary>
    private bool TrySculptHit(Camera cam, Vector2 mouse, Vector2 min, Vector2 size, float aspect, out Vector3 hitWorld)
    {
        hitWorld = default;
        var obj = _state.SingleObject;
        if (obj == null || obj.Mesh.IsEmpty) return false;
        float ndcX = (mouse.X - min.X) / size.X * 2f - 1f;
        float ndcY = 1f - (mouse.Y - min.Y) / size.Y * 2f;
        var (origin, dir) = cam.ScreenRay(new Vector2(ndcX, ndcY), aspect);
        DVector3 localOrigin = obj.Transform.InverseApply(DVector3.From(origin));
        DVector3 localFar = obj.Transform.InverseApply(DVector3.From(origin + dir));
        DVector3 localRaw = localFar - localOrigin;
        double length = localRaw.Length;
        if (length < 1e-9) return false;
        DVector3 localDir = localRaw / length;

        var mesh = obj.Mesh;
        int[] tris = GetSculptTriangles(mesh);
        double best = double.MaxValue;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            int a = tris[i], b = tris[i + 1], c = tris[i + 2];
            if ((uint)a >= (uint)mesh.Vertices.Count || (uint)b >= (uint)mesh.Vertices.Count || (uint)c >= (uint)mesh.Vertices.Count) continue;
            if (SculptRayTriangle(localOrigin, localDir, mesh.Vertices[a].Position, mesh.Vertices[b].Position, mesh.Vertices[c].Position, out double t) && t < best)
                best = t;
        }
        if (best == double.MaxValue) return false;
        hitWorld = obj.Transform.Apply(localOrigin + localDir * best).ToVector3();
        return true;
    }

    /// <summary>Triangle corner indices of the mesh, cached per mesh reference so hover frames do not re-triangulate.</summary>
    private int[] GetSculptTriangles(HalfEdgeMesh mesh)
    {
        if (ReferenceEquals(_sculptHitMesh, mesh) && _sculptHitVertexCount == mesh.VertexCount && _sculptHitTris.Length > 0) return _sculptHitTris;
        var list = new List<int>(mesh.FaceCount * 3);
        for (int f = 0; f < mesh.FaceCount; f++)
        {
            foreach (var (ha, hb, hc) in mesh.TriangulateFace(f))
            {
                list.Add(mesh.HalfEdges[ha].Origin);
                list.Add(mesh.HalfEdges[hb].Origin);
                list.Add(mesh.HalfEdges[hc].Origin);
            }
        }
        _sculptHitMesh = mesh;
        _sculptHitVertexCount = mesh.VertexCount;
        _sculptHitTris = list.ToArray();
        return _sculptHitTris;
    }

    private static bool SculptRayTriangle(DVector3 origin, DVector3 dir, DVector3 a, DVector3 b, DVector3 c, out double t)
    {
        t = 0;
        DVector3 e1 = b - a, e2 = c - a;
        DVector3 p = DVector3.Cross(dir, e2);
        double det = DVector3.Dot(e1, p);
        if (System.Math.Abs(det) < 1e-10) return false;
        double inv = 1.0 / det;
        DVector3 tv = origin - a;
        double u = DVector3.Dot(tv, p) * inv;
        if (u < -1e-6 || u > 1 + 1e-6) return false;
        DVector3 q = DVector3.Cross(tv, e1);
        double v = DVector3.Dot(dir, q) * inv;
        if (v < -1e-6 || u + v > 1 + 1e-6) return false;
        t = DVector3.Dot(e2, q) * inv;
        return t > 1e-5;
    }

    /// <summary>Draws the brush ring as a world-space circle facing the camera through the hit point.</summary>
    private void DrawSculptRing(Camera cam, Vector2 min, Vector2 size, float aspect, Vector3 centerWorld)
    {
        var dl = ImGui.GetWindowDrawList();
        cam.Update();
        float radius = MathF.Max(1f, _state.SculptRadius);
        Vector3 right = cam.Right, up = cam.Up;
        Matrix4x4 viewProj = cam.GetView() * cam.GetProjection(aspect);
        uint color = HexCol(_theme.Warning.X, _theme.Warning.Y, _theme.Warning.Z, 0.95f);
        const int segments = 48;
        bool hasPrev = false;
        Vector2 prev = default;
        for (int i = 0; i <= segments; i++)
        {
            float angle = MathF.Tau * i / segments;
            Vector3 point = centerWorld + (right * MathF.Cos(angle) + up * MathF.Sin(angle)) * radius;
            if (!TrySculptProject(viewProj, point, min, size, out Vector2 screen)) { hasPrev = false; continue; }
            if (hasPrev) dl.AddLine(prev, screen, color, 1.5f);
            prev = screen;
            hasPrev = true;
        }
        if (TrySculptProject(viewProj, centerWorld, min, size, out Vector2 centerScreen))
            dl.AddCircleFilled(centerScreen, 2.5f, color);
    }

    private static bool TrySculptProject(Matrix4x4 viewProj, Vector3 world, Vector2 min, Vector2 size, out Vector2 screen)
    {
        Vector4 clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
        if (clip.W <= 1e-5f) { screen = default; return false; }
        float x = clip.X / clip.W, y = clip.Y / clip.W;
        screen = min + new Vector2((x * 0.5f + 0.5f) * size.X, (1f - (y * 0.5f + 0.5f)) * size.Y);
        return true;
    }
}
