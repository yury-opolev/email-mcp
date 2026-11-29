using System.Text;
using System.Text.Json;
using EmailMcp.Abstractions;
using EmailMcp.Server.Tools;
using FluentAssertions;
using Moq;

namespace EmailMcp.Server.Tests;

public sealed class DownloadAttachmentToolTests : IDisposable
{
    private readonly Mock<IEmailProvider> providerMock = new();
    private readonly string directory = Path.Combine(Path.GetTempPath(), "email-mcp-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private void SetupMessage(params EmailAttachment[] attachments)
    {
        providerMock.Setup(p => p.GetEmailAsync("msg-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailMessage { Id = "msg-1", ThreadId = "thread-1", Attachments = attachments });
    }

    private static EmailAttachment Attachment(string name, string id) =>
        new() { Filename = name, MimeType = "application/octet-stream", Size = 3, AttachmentId = id };

    private Task<string> Run(string? filename = null) =>
        DownloadAttachmentTool.DownloadAttachment(TestRegistry.For(providerMock.Object), "msg-1", filename, directory);

    [Fact]
    public async Task SavesOnlyTheNamedAttachment()
    {
        SetupMessage(Attachment("a.txt", "id-a"), Attachment("b.txt", "id-b"));
        providerMock.Setup(p => p.GetAttachmentAsync("msg-1", "id-b", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("bbb"));

        var doc = JsonDocument.Parse(await Run("b.txt"));

        doc.RootElement.GetProperty("Success").GetBoolean().Should().BeTrue();
        File.ReadAllText(Path.Combine(directory, "b.txt")).Should().Be("bbb");
        File.Exists(Path.Combine(directory, "a.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task SavesEveryAttachmentWhenNoFilenameGiven()
    {
        SetupMessage(Attachment("a.txt", "id-a"), Attachment("b.txt", "id-b"));
        providerMock.Setup(p => p.GetAttachmentAsync("msg-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("xyz"));

        var doc = JsonDocument.Parse(await Run());

        doc.RootElement.GetProperty("Saved").GetArrayLength().Should().Be(2);
        Directory.GetFiles(directory).Should().HaveCount(2);
    }

    [Fact]
    public async Task NeverOverwritesAnExistingFile()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "a.txt"), "old");
        SetupMessage(Attachment("a.txt", "id-a"));
        providerMock.Setup(p => p.GetAttachmentAsync("msg-1", "id-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("new"));

        await Run("a.txt");

        File.ReadAllText(Path.Combine(directory, "a.txt")).Should().Be("old");
        File.ReadAllText(Path.Combine(directory, "a (1).txt")).Should().Be("new");
    }

    [Fact]
    public async Task UnknownFilenameListsTheAvailableOnes()
    {
        SetupMessage(Attachment("a.txt", "id-a"));

        var doc = JsonDocument.Parse(await Run("missing.txt"));

        doc.RootElement.GetProperty("Success").GetBoolean().Should().BeFalse();
        doc.RootElement.GetProperty("Error").GetString().Should().Contain("a.txt");
    }

    [Theory]
    [InlineData("../../evil.sh", "evil.sh")]
    [InlineData("..\\..\\evil.bat", "evil.bat")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData("..", "attachment")]
    [InlineData("", "attachment")]
    public void SafeFileNameStripsDirectories(string input, string expected)
    {
        DownloadAttachmentTool.SafeFileName(input).Should().Be(expected);
    }
}
