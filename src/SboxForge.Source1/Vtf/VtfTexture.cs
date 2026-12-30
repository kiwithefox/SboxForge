using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SboxForge.Source1.Vtf;

public sealed class VtfFormatException : Exception
{
    public VtfFormatException(string message) : base(message) { }
}

/// <summary>Top-down 8-bit RGBA image with channel tools for Source to s&box conversion.</summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height)
    {
        Width = System.Math.Max(1, width);
        Height = System.Math.Max(1, height);
        Pixels = new byte[Width * Height * 4];
    }

    public RgbaImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public static RgbaImage Solid(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var img = new RgbaImage(width, height);
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            img.Pixels[i] = r; img.Pixels[i + 1] = g; img.Pixels[i + 2] = b; img.Pixels[i + 3] = a;
        }
        return img;
    }

    public (byte R, byte G, byte B, byte A) Get(int x, int y)
    {
        x = System.Math.Clamp(x, 0, Width - 1);
        y = System.Math.Clamp(y, 0, Height - 1);
        int i = (y * Width + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }

    public RgbaImage Clone()
    {
        var copy = new RgbaImage(Width, Height);
        Buffer.BlockCopy(Pixels, 0, copy.Pixels, 0, Pixels.Length);
        return copy;
    }

    /// <summary>DirectX normal maps use -Y green; flipping green converts to the OpenGL/s&amp;box convention.</summary>
    public RgbaImage FlipGreen()
    {
        var copy = Clone();
        for (int i = 0; i < copy.Pixels.Length; i += 4) copy.Pixels[i + 1] = (byte)(255 - copy.Pixels[i + 1]);
        return copy;
    }

    /// <summary>Builds a specular mask from the alpha channel of a normal map.</summary>
    public RgbaImage AlphaAsSpecularMask()
    {
        var mask = new RgbaImage(Width, Height);
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            byte a = Pixels[i + 3];
            mask.Pixels[i] = a; mask.Pixels[i + 1] = a; mask.Pixels[i + 2] = a; mask.Pixels[i + 3] = 255;
        }
        return mask;
    }

    /// <summary>Luminance mask used for $envmapmask textures.</summary>
    public RgbaImage LuminanceMask()
    {
        var mask = new RgbaImage(Width, Height);
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            byte l = (byte)System.Math.Clamp((int)System.Math.Round(0.299 * Pixels[i] + 0.587 * Pixels[i + 1] + 0.114 * Pixels[i + 2]), 0, 255);
            mask.Pixels[i] = l; mask.Pixels[i + 1] = l; mask.Pixels[i + 2] = l; mask.Pixels[i + 3] = 255;
        }
        return mask;
    }

    /// <summary>Converts a specular mask into a roughness map: R = 1 - specular.</summary>
    public RgbaImage RoughnessFromSpecular()
    {
        var rough = new RgbaImage(Width, Height);
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            byte spec = (byte)System.Math.Clamp((int)System.Math.Round(0.299 * Pixels[i] + 0.587 * Pixels[i + 1] + 0.114 * Pixels[i + 2]), 0, 255);
            byte r = (byte)(255 - spec);
            rough.Pixels[i] = r; rough.Pixels[i + 1] = r; rough.Pixels[i + 2] = r; rough.Pixels[i + 3] = 255;
        }
        return rough;
    }

    public RgbaImage Downscale(int maxSize)
    {
        if (Width <= maxSize && Height <= maxSize) return Clone();
        double scale = (double)maxSize / System.Math.Max(Width, Height);
        int w = System.Math.Max(1, (int)System.Math.Round(Width * scale));
        int h = System.Math.Max(1, (int)System.Math.Round(Height * scale));
        var result = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        {
            float sy = (y + 0.5f) * Height / h - 0.5f;
            int y0 = System.Math.Clamp((int)MathF.Floor(sy), 0, Height - 1), y1 = System.Math.Min(y0 + 1, Height - 1);
            float fy = System.Math.Clamp(sy - y0, 0, 1);
            for (int x = 0; x < w; x++)
            {
                float sx = (x + 0.5f) * Width / w - 0.5f;
                int x0 = System.Math.Clamp((int)MathF.Floor(sx), 0, Width - 1), x1 = System.Math.Min(x0 + 1, Width - 1);
                float fx = System.Math.Clamp(sx - x0, 0, 1);
                int o = (y * w + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    float p00 = Pixels[(y0 * Width + x0) * 4 + c];
                    float p10 = Pixels[(y0 * Width + x1) * 4 + c];
                    float p01 = Pixels[(y1 * Width + x0) * 4 + c];
                    float p11 = Pixels[(y1 * Width + x1) * 4 + c];
                    float v = (p00 * (1 - fx) + p10 * fx) * (1 - fy) + (p01 * (1 - fx) + p11 * fx) * fy;
                    result.Pixels[o + c] = (byte)System.Math.Clamp((int)System.Math.Round(v), 0, 255);
                }
            }
        }
        return result;
    }

    public byte[] ToPngBytes()
    {
        using var image = Image.LoadPixelData<Rgba32>(Pixels, Width, Height);
        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        return ms.ToArray();
    }

    public void SavePng(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var image = Image.LoadPixelData<Rgba32>(Pixels, Width, Height);
        image.SaveAsPng(path);
    }
}

/// <summary>VTF 7.0-7.5 decoder for uncompressed, DXT/BC and HDR half-float Source textures.</summary>
public sealed class VtfTexture
{
    public const uint EnvMapFlag = 0x4000;
    public int Major { get; private set; }
    public int Minor { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Depth { get; private set; } = 1;
    public uint Flags { get; private set; }
    public int FrameCount { get; private set; } = 1;
    public int FirstFrame { get; private set; }
    public int FaceCount { get; private set; } = 1;
    public int MipCount { get; private set; } = 1;
    public int HighResFormat { get; private set; }
    public int LowResFormat { get; private set; } = -1;
    public int LowResWidth { get; private set; }
    public int LowResHeight { get; private set; }
    public int HeaderSize { get; private set; }
    public float BumpScale { get; private set; }
    public float[] Reflectivity { get; private set; } = new float[3];
    public int ResourceCount { get; private set; }
    public string FormatName => FormatNameOf(HighResFormat);
    public string Version => $"{Major}.{Minor}";
    public bool IsCubemap => FaceCount >= 6;

    private byte[] _data = Array.Empty<byte>();
    private long[] _mipOffsets = Array.Empty<long>();
    private long[] _mipSizes = Array.Empty<long>();

    public static VtfTexture Parse(byte[] data)
    {
        if (data.Length < 64 || data[0] != 'V' || data[1] != 'T' || data[2] != 'F' || data[3] != 0)
            throw new VtfFormatException("Invalid VTF signature (expected 'VTF\\0').");
        var t = new VtfTexture { _data = data };
        t.Major = I32(data, 4);
        t.Minor = I32(data, 8);
        if (t.Major != 7 || t.Minor < 0 || t.Minor > 5) throw new VtfFormatException($"Unsupported VTF version {t.Major}.{t.Minor}. Supported versions are 7.0-7.5.");
        t.HeaderSize = (int)I32(data, 12);
        t.Width = U16(data, 16);
        t.Height = U16(data, 18);
        if (t.Width <= 0 || t.Height <= 0) throw new VtfFormatException("VTF has invalid dimensions.");
        t.Flags = U32(data, 20);
        t.FrameCount = System.Math.Max(1, (int)U16(data, 24));
        t.FirstFrame = U16(data, 26);
        t.Reflectivity = new[] { F32(data, 32), F32(data, 36), F32(data, 40) };
        t.BumpScale = F32(data, 48);
        t.HighResFormat = I32(data, 52);
        t.MipCount = System.Math.Max(1, (int)data[56]);
        t.LowResFormat = I32(data, 57);
        t.LowResWidth = data[61];
        t.LowResHeight = data[62];
        t.Depth = t.Minor >= 2 && data.Length >= 65 ? System.Math.Max(1, (int)U16(data, 63)) : 1;
        t.FaceCount = (t.Flags & EnvMapFlag) != 0 ? ((t.FirstFrame == 0xFFFF && t.Minor < 5) ? 7 : 6) : 1;
        if (t.HeaderSize < 64 || t.HeaderSize > data.Length)
        {
            // Some third-party tools write a smaller headerSize than the real header; treat it as 80.
            t.HeaderSize = System.Math.Min(data.Length, 80);
        }
        var resources = new Dictionary<(byte, byte, byte), (byte Flags, uint Value)>();
        if (t.Minor >= 3 && data.Length >= 80)
        {
            t.ResourceCount = (int)U32(data, 68);
            if (t.ResourceCount > 0 && t.ResourceCount <= 64)
            {
                for (int i = 0; i < t.ResourceCount; i++)
                {
                    int o = 80 + i * 8;
                    if (o + 8 > data.Length) break;
                    var key = (data[o], data[o + 1], data[o + 2]);
                    resources[key] = (data[o + 3], U32(data, o + 4));
                }
            }
        }
        // Low resolution thumbnail size for legacy header layout fallback.
        long lowResBytes = 0;
        if (t.LowResFormat >= 0 && t.LowResWidth > 0 && t.LowResHeight > 0 && IsSupportedFormat(t.LowResFormat))
            lowResBytes = ImageByteSize(t.LowResWidth, t.LowResHeight, t.LowResFormat);

        long highResOffset;
        if (t.Minor >= 3 && resources.TryGetValue((0x30, 0x00, 0x00), out var imgRes) && (imgRes.Flags & 0x02) == 0)
        {
            highResOffset = imgRes.Value;
        }
        else
        {
            long lowResOfs = -1;
            if (t.Minor >= 3 && resources.TryGetValue((0x01, 0x00, 0x00), out var lowRes) && (lowRes.Flags & 0x02) == 0)
            {
                lowResOfs = lowRes.Value;
                long endLow = lowResOfs + lowResBytes;
                if (endLow > t.HeaderSize && endLow <= data.Length) highResOffset = endLow;
                else highResOffset = lowResOfs > t.HeaderSize ? lowResOfs : t.HeaderSize + lowResBytes;
            }
            else highResOffset = t.HeaderSize + lowResBytes;
        }
        if (highResOffset < 0 || highResOffset > data.Length) highResOffset = t.HeaderSize;
        // Some resources store image data with a different ordering; clamp invalid offsets.
        int count = System.Math.Clamp(t.MipCount, 1, 16);
        t._mipOffsets = new long[count];
        t._mipSizes = new long[count];
        long offset = highResOffset;
        long total = 0;
        for (int m = 0; m < count; m++)
        {
            int shift = count - 1 - m;
            int mw = System.Math.Max(1, t.Width >> shift), mh = System.Math.Max(1, t.Height >> shift);
            long sz = ImageByteSize(mw, mh, t.HighResFormat);
            t._mipOffsets[m] = offset;
            t._mipSizes[m] = sz;
            long mipTotal = sz * t.FrameCount * t.FaceCount * t.Depth;
            offset += mipTotal;
            total += mipTotal;
        }
        if (highResOffset + total > data.Length)
        {
            // Be tolerant of slightly truncated last mip chains; decoding will bounds-check.
            if (highResOffset >= data.Length) throw new VtfFormatException("VTF high-resolution image data offset lies outside the file.");
        }
        t.MipCount = count;
        return t;
    }

    public static bool IsSupportedFormat(int format) => format switch
    {
        0 or 1 or 2 or 3 or 4 or 5 or 6 or 8 or 11 or 12 or 13 or 14 or 15 or 16 or 17 or 18 or 19 or 20 or 21 or 22 or 23 or 24 or 25 or 26 or 34 or 35 or 37 or 38 => true,
        _ => false,
    };

    public static string FormatNameOf(int format) => format switch
    {
        0 => "RGBA8888",
        1 => "ABGR8888",
        2 => "RGB888",
        3 => "BGR888",
        4 => "RGB565",
        5 => "I8",
        6 => "IA88",
        7 => "P8",
        8 => "A8",
        11 => "ARGB8888",
        12 => "BGRA8888",
        13 => "DXT1",
        14 => "DXT3",
        15 => "DXT5",
        16 => "BGRX8888",
        17 => "BGR565",
        18 => "BGRX5551",
        19 => "BGRA4444",
        20 => "DXT1_ONEBITALPHA",
        21 => "BGRA5551",
        22 => "UV88",
        23 => "UVWQ8888",
        26 => "UVLX8888",
        24 => "RGBA16161616F",
        25 => "RGBA16161616",
        34 or 37 => "ATI2N",
        35 or 38 => "ATI1N",
        _ => $"Unknown({format})",
    };

    public static int BytesPerPixel(int format) => format switch
    {
        0 or 1 or 11 or 12 or 16 or 23 or 24 or 25 or 26 => 4,
        2 or 3 => 3,
        4 or 6 or 17 or 18 or 19 or 21 or 22 => 2,
        5 or 8 => 1,
        13 or 20 or 35 or 38 => 8, // per 4x4 block
        14 or 15 or 34 or 37 => 16, // per 4x4 block
        _ => throw new VtfFormatException($"Unsupported VTF image format {format}."),
    };

    public static bool IsBlockCompressed(int format) => format is 13 or 14 or 15 or 20 or 34 or 35 or 37 or 38;

    public static long ImageByteSize(int width, int height, int format)
    {
        if (format < 0) return 0;
        if (IsBlockCompressed(format))
        {
            long bw = (width + 3) / 4, bh = (height + 3) / 4;
            int blockBytes = format is 13 or 20 or 35 or 38 ? 8 : 16;
            return bw * bh * blockBytes;
        }
        return (long)width * height * BytesPerPixel(format);
    }

    /// <summary>Decodes a face/frame/mip to RGBA8888. mipLevel 0 is the highest resolution mip.</summary>
    public RgbaImage DecodeFace(int face = 0, int frame = 0, int mipLevel = 0)
    {
        if (face < 0 || face >= FaceCount) throw new ArgumentOutOfRangeException(nameof(face), $"VTF has {FaceCount} faces.");
        if (frame < 0 || frame >= FrameCount) throw new ArgumentOutOfRangeException(nameof(frame), $"VTF has {FrameCount} frames.");
        if (mipLevel < 0 || mipLevel >= MipCount) throw new ArgumentOutOfRangeException(nameof(mipLevel), $"VTF has {MipCount} mips.");
        int level = MipCount - 1 - mipLevel;
        int shift = MipCount - 1 - level;
        int w = System.Math.Max(1, Width >> shift);
        int h = System.Math.Max(1, Height >> shift);
        long size = ImageByteSize(w, h, HighResFormat);
        long offset = _mipOffsets[level] + ((long)frame * FaceCount + face) * Depth * size;
        if (offset < 0 || offset + size > _data.Length)
        {
            // If the mip chain is truncated, fall back to reading as much as possible (zero filled).
            if (offset < 0 || offset >= _data.Length) throw new VtfFormatException($"VTF image data for face {face}, frame {frame} lies outside the file.");
        }
        var img = new RgbaImage(w, h);
        DecodeInto(img, HighResFormat, _data.AsSpan((int)offset, (int)System.Math.Min(size, _data.Length - offset)));
        return img;
    }

    public RgbaImage Decode() => DecodeFace(0, 0, 0);

    public byte[] DecodeToPngBytes(bool flipGreen = false)
    {
        var img = Decode();
        if (flipGreen) img = img.FlipGreen();
        return img.ToPngBytes();
    }

    private static void DecodeInto(RgbaImage img, int format, ReadOnlySpan<byte> src)
    {
        int w = img.Width, h = img.Height;
        byte[] dst = img.Pixels;
        if (IsBlockCompressed(format))
        {
            int blockBytes = format is 13 or 20 or 35 or 38 ? 8 : 16;
            int blocksX = (w + 3) / 4, blocksY = (h + 3) / 4;
            Span<byte> pixels = stackalloc byte[64]; // 4x4 RGBA
            for (int by = 0; by < blocksY; by++)
            for (int bx = 0; bx < blocksX; bx++)
            {
                int off = (by * blocksX + bx) * blockBytes;
                if (off + blockBytes > src.Length) continue;
                DecodeBlock(src.Slice(off, blockBytes), format, pixels);
                for (int y = 0; y < 4; y++)
                {
                    int py = by * 4 + y;
                    if (py >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x;
                        if (px >= w) break;
                        int si = (y * 4 + x) * 4;
                        int di = (py * w + px) * 4;
                        dst[di] = pixels[si]; dst[di + 1] = pixels[si + 1]; dst[di + 2] = pixels[si + 2]; dst[di + 3] = pixels[si + 3];
                    }
                }
            }
            return;
        }
        int bpp = BytesPerPixel(format);
        if (src.Length < (long)w * h * bpp) { /* decode available pixels, leave the rest zero */ }
        for (int i = 0, pixelCount = w * h; i < pixelCount; i++)
        {
            int s = i * bpp;
            if (s + bpp > src.Length) break;
            int d = i * 4;
            byte r = 0, g = 0, b = 0, a = 255;
            switch (format)
            {
                case 0: r = src[s]; g = src[s + 1]; b = src[s + 2]; a = src[s + 3]; break; // RGBA8888
                case 1: r = src[s + 3]; g = src[s + 2]; b = src[s + 1]; a = src[s]; break; // ABGR8888
                case 2: r = src[s]; g = src[s + 1]; b = src[s + 2]; break; // RGB888
                case 3: b = src[s]; g = src[s + 1]; r = src[s + 2]; break; // BGR888
                case 4: { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)); (r, g, b) = Rgb565(v); break; }
                case 5: r = g = b = src[s]; break; // I8
                case 6: r = g = b = src[s]; a = src[s + 1]; break; // IA88
                case 8: r = g = b = 255; a = src[s]; break; // A8
                case 11: a = src[s]; r = src[s + 1]; g = src[s + 2]; b = src[s + 3]; break; // ARGB8888
                case 12: b = src[s]; g = src[s + 1]; r = src[s + 2]; a = src[s + 3]; break; // BGRA8888
                case 16: b = src[s]; g = src[s + 1]; r = src[s + 2]; break; // BGRX8888
                case 17: { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)); int b5 = v & 31, g6 = (v >> 5) & 63, r5 = (v >> 11) & 31; b = Expand5(b5); g = Expand6(g6); r = Expand5(r5); break; }
                case 18: { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)); b = Expand5(v & 31); g = Expand5((v >> 5) & 31); r = Expand5((v >> 10) & 31); break; }
                case 19: { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)); b = Expand4(v & 0xF); g = Expand4((v >> 4) & 0xF); r = Expand4((v >> 8) & 0xF); a = Expand4((v >> 12) & 0xF); break; }
                case 21: { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)); b = Expand5(v & 31); g = Expand5((v >> 5) & 31); r = Expand5((v >> 10) & 31); a = (v & 0x8000) != 0 ? (byte)255 : (byte)0; break; }
                case 22:
                {
                    // UV88 (Du/Dv): U in R and V in G with 0.5 bias; derive Z so the result works as a normal map.
                    float x = src[s] / 127.5f - 1f;
                    float y = src[s + 1] / 127.5f - 1f;
                    float z = MathF.Sqrt(MathF.Max(0f, 1f - x * x - y * y));
                    r = src[s]; g = src[s + 1]; b = ToByte(z);
                    break;
                }
                case 23: a = src[s]; r = src[s + 1]; g = src[s + 2]; b = src[s + 3]; break; // UVWQ8888
                case 26: r = src[s]; g = src[s + 1]; b = src[s + 2]; a = src[s + 3]; break; // UVLX8888
                case 24:
                {
                    float rf = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)));
                    float gf = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 2, 2)));
                    float bf = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 4, 2)));
                    float af = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 6, 2)));
                    r = ToByte(rf); g = ToByte(gf); b = ToByte(bf); a = ToByte(af);
                    break;
                }
                case 25:
                {
                    r = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s, 2)) >> 8);
                    g = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 2, 2)) >> 8);
                    b = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 4, 2)) >> 8);
                    a = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(s + 6, 2)) >> 8);
                    break;
                }
            }
            dst[d] = r; dst[d + 1] = g; dst[d + 2] = b; dst[d + 3] = a;
        }
    }

    private static void DecodeBlock(ReadOnlySpan<byte> block, int format, Span<byte> outPixels)
    {
        switch (format)
        {
            case 13:
            case 20:
                DecodeDxt1Color(block, outPixels, format == 13, 0, 255);
                break;
            case 14:
            {
                ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(block);
                Span<byte> alphas = stackalloc byte[16];
                for (int i = 0; i < 16; i++) alphas[i] = (byte)(((alphaBits >> (4 * i)) & 0xF) * 17);
                DecodeDxtColorWithAlphas(block.Slice(8, 8), outPixels, alphas);
                break;
            }
            case 15:
            {
                Span<byte> alphas = stackalloc byte[16];
                DecodeBc4Block(block.Slice(0, 8), alphas);
                DecodeDxtColorWithAlphas(block.Slice(8, 8), outPixels, alphas);
                break;
            }
            case 35:
            case 38: // ATI1N / BC4
            {
                Span<byte> single = stackalloc byte[16];
                DecodeBc4Block(block.Slice(0, 8), single);
                for (int i = 0; i < 16; i++)
                {
                    outPixels[i * 4] = single[i]; outPixels[i * 4 + 1] = single[i]; outPixels[i * 4 + 2] = single[i]; outPixels[i * 4 + 3] = 255;
                }
                break;
            }
            case 34:
            case 37: // ATI2N / BC5
            {
                Span<byte> rx = stackalloc byte[16];
                Span<byte> gy = stackalloc byte[16];
                DecodeBc4Block(block.Slice(0, 8), rx);
                DecodeBc4Block(block.Slice(8, 8), gy);
                for (int i = 0; i < 16; i++)
                {
                    float nx = rx[i] / 127.5f - 1f;
                    float ny = gy[i] / 127.5f - 1f;
                    float nz = MathF.Sqrt(System.Math.Max(0f, 1f - nx * nx - ny * ny));
                    outPixels[i * 4] = rx[i];
                    outPixels[i * 4 + 1] = gy[i];
                    outPixels[i * 4 + 2] = ToByte(nz * 0.5f + 0.5f);
                    outPixels[i * 4 + 3] = 255;
                }
                break;
            }
        }
    }

    private static void DecodeDxt1Color(ReadOnlySpan<byte> block, Span<byte> outPixels, bool allowPunchThrough, int colorOffset, byte alpha)
    {
        if (!allowPunchThrough)
        {
            Span<byte> alphas = stackalloc byte[16];
            alphas.Fill(alpha);
            DecodeDxtColorWithAlphas(block.Slice(colorOffset, 8), outPixels, alphas);
            return;
        }
        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(block.Slice(colorOffset, 2));
        ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(block.Slice(colorOffset + 2, 2));
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(colorOffset + 4, 4));
        (byte r, byte g, byte b)[] pal = new (byte, byte, byte)[4];
        pal[0] = Rgb565(c0); pal[1] = Rgb565(c1);
        if (c0 > c1)
        {
            pal[2] = ((byte)((2 * pal[0].r + pal[1].r + 1) / 3), (byte)((2 * pal[0].g + pal[1].g + 1) / 3), (byte)((2 * pal[0].b + pal[1].b + 1) / 3));
            pal[3] = ((byte)((pal[0].r + 2 * pal[1].r + 1) / 3), (byte)((pal[0].g + 2 * pal[1].g + 1) / 3), (byte)((pal[0].b + 2 * pal[1].b + 1) / 3));
        }
        else
        {
            pal[2] = ((byte)((pal[0].r + pal[1].r) / 2), (byte)((pal[0].g + pal[1].g) / 2), (byte)((pal[0].b + pal[1].b) / 2));
            pal[3] = (0, 0, 0);
        }
        for (int i = 0; i < 16; i++)
        {
            int code = (int)((bits >> (2 * i)) & 3);
            bool transparent = code == 3 && c0 <= c1;
            outPixels[i * 4] = pal[code].r; outPixels[i * 4 + 1] = pal[code].g; outPixels[i * 4 + 2] = pal[code].b;
            outPixels[i * 4 + 3] = transparent ? (byte)0 : alpha;
        }
    }

    private static void DecodeDxtColorWithAlphas(ReadOnlySpan<byte> colorBlock, Span<byte> outPixels, ReadOnlySpan<byte> alphas)
    {
        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock.Slice(0, 2));
        ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock.Slice(2, 2));
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(colorBlock.Slice(4, 4));
        var p0 = Rgb565(c0);
        var p1 = Rgb565(c1);
        (byte r, byte g, byte b)[] pal =
        {
            p0, p1,
            ((byte)((2 * p0.r + p1.r + 1) / 3), (byte)((2 * p0.g + p1.g + 1) / 3), (byte)((2 * p0.b + p1.b + 1) / 3)),
            ((byte)((p0.r + 2 * p1.r + 1) / 3), (byte)((p0.g + 2 * p1.g + 1) / 3), (byte)((p0.b + 2 * p1.b + 1) / 3)),
        };
        for (int i = 0; i < 16; i++)
        {
            int code = (int)((bits >> (2 * i)) & 3);
            outPixels[i * 4] = pal[code].r; outPixels[i * 4 + 1] = pal[code].g; outPixels[i * 4 + 2] = pal[code].b;
            outPixels[i * 4 + 3] = alphas[i];
        }
    }

    private static void DecodeBc4Block(ReadOnlySpan<byte> block, Span<byte> output)
    {
        byte a0 = block[0], a1 = block[1];
        Span<byte> pal = stackalloc byte[8];
        pal[0] = a0; pal[1] = a1;
        if (a0 > a1)
        {
            for (int i = 1; i <= 6; i++) pal[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
        }
        else
        {
            for (int i = 1; i <= 4; i++) pal[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
            pal[6] = 0;
            pal[7] = 255;
        }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)block[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) output[i] = pal[(int)((bits >> (3 * i)) & 7)];
    }

    private static (byte r, byte g, byte b) Rgb565(ushort c) => (Expand5((c >> 11) & 31), Expand6((c >> 5) & 63), Expand5(c & 31));
    private static byte Expand4(int v) => (byte)((v << 4) | v);
    private static byte Expand5(int v) => (byte)((v << 3) | (v >> 2));
    private static byte Expand6(int v) => (byte)((v << 2) | (v >> 4));
    private static byte ToByte(float v) => (byte)System.Math.Clamp((int)System.Math.Round((float.IsFinite(v) ? v : 0f) * 255f), 0, 255);

    private static ushort U16(byte[] d, int o) => o + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o, 2)) : (ushort)0;
    private static uint U32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4)) : 0u;
    private static int I32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4)) : 0;
    private static float F32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4))) : 0f;
}
