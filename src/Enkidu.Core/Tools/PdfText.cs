using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Enkidu.Core.Tools;

/// <summary>The words of a PDF, for a model that is given text.</summary>
internal static class PdfText
{
    public static bool IsPdf(ReadOnlySpan<byte> content) => content.StartsWith("%PDF-"u8);

    /// <summary>The text of each page, under a line that says which page it is.</summary>
    /// <param name="content">The whole file.</param>
    /// <param name="file">What the model called it.</param>
    /// <param name="longest">The most text that is taken: a small file can unpack to far more than it holds.</param>
    /// <exception cref="ToolException">The file is damaged or locked, holds no text, or holds too much.</exception>
    public static string Read(byte[] content, string file, int longest, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var words = false;
        try
        {
            using var document = PdfDocument.Open(content);
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var said = ContentOrderTextExtractor.GetText(page).ReplaceLineEndings("\n").Trim();
                words |= said.Length > 0;
                text.Append($"--- Page {page.Number} ---\n{said}\n");
                if (text.Length > longest)
                {
                    throw new ToolException($"{file} holds more than {longest / (1024 * 1024)} MB of text, too much to read.");
                }
            }
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new ToolException($"{file} is a PDF that needs a password.");
        }
        catch (Exception exception) when (exception is not (ToolException or OperationCanceledException or OutOfMemoryException))
        {
            // The library has no one kind of failure for a file it cannot make sense of.
            throw new ToolException($"{file} could not be read as a PDF.");
        }

        return words
            ? text.ToString()
            : throw new ToolException($"{file} is a PDF with no text in it, such as a scan, which cannot be read.");
    }
}
