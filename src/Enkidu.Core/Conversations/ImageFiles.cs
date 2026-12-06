using Enkidu.Contracts;

namespace Enkidu.Core.Conversations;

/// <summary>The files of the images sent with messages: one folder per conversation, one file per image.</summary>
/// <param name="directory">The folder that holds the conversations' folders.</param>
public sealed class ImageFiles(string directory)
{
    /// <summary>Writes an image the caller has already checked, and says what it is called.</summary>
    public StoredImage Save(Guid conversationId, string mediaType, byte[] data)
    {
        var image = new StoredImage(Guid.CreateVersion7(), mediaType, data.Length);
        Directory.CreateDirectory(FolderOf(conversationId));
        File.WriteAllBytes(PathOf(conversationId, image), data);
        return image;
    }

    public byte[] Read(Guid conversationId, StoredImage image) => File.ReadAllBytes(PathOf(conversationId, image));

    /// <summary>Opens the image for reading; null when its file is gone.</summary>
    public FileStream? Open(Guid conversationId, StoredImage image)
    {
        try
        {
            return new FileStream(PathOf(conversationId, image), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Removes some images of a conversation, as when the message they were written for was not stored.</summary>
    public void Remove(Guid conversationId, IEnumerable<StoredImage> images)
    {
        foreach (var image in images)
        {
            Quietly(() => File.Delete(PathOf(conversationId, image)));
        }
    }

    /// <summary>Removes every image of a conversation.</summary>
    public void RemoveAll(Guid conversationId) => Quietly(() => Directory.Delete(FolderOf(conversationId), recursive: true));

    private string FolderOf(Guid conversationId) => Path.Combine(directory, conversationId.ToString());

    private string PathOf(Guid conversationId, StoredImage image) =>
        Path.Combine(FolderOf(conversationId), $"{image.Id}.{ImageRules.ExtensionOf(image.MediaType)}");

    // The conversation or message is gone either way. A file that cannot be removed is only left behind.
    private static void Quietly(Action remove)
    {
        try
        {
            remove();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
