namespace Enkidu.Core.Models;

/// <summary>Something that answers a message a piece at a time.</summary>
public interface IChatModel
{
    /// <summary>Yields the reply's text as it is produced. Cancellation must end it with <see cref="OperationCanceledException"/>.</summary>
    IAsyncEnumerable<string> ReplyAsync(string message, CancellationToken cancellationToken);
}
