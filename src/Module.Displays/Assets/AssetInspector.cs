using System.Buffers.Binary;
using System.Security.Cryptography;
using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Assets;

/// <summary>Why an upload was refused; the code is returned as the validation error for <c>data</c>.</summary>
public sealed class AssetRejectedException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public static class AssetRejections
{
    public const string Empty = "empty";
    public const string TooLarge = "too_large";
    public const string UnsupportedType = "unsupported_type";
    public const string Malformed = "malformed";
    public const string NotSvg = "not_svg";
    public const string NoSize = "no_size";
    public const string InvalidSize = "invalid_size";
}

/// <summary>The stored form of an upload: detected type, pixel (or viewBox) size and the bytes to keep.</summary>
public sealed record InspectedAsset(string ContentType, int Width, int Height, byte[] Bytes, string Sha256, IReadOnlyList<string> Removed);

/// <summary>
/// Detects PNG, JPEG, WebP and SVG from content (magic bytes or the XML root), never from a declared type, reads the
/// size from the image header (SVG: viewBox, else width and height) and sanitizes SVG.
/// </summary>
public static class AssetInspector
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static InspectedAsset Inspect(byte[] content)
    {
        if (content.Length == 0) throw new AssetRejectedException(AssetRejections.Empty);
        if (content.Length > DisplayLimits.MaximumAssetBytes) throw new AssetRejectedException(AssetRejections.TooLarge);

        string type;
        int width, height;
        var bytes = content;
        IReadOnlyList<string> removed = [];
        if (content.AsSpan().StartsWith(PngSignature))
        {
            type = DisplayContentTypes.Png;
            (width, height) = Png(content);
        }
        else if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            type = DisplayContentTypes.Jpeg;
            (width, height) = Jpeg(content);
        }
        else if (content.Length >= 12 && content.AsSpan(0, 4).SequenceEqual("RIFF"u8) && content.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            type = DisplayContentTypes.WebP;
            (width, height) = WebP(content);
        }
        else if (SvgSanitizer.LooksLikeXml(content))
        {
            type = DisplayContentTypes.Svg;
            var svg = SvgSanitizer.Sanitize(content);
            (width, height, bytes, removed) = (svg.Width, svg.Height, svg.Bytes, svg.Removed);
            if (bytes.Length > DisplayLimits.MaximumAssetBytes) throw new AssetRejectedException(AssetRejections.TooLarge);
        }
        else
        {
            throw new AssetRejectedException(AssetRejections.UnsupportedType);
        }

        if (width < 1 || height < 1 || width > DisplayLimits.MaximumAssetDimension || height > DisplayLimits.MaximumAssetDimension)
            throw new AssetRejectedException(AssetRejections.InvalidSize);
        return new(type, width, height, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), removed);
    }

    private static (int, int) Png(byte[] b)
    {
        if (b.Length < 24 || !b.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw new AssetRejectedException(AssetRejections.Malformed);
        return (Dimension(BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16))), Dimension(BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20))));
    }

    private static (int, int) Jpeg(byte[] b)
    {
        var i = 2;
        while (i < b.Length)
        {
            if (b[i] != 0xFF) throw new AssetRejectedException(AssetRejections.Malformed);
            while (i < b.Length && b[i] == 0xFF) i++;
            if (i >= b.Length) break;
            var marker = b[i++];
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue;
            if (marker is 0xD9 or 0xDA) break;
            if (i + 2 > b.Length) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i));
            if (length < 2 || i + length > b.Length) break;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (length < 7) break;
                var height = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 3));
                var width = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 5));
                return (width, height);
            }
            i += length;
        }
        throw new AssetRejectedException(AssetRejections.Malformed);
    }

    private static (int, int) WebP(byte[] b)
    {
        if (b.Length < 30) throw new AssetRejectedException(AssetRejections.Malformed);
        var chunk = b.AsSpan(12, 4);
        if (chunk.SequenceEqual("VP8 "u8))
        {
            if (b[23] != 0x9D || b[24] != 0x01 || b[25] != 0x2A) throw new AssetRejectedException(AssetRejections.Malformed);
            return (BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(26)) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(28)) & 0x3FFF);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            if (b[20] != 0x2F) throw new AssetRejectedException(AssetRejections.Malformed);
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(21));
            return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk.SequenceEqual("VP8X"u8))
            return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
        throw new AssetRejectedException(AssetRejections.Malformed);
    }

    private static int Dimension(uint value) => value > int.MaxValue ? int.MaxValue : (int)value;
}
