using System.Numerics;
using SboxForge.Core.Project;

namespace SboxForge.App;

public sealed partial class EditorState
{
    /// <summary>Saves the selected objects and the selected entity as a .sfprefab file.</summary>
    public bool SaveSelectionAsPrefab(string path, string name)
    {
        try
        {
            var prefab = PrefabFile.Capture(Document, Selection, SelectedEntityId, name);
            string written = PrefabFile.Save(prefab, path);
            Success($"Saved prefab '{prefab.Name}': {prefab.Objects.Count} object(s), {prefab.Entities.Count} entity(ies) -> {written}");
            return true;
        }
        catch (Exception ex)
        {
            Error("Save prefab failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Loads a .sfprefab file and adds its content to the map with the prefab pivot at <paramref name="position"/>.
    /// The new objects and entities are one undo step and become the selection. Returns the new object ids followed by
    /// the new entity ids.
    /// </summary>
    public IReadOnlyList<Guid> PlacePrefab(string path, Vector3 position, float yawDegrees = 0f)
    {
        PrefabDefinition prefab;
        try
        {
            prefab = PrefabFile.Load(path);
        }
        catch (Exception ex)
        {
            Error("Place prefab failed: " + ex.Message);
            return Array.Empty<Guid>();
        }

        var placedObjects = new List<Guid>();
        var placedEntities = new List<Guid>();
        Edit("Place prefab", () =>
        {
            var placement = PrefabFile.Instantiate(Document, prefab, position, yawDegrees);
            placedObjects = placement.ObjectIds;
            placedEntities = placement.EntityIds;
        }, meshChanged: true);

        if (placedObjects.Count == 0 && placedEntities.Count == 0)
        {
            Warn("The prefab contains nothing that could be placed.");
            return Array.Empty<Guid>();
        }

        Selection.Clear();
        Selection.AddRange(placedObjects);
        SelectedEntityId = placedObjects.Count == 0 ? placedEntities[0] : null;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
        SubMode = SubObjectMode.Object;
        Info($"Placed prefab '{prefab.Name}': {placedObjects.Count} object(s), {placedEntities.Count} entity(ies) at ({position.X:0.#}, {position.Y:0.#}, {position.Z:0.#}).");

        var all = new List<Guid>(placedObjects.Count + placedEntities.Count);
        all.AddRange(placedObjects);
        all.AddRange(placedEntities);
        return all;
    }
}
