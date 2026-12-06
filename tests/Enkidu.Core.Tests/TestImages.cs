using Enkidu.Contracts;

namespace Enkidu.Core.Tests;

/// <summary>Files that start as each kind of image does. Nothing reads further than the first bytes.</summary>
internal static class TestImages
{
    public static byte[] Png { get; } = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    public static byte[] Jpeg { get; } = [0xFF, 0xD8, 0xFF, 0xE0, 5, 6, 7];

    public static byte[] Gif { get; } = [.. "GIF89a"u8, 1, 0, 1, 0];

    public static byte[] Webp { get; } = [.. "RIFF"u8, 4, 0, 0, 0, .. "WEBP"u8, 9, 9];

    public static ImageInput Input(byte[] file, string? mediaType = null) =>
        new(mediaType ?? ImageRules.MediaTypeOf(file) ?? "image/unknown", Convert.ToBase64String(file));
}
