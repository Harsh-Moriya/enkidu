using System.Text;
using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Enkidu.Core.Tests;

/// <summary>PDF files as <c>read_file</c> returns them.</summary>
public sealed class PdfTextTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-pdf-").FullName;

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_pdf_is_read_as_text_page_by_page()
    {
        var result = await ReadAsync(Pdf("Apples are red", "Pears are green"));

        Assert.False(result.Failed, result.Output);
        Assert.StartsWith("--- Page 1 ---\n", result.Output);
        var second = result.Output.IndexOf("--- Page 2 ---\n", StringComparison.Ordinal);
        Assert.True(second > 0, result.Output);
        Assert.Contains("Apples are red", result.Output[..second]);
        Assert.Contains("Pears are green", result.Output[second..]);
    }

    [Fact]
    public async Task A_range_of_lines_of_a_pdf_can_be_read()
    {
        var result = await ReadAsync(Pdf("Apples are red", "Pears are green"), new { path = "a.pdf", offset = 2, limit = 1 });

        Assert.Matches(@"^\(Lines 2 to 2 of \d+\.\)\nApples are red", result.Output);
    }

    [Fact]
    public async Task A_pdf_without_text_says_why()
    {
        var result = await ReadAsync(Pdf(""));

        Assert.Equal(new ToolResult($"{File("a.pdf")} is a PDF with no text in it, such as a scan, which cannot be read.", Failed: true), result);
    }

    [Fact]
    public async Task A_damaged_pdf_is_refused()
    {
        var result = await ReadAsync([.. "%PDF-1.7\n"u8, 0, 1, 2, 3, 4, 5]);

        Assert.Equal(new ToolResult($"{File("a.pdf")} could not be read as a PDF.", Failed: true), result);
    }

    [Fact]
    public async Task A_pdf_that_needs_a_password_is_refused()
    {
        var result = await ReadAsync(Locked());

        Assert.Equal(new ToolResult($"{File("a.pdf")} is a PDF that needs a password.", Failed: true), result);
    }

    // A file sent over Telegram can be 20 MB, and a PDF of that size is mostly pictures and fonts.
    [Fact]
    public async Task A_pdf_may_be_larger_than_a_text_file_up_to_20_MB()
    {
        var read = await ReadAsync(Padded(11));
        var refused = await ReadAsync(Padded(21));

        Assert.False(read.Failed, read.Output);
        Assert.Contains("Apples are red", read.Output);
        Assert.Equal(new ToolResult($"{File("a.pdf")} is larger than 20 MB, too large to read.", Failed: true), refused);
    }

    [Fact]
    public void A_pdf_that_unpacks_to_too_much_text_is_refused()
    {
        var refused = Assert.Throws<ToolException>(
            () => PdfText.Read(Pdf("Apples are red", "Pears are green"), "a.pdf", 20, TestContext.Current.CancellationToken));

        Assert.EndsWith("of text, too much to read.", refused.Message);
    }

    private string File(string name) => Path.Combine(_folder, name);

    private async Task<ToolResult> ReadAsync(byte[] content, object? arguments = null)
    {
        await System.IO.File.WriteAllBytesAsync(File("a.pdf"), content, TestContext.Current.CancellationToken);
        var registry = new ToolRegistry(
            [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths.ToolOutputDirectory, _home.Paths.ConfigDirectory, _home.Paths.SkillsDirectoryOf)],
            new Secrets(_home.Paths, _ => null),
            _home.Paths.ToolOutputDirectory);
        return await registry.RunAsync(
            new ToolCall("1", "read_file", JsonSerializer.Serialize(arguments ?? new { path = "a.pdf" })),
            new ToolContext(_folder),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            TestContext.Current.CancellationToken);
    }

    // A page for each line of words; an empty one leaves its page blank.
    private static byte[] Pdf(params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var words in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (words.Length > 0)
            {
                page.AddText(words, 12, new PdfPoint(25, 700), font);
            }
        }

        return builder.Build();
    }

    // Written by hand, as the library does not write protected files: the check values match no password that is tried.
    private static byte[] Locked()
    {
        var key = new string('A', 32);
        return ByHand(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [] /Count 0 >>",
                $"<< /Filter /Standard /V 1 /R 2 /P -4 /O ({key}) /U ({key}) >>",
            ],
            $"/Encrypt 3 0 R /ID [<{new string('1', 32)}> <{new string('1', 32)}>]");
    }

    // One page of words, and an object nothing uses that makes the file as large as asked.
    private static byte[] Padded(int megabytes)
    {
        const string words = "BT /F1 12 Tf 25 700 Td (Apples are red) Tj ET";
        var padding = new string('x', megabytes * 1024 * 1024);
        return ByHand(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                $"<< /Length {words.Length} >>\nstream\n{words}\nendstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                $"<< /Length {padding.Length} >>\nstream\n{padding}\nendstream",
            ],
            "");
    }

    private static byte[] ByHand(string[] objects, string trailer)
    {
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var number = 0; number < objects.Length; number++)
        {
            offsets.Add(text.Length);
            text.Append($"{number + 1} 0 obj\n{objects[number]}\nendobj\n");
        }

        var table = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            text.Append($"{offset:D10} 00000 n \n");
        }

        text.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R {trailer} >>\n");
        text.Append($"startxref\n{table}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}
