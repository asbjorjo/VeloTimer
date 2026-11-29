using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Displays.Assets;
using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class AssetInspectorTests
{
    public static TheoryData<string, byte[], string, int, int> Images => new()
    {
        { "png", TestImages.Png(640, 200), DisplayContentTypes.Png, 640, 200 },
        { "jpeg", TestImages.Jpeg(1920, 1080), DisplayContentTypes.Jpeg, 1920, 1080 },
        { "progressive jpeg", TestImages.Jpeg(300, 90, progressive: true), DisplayContentTypes.Jpeg, 300, 90 },
        { "webp lossy", TestImages.WebPLossy(400, 100), DisplayContentTypes.WebP, 400, 100 },
        { "webp lossless", TestImages.WebPLossless(16383, 2), DisplayContentTypes.WebP, 16383, 2 },
        { "webp extended", TestImages.WebPExtended(5000, 3000), DisplayContentTypes.WebP, 5000, 3000 },
        { "svg", TestImages.Svg(), DisplayContentTypes.Svg, 120, 40 },
    };

    [Theory]
    [MemberData(nameof(Images))]
    public void DetectsTypeAndSizeFromContent(string _, byte[] bytes, string type, int width, int height)
    {
        var asset = AssetInspector.Inspect(bytes);
        Assert.Equal((type, width, height), (asset.ContentType, asset.Width, asset.Height));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(asset.Bytes)), asset.Sha256);
    }

    [Fact]
    public void RasterBytesAreStoredUnchanged()
    {
        var png = TestImages.Png(1, 1);
        Assert.Equal(png, AssetInspector.Inspect(png).Bytes);
    }

    [Theory]
    [InlineData("GIF89a\u0001\u0000\u0001\u0000", AssetRejections.UnsupportedType)]
    [InlineData("%PDF-1.7", AssetRejections.UnsupportedType)]
    [InlineData("just text", AssetRejections.UnsupportedType)]
    [InlineData("<html><script>alert(1)</script></html>", AssetRejections.NotSvg)]
    [InlineData("<svg", AssetRejections.Malformed)]
    public void RefusesUnsupportedContent(string content, string code)
    {
        var e = Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(Encoding.Latin1.GetBytes(content)));
        Assert.Equal(code, e.Code);
    }

    [Fact]
    public void RefusesTruncatedHeaders()
    {
        Assert.Equal(AssetRejections.Malformed, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(TestImages.Png(1, 1)[..16])).Code);
        Assert.Equal(AssetRejections.Malformed, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect([0xFF, 0xD8, 0xFF, 0xD9])).Code);
        Assert.Equal(AssetRejections.Malformed, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(TestImages.WebPLossy(1, 1)[..20])).Code);
    }

    [Fact]
    public void RefusesEmptyOversizedAndZeroSizedImages()
    {
        Assert.Equal(AssetRejections.Empty, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect([])).Code);
        var large = new byte[DisplayLimits.MaximumAssetBytes + 1];
        TestImages.Png(1, 1).CopyTo(large, 0);
        Assert.Equal(AssetRejections.TooLarge, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(large)).Code);
        var atLimit = new byte[DisplayLimits.MaximumAssetBytes];
        TestImages.Png(1, 1).CopyTo(atLimit, 0);
        Assert.Equal(DisplayContentTypes.Png, AssetInspector.Inspect(atLimit).ContentType);
        Assert.Equal(AssetRejections.InvalidSize, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(TestImages.Png(0, 10))).Code);
        Assert.Equal(AssetRejections.InvalidSize, Assert.Throws<AssetRejectedException>(() => AssetInspector.Inspect(TestImages.Png(20000, 10))).Code);
    }

    [Fact]
    public void SvgDisguisedWithARasterNameIsStillSanitized()
    {
        var asset = AssetInspector.Inspect(TestImages.Svg("<script>alert(1)</script>"));
        Assert.Equal(DisplayContentTypes.Svg, asset.ContentType);
        Assert.DoesNotContain("script", Encoding.UTF8.GetString(asset.Bytes));
        Assert.Contains("<script>", asset.Removed);
    }
}
