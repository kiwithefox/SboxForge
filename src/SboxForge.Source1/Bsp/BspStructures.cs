using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Source1.Bsp;

public static class BspLumpIndex
{
    public const int Entities = 0;
    public const int Planes = 1;
    public const int TexData = 2;
    public const int Vertexes = 3;
    public const int Nodes = 5;
    public const int TexInfo = 6;
    public const int Faces = 7;
    public const int Leafs = 10;
    public const int Edges = 12;
    public const int SurfEdges = 13;
    public const int Models = 14;
    public const int LeafBrushes = 17;
    public const int Brushes = 18;
    public const int BrushSides = 19;
    public const int DispInfo = 26;
    public const int DispVerts = 33;
    public const int GameLump = 35;
    public const int Pakfile = 40;
    public const int TexDataStringData = 43;
    public const int TexDataStringTable = 44;
    public const int DispTris = 48;
    public const int FacesHdr = 58;
    public const int LumpCount = 64;
}

public static class BspContents
{
    public const int Solid = 0x1;
    public const int Window = 0x2;
    public const int Aux = 0x4;
    public const int Grate = 0x8;
    public const int Slime = 0x10;
    public const int Water = 0x20;
    public const int Mist = 0x40;
    public const int Opaque = 0x80;
    public const int BlockLos = 0x400;
    public const int AreaPortal = 0x8000;
    public const int PlayerClip = 0x10000;
    public const int MonsterClip = 0x20000;
    public const int Origin = 0x1000000;
    public const int Monster = 0x2000000;
    public const int Debris = 0x4000000;
    public const int Detail = 0x8000000;
    public const int Translucent = 0x10000000;
    public const int Ladder = 0x20000000;
    public const int Hitbox = 0x40000000;
    public const int Trigger = 0x40000001;
    public const int NoDraw = unchecked((int)0x80000000);
    public const int ClipMasks = PlayerClip | MonsterClip | NoDraw;
}

public static class BspSurfaceFlags
{
    public const int LightmapShift = 0x1;
    public const int Sky2D = 0x2;
    public const int Sky = 0x4;
    public const int Warp = 0x8;
    public const int Trans = 0x10;
    public const int NoPortal = 0x20;
    public const int NoDecals = 0x40;
    public const int NoDraw = 0x80;
    public const int Hint = 0x100;
    public const int Skip = 0x200;
    public const int NoLight = 0x400;
    public const int BumpLight = 0x800;
    public const int NoShadows = 0x1000;
    public const int NoDecals2 = 0x2000;
    public const int NoChop = 0x4000;
    public const int Hitbox = 0x4000;
    public const int Trigger = 0x40000000;
    public const int SkyBox = Sky2D | Sky | NoDraw;
}

public readonly record struct BspLumpRaw(int FileOffset, int FileLength, int Version, int FourCC, bool IsCompressed)
{
    public bool IsEmpty => FileLength == 0;
}

public readonly record struct BspPlane(DVector3 Normal, double Dist, int Type)
{
    public double SignedDistance(DVector3 p) => DVector3.Dot(Normal, p) - Dist;
}

public sealed class BspTexData
{
    public Vector3 Reflectivity { get; set; }
    public int NameStringTableId { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int ViewWidth { get; set; }
    public int ViewHeight { get; set; }
    public string MaterialName { get; set; } = "";
}

public sealed class BspTexInfo
{
    public float[] S { get; set; } = new float[4];
    public float[] T { get; set; } = new float[4];
    public float[] LightS { get; set; } = new float[4];
    public float[] LightT { get; set; } = new float[4];
    public int Flags { get; set; }
    public int TexDataIndex { get; set; }
}

public sealed class BspFace
{
    public int PlaneNum { get; set; }
    public int Side { get; set; }
    public int OnNode { get; set; }
    public int FirstEdge { get; set; }
    public int NumEdges { get; set; }
    public int TexInfo { get; set; }
    public int DispInfo { get; set; } = -1;
    public int SurfaceFogVolumeId { get; set; }
    public byte[] Styles { get; set; } = new byte[4];
    public int LightOfs { get; set; }
    public float Area { get; set; }
    public int[] LightmapMins { get; set; } = new int[2];
    public int[] LightmapSize { get; set; } = new int[2];
    public int OrigFace { get; set; }
    public int NumPrims { get; set; }
    public int FirstPrimId { get; set; }
    public uint SmoothingGroups { get; set; }
}

public sealed class BspNode
{
    public int PlaneNum { get; set; }
    public int[] Children { get; set; } = new int[2];
    public short[] Mins { get; set; } = new short[3];
    public short[] Maxs { get; set; } = new short[3];
    public int FirstFace { get; set; }
    public int NumFaces { get; set; }
    public short Area { get; set; }
}

public sealed class BspLeaf
{
    public int Contents { get; set; }
    public short Cluster { get; set; }
    public ushort AreaFlags { get; set; }
    public short[] Mins { get; set; } = new short[3];
    public short[] Maxs { get; set; } = new short[3];
    public int FirstLeafFace { get; set; }
    public int NumLeafFaces { get; set; }
    public int FirstLeafBrush { get; set; }
    public int NumLeafBrushes { get; set; }
    public short LeafWaterDataId { get; set; }
    public int Area => AreaFlags & 0x1FF;
    public int Flags => (AreaFlags >> 9) & 0x7F;
}

public sealed class BspModel
{
    public Vector3 Mins { get; set; }
    public Vector3 Maxs { get; set; }
    public Vector3 Origin { get; set; }
    public int HeadNode { get; set; }
    public int FirstFace { get; set; }
    public int NumFaces { get; set; }
}

public readonly record struct BspBrush(int FirstSide, int NumSides, int Contents);

public readonly record struct BspBrushSide(int PlaneNum, int TexInfo, int DispInfo, bool Bevel, bool Thin);

public sealed class BspDispInfo
{
    public DVector3 StartPosition { get; set; }
    public int DispVertStart { get; set; }
    public int DispTriStart { get; set; }
    public int Power { get; set; }
    public int MinTess { get; set; }
    public float SmoothingAngle { get; set; }
    public int Contents { get; set; }
    public int MapFace { get; set; }
    public int LightmapAlphaStart { get; set; }
    public int LightmapSamplePositionStart { get; set; }
    public int GridSize => (1 << System.Math.Clamp(Power, 2, 4)) + 1;
}

public readonly record struct BspDispVert(Vector3 Vec, float Dist, float Alpha);

public sealed class BspGameLump
{
    public int Id { get; set; }
    public string FourCC { get; set; } = "";
    public ushort Flags { get; set; }
    public ushort Version { get; set; }
    public int FileOffset { get; set; }
    public int FileLength { get; set; }
}

public sealed class BspStaticPropLump
{
    public ushort Version { get; set; }
    public List<string> ModelNames { get; set; } = new();
    public List<ushort> Leaves { get; set; } = new();
    public List<BspStaticProp> Props { get; set; } = new();
}

public sealed class BspStaticProp
{
    public Vector3 Origin { get; set; }
    public SourceAngles Angles { get; set; }
    public int PropType { get; set; }
    public int FirstLeaf { get; set; }
    public int LeafCount { get; set; }
    public int Solid { get; set; }
    public uint Flags { get; set; }
    public int Skin { get; set; }
    public float FadeMinDist { get; set; }
    public float FadeMaxDist { get; set; }
    public Vector3 LightingOrigin { get; set; }
    public float ForcedFadeScale { get; set; } = 1f;
    public int MinDXLevel { get; set; }
    public int MaxDXLevel { get; set; }
    public Vector4 DiffuseModulation { get; set; } = Vector4.One;
    public bool DisableX360 { get; set; }
    public uint FlagsEx { get; set; }
    public float UniformScale { get; set; } = 1f;
    public bool HasUniformScaleField { get; set; }
    public int RawSize { get; set; }
}

public readonly record struct BspConnection(string Output, string Target, string Input, string Parameters, float Delay, int TimesToFire);

public sealed class BspEntity
{
    public string ClassName { get; set; } = "";
    public List<KeyValuePair<string, string>> KeyValues { get; set; } = new();
    public List<BspConnection> Connections { get; set; } = new();
    public string? Get(string key)
    {
        string? v = null;
        foreach (var kv in KeyValues)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) v = kv.Value;
        return v;
    }
}

public sealed class BspParseException : Exception
{
    public BspParseException(string message) : base(message) { }
}
