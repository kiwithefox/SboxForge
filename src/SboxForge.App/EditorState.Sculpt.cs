using System.Numerics;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Undo;

namespace SboxForge.App;

/// <summary>Sculpt brush state and document operations (one undo step per brush stroke).</summary>
public sealed partial class EditorState
{
    public SculptMode SculptBrushMode { get; set; } = SculptMode.Raise;
    /// <summary>Brush radius in world units.</summary>
    public float SculptRadius { get; set; } = 96f;
    /// <summary>Brush strength: 0.05..3. Raise/Lower scale the displacement; Smooth/Flatten scale the blend per dab.</summary>
    public float SculptStrength { get; set; } = 0.5f;

    private DocumentSnapshot? _sculptBefore;
    private Guid _sculptObjectId;
    private bool _sculptChanged;

    /// <summary>True while a brush stroke is open (between <see cref="BeginSculpt"/> and <see cref="EndSculpt"/>).</summary>
    public bool IsSculpting => _sculptBefore != null;

    /// <summary>True when the single selected object can be sculpted: a mesh that is not empty and not locked.</summary>
    public bool CanSculpt
    {
        get
        {
            var o = SingleObject;
            return o != null && !o.Mesh.IsEmpty && !IsObjectLocked(o);
        }
    }

    /// <summary>Starts a brush stroke: clones the selected mesh and remembers the document for undo.</summary>
    public bool BeginSculpt()
    {
        if (_sculptBefore != null) return true;
        if (!CanSculpt) return false;
        var obj = SingleObject!;
        _sculptBefore = CaptureSnapshot();
        _sculptObjectId = obj.Id;
        _sculptChanged = false;
        // The snapshot keeps the original mesh object; edits happen on a clone, so undo restores the untouched shape.
        obj.Mesh = obj.Mesh.Clone();
        return true;
    }

    /// <summary>Applies one dab at a world-space point on the selected object. Returns the number of moved vertices.</summary>
    public int SculptAt(Vector3 worldHitPoint)
    {
        if (_sculptBefore == null) return 0;
        var obj = Document.FindObject(_sculptObjectId);
        if (obj == null || obj.Mesh.IsEmpty) return 0;

        var transform = obj.Transform;
        DVector3 localCenter = transform.InverseApply(DVector3.From(worldHitPoint));
        // Push along world up, expressed in the object's local space.
        Vector3 localUp = Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(transform.Rotation));
        if (localUp.LengthSquared() < 1e-12f) localUp = Vector3.UnitZ;
        DVector3 up = DVector3.From(Vector3.Normalize(localUp));

        float sx = MathF.Abs(transform.Scale.X), sy = MathF.Abs(transform.Scale.Y), sz = MathF.Abs(transform.Scale.Z);
        float averageScale = MathF.Max(1e-4f, (sx + sy + sz) / 3f);
        double localRadius = MathF.Max(0.01f, SculptRadius) / averageScale;

        double strength = System.Math.Clamp(SculptStrength, 0.05f, 3f);
        double amount = SculptBrushMode switch
        {
            // Peak displacement at the brush center, as a small fraction of the radius so a drag builds up smoothly.
            SculptMode.Raise or SculptMode.Lower => strength * localRadius * 0.04,
            // Blend factor per dab for relax-style modes.
            _ => System.Math.Clamp(strength * 0.25, 0.0, 1.0),
        };

        int moved = MeshSculpt.Apply(obj.Mesh, localCenter, up, localRadius, amount, SculptBrushMode);
        if (moved > 0)
        {
            _sculptChanged = true;
            Dirty = true;
            Touch(meshChanged: true);
        }
        return moved;
    }

    /// <summary>Closes the brush stroke and records one undo step when the mesh changed.</summary>
    public bool EndSculpt()
    {
        if (_sculptBefore == null) return false;
        var before = _sculptBefore;
        _sculptBefore = null;
        Guid id = _sculptObjectId;
        _sculptObjectId = Guid.Empty;
        if (!_sculptChanged)
        {
            // Nothing moved (for example a click with Smooth on a flat surface): put the untouched mesh back so
            // the document stays clean and no empty undo step is recorded.
            var obj = Document.FindObject(id);
            if (obj != null)
            {
                foreach (var o in before.Objects)
                    if (o.Id == id) { obj.Mesh = o.Mesh; break; }
            }
            return false;
        }
        _sculptChanged = false;
        var after = CaptureSnapshot();
        if (before.Fingerprint == after.Fingerprint) return false;
        string label = "Sculpt " + SculptBrushMode.ToString().ToLowerInvariant();
        Undo.Push(new SnapshotCommand<DocumentSnapshot>(label, before, after, s => ApplySnapshotState(s)));
        Dirty = true;
        return true;
    }
}
