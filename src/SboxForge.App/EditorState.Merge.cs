using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Project;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

public sealed partial class EditorState
{
    /// <summary>Appends a copy of another document into the open map as one undoable edit.</summary>
    public MergeResult AppendDocument(MapDocument source, Vector3 offset, string? namePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new MergeResult();
        Edit("Append map", () => { result = MapMerge.MergeInto(Document, source, new MergeOptions { Offset = offset, NamePrefix = namePrefix }); });
        Info($"Appended '{source.Name}'{(offset != Vector3.Zero ? $" at offset {offset}" : "")}: {result.ObjectsAdded} object(s), {result.EntitiesAdded} entity(ies)" +
             (result.LayersAdded > 0 ? $", {result.LayersAdded} new layer(s)" : "") +
             (result.RenamedObjects > 0 ? $", {result.RenamedObjects} renamed" : "") + ".");
        return result;
    }

    /// <summary>Returns the editor VFS, creating it from the enabled content mounts when it does not exist yet.</summary>
    public VirtualFileSystem EnsureVfs()
    {
        if (Vfs == null)
        {
            var errors = new List<string>();
            Vfs = EditorServices.CreateVfs(EffectiveMounts(), PakfileBytes, errors);
            foreach (string e in errors.Take(6)) Warn(e);
        }
        return Vfs;
    }

    /// <summary>
    /// Mounts the pakfile of an appended BSP map into the editor VFS so its textures and materials resolve in the viewport.
    /// The pakfile lives only in the VFS layer list; a VFS rebuild (mount changes) drops it until the map is appended again.
    /// </summary>
    public bool AdoptPakfile(byte[]? zipBytes, string name)
    {
        if (zipBytes == null || zipBytes.Length == 0) return false;
        var vfs = EnsureVfs();
        try
        {
            vfs.AddPakfile(zipBytes, name, 1000);
            return true;
        }
        catch (Exception ex)
        {
            Warn("Appended map pakfile could not be mounted: " + ex.Message);
            return false;
        }
    }
}
