namespace Enkidu.Contracts;

/// <summary>Which images a message may carry, and how a file is recognized as one.</summary>
public static class ImageRules
{
    public const string Png = "image/png";

    public const string Jpeg = "image/jpeg";

    public const string Gif = "image/gif";

    public const string Webp = "image/webp";

    /// <summary>The most images one message may carry.</summary>
    public const int MostPerMessage = 8;

    /// <summary>The most bytes one image may take.</summary>
    public const int MostBytes = 5 * 1024 * 1024;

    public static readonly IReadOnlyList<string> MediaTypes = [Png, Jpeg, Gif, Webp];

    /// <summary>
    /// The media type a file's first bytes say it has, or null when it is none of <see cref="MediaTypes"/>. The bytes are
    /// believed over any name or declared type.
    /// </summary>
    public static string? MediaTypeOf(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Png;
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Jpeg;
        }

        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
        {
            return Gif;
        }

        // RIFF, a four byte size, then WEBP.
        return data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8) ? Webp : null;
    }

    /// <summary>The file extension for a media type, without the dot.</summary>
    public static string ExtensionOf(string mediaType) => mediaType switch
    {
        Png => "png",
        Jpeg => "jpg",
        Gif => "gif",
        Webp => "webp",
        _ => throw new ArgumentException($"{mediaType} is not an image type that is accepted.", nameof(mediaType)),
    };
}

/// <summary>An image sent with a message.</summary>
/// <param name="MediaType">One of <see cref="ImageRules.MediaTypes"/>; it must agree with the file's own bytes.</param>
/// <param name="Data">The whole file, as base64.</param>
public sealed record ImageInput(string MediaType, string Data);

/// <summary>An image kept with a message. <see cref="ApiV1.Image"/> serves its bytes.</summary>
public sealed record StoredImage(Guid Id, string MediaType, int Bytes);
