using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SboxForge.Core.Math;

namespace SboxForge.Source1.Bsp;

/// <summary>Parses the static prop game lump ('sprp', id 0x73707270) versions 4 through 11.</summary>
public static class StaticPropParser
{
    // Source builds the lump id with a big-endian fourcc macro: MAKEID('s','p','r','p') = 0x73707270.
    // The bytes in a real BSP file therefore read "prps" (gm_construct.bsp, Test.bsp and EvoCity all use this).
    public const int SprpFourCC = 0x73707270;
    /// <summary>Byte-swapped id written by a few third-party packers; still accepted when reading the game lump.</summary>
    public const int LegacySprpFourCC = 0x70727073;

    public static BspStaticPropLump Parse(byte[] data, ushort version)
    {
        if (data.Length < 8) throw new BspParseException("Static prop lump is truncated.");
        var lump = new BspStaticPropLump { Version = version };
        int pos = 0;
        int numStrings = I32(data, ref pos);
        if (numStrings < 0 || numStrings > 100000) throw new BspParseException($"Invalid static prop dictionary size {numStrings}.");
        for (int i = 0; i < numStrings; i++)
        {
            if (pos + 128 > data.Length) throw new BspParseException("Static prop model dictionary is truncated.");
            string name = CString(data.AsSpan(pos, 128));
            pos += 128;
            lump.ModelNames.Add(name.Replace('\\', '/').Trim().ToLowerInvariant());
        }
        int numLeaves = I32(data, ref pos);
        if (numLeaves < 0) throw new BspParseException("Invalid static prop leaf count.");
        for (int i = 0; i < numLeaves; i++)
        {
            if (pos + 2 > data.Length) throw new BspParseException("Static prop leaf list is truncated.");
            lump.Leaves.Add(U16(data, pos));
            pos += 2;
        }
        if (version == 12)
        {
            pos += 8; // unknown fields present in version 12 (not required, but keeps parsing safe)
        }
        if (pos + 4 > data.Length) throw new BspParseException("Static prop array count is missing.");
        int propCount = I32(data, ref pos);
        if (propCount < 0) throw new BspParseException("Invalid static prop count.");
        if (propCount == 0) return lump;
        int propSize = (data.Length - pos) / propCount;
        if (propSize < 56) throw new BspParseException($"Static prop entry size {propSize} is too small (version {version}).");
        for (int i = 0; i < propCount; i++)
        {
            int start = pos + i * propSize;
            if (start + propSize > data.Length) break;
            lump.Props.Add(ParseProp(data, start, propSize, version));
        }
        return lump;
    }

    private static BspStaticProp ParseProp(byte[] d, int b, int size, ushort version)
    {
        var p = new BspStaticProp { RawSize = size };
        p.Origin = new Vector3(F32(d, b), F32(d, b + 4), F32(d, b + 8));
        p.Angles = new SourceAngles(F32(d, b + 12), F32(d, b + 16), F32(d, b + 20));
        p.PropType = U16(d, b + 24);
        p.FirstLeaf = U16(d, b + 26);
        p.LeafCount = U16(d, b + 28);
        p.Solid = d[b + 30];
        p.Flags = d[b + 31];
        p.Skin = I32(d, b + 32);
        p.FadeMinDist = F32(d, b + 36);
        p.FadeMaxDist = F32(d, b + 40);
        p.LightingOrigin = new Vector3(F32(d, b + 44), F32(d, b + 48), F32(d, b + 52));
        p.ForcedFadeScale = version >= 5 && size >= 60 ? F32(d, b + 56) : 1f;

        void ReadDiffuse(int off)
        {
            if (off + 4 > size) return;
            p.DiffuseModulation = new Vector4(d[b + off] / 255f, d[b + off + 1] / 255f, d[b + off + 2] / 255f, d[b + off + 3] / 255f);
        }

        switch (version)
        {
            case 4:
                break;
            case 5:
                break;
            case 6:
                if (size >= 64)
                {
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                }
                break;
            case 7:
                if (size >= 72)
                {
                    // TF2's version 7 uses the Source 2013 version 10 layout.
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                    p.Flags = U32(d, b + 64);
                }
                else if (size >= 68)
                {
                    // Left 4 Dead era version 7 / Source 2013 v6 + per-instance color.
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                    ReadDiffuse(64);
                }
                else if (size >= 64)
                {
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                }
                break;
            case 8:
                if (size >= 64)
                {
                    p.MinDXLevel = d[b + 60]; // min CPU level
                    p.MaxDXLevel = d[b + 61]; // max CPU level (stored for completeness)
                    ReadDiffuse(64);
                }
                break;
            case 9:
                if (size >= 68) ReadDiffuse(64);
                if (size >= 72) p.DisableX360 = U32(d, b + 68) != 0;
                break;
            case 10:
                if (size >= 76)
                {
                    // CS:GO style: v9 fields followed by a 4-byte unknown/unused field.
                    if (size >= 68) ReadDiffuse(64);
                    if (size >= 72) p.DisableX360 = U32(d, b + 68) != 0;
                }
                else if (size >= 72)
                {
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                    p.Flags = U32(d, b + 64);
                    // lightmap resolution at 68..71
                }
                break;
            case 11:
                if (size >= 76)
                {
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                    p.Flags = U32(d, b + 64);
                    // lightmap resolution 68..71
                    ReadDiffuse(72);
                    if (size >= 80)
                    {
                        uint raw = U32(d, b + 76);
                        float asFloat = BitConverter.Int32BitsToSingle(unchecked((int)raw));
                        // CS:GO stores a uniform scale here; Source 2013 stores flagsEx (small integers/bit masks).
                        bool looksLikeScale = raw > 0x01000000u && float.IsFinite(asFloat) && asFloat > 1e-4f && asFloat < 1e4f;
                        if (looksLikeScale)
                        {
                            p.UniformScale = asFloat;
                            p.HasUniformScaleField = true;
                        }
                        else
                        {
                            p.FlagsEx = raw;
                            p.UniformScale = 1f;
                        }
                    }
                }
                else if (size >= 72)
                {
                    p.MinDXLevel = U16(d, b + 60);
                    p.MaxDXLevel = U16(d, b + 62);
                    p.Flags = U32(d, b + 64);
                }
                break;
        }
        if (p.UniformScale <= 0 || !float.IsFinite(p.UniformScale)) p.UniformScale = 1f;
        if (p.DiffuseModulation == default) p.DiffuseModulation = Vector4.One;
        return p;
    }

    private static string CString(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0) end = bytes.Length;
        return Encoding.UTF8.GetString(bytes[..end]);
    }

    private static ushort U16(byte[] d, int o) => o + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o, 2)) : (ushort)0;
    private static uint U32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4)) : 0u;
    private static float F32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4))) : 0f;
    private static int I32(byte[] d, ref int pos)
    {
        if (pos + 4 > d.Length) { pos = d.Length; return 0; }
        int v = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(pos, 4));
        pos += 4;
        return v;
    }
    private static int I32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4)) : 0;
}
