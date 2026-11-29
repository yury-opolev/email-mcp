using System.ComponentModel;
using EmailMcp.Abstractions;
using ModelContextProtocol.Server;

namespace EmailMcp.Server.Tools;

[McpServerToolType]
public static class DownloadAttachmentTool
{
    [McpServerTool(Name = "download_attachment"), Description(
        "Saves attachments of an email to a local folder and returns the saved file paths. " +
        "Pass a filename to save just that attachment, or omit it to save all of them. " +
        "Files go to the user's Downloads folder unless outputDirectory is given. An existing file is " +
        "never overwritten: the new one gets a ' (1)', ' (2)' ... suffix. Use read_email first to see " +
        "which attachments a message has.")]
    public static async Task<string> DownloadAttachment(
        IAccountRegistry accounts,
        [Description("The email message ID, from list_emails, search_emails or read_email")] string messageId,
        [Description("Exact filename of the attachment to save, as read_email lists it. Omit to save every attachment.")] string? filename = null,
        [Description("Folder to save into. Defaults to the user's Downloads folder. Created if missing.")] string? outputDirectory = null,
        [Description(AccountParameter.Description)] string? account = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var provider = await accounts.GetProviderAsync(account, cancellationToken);
            var email = await provider.GetEmailAsync(messageId, cancellationToken);

            var chosen = email.Attachments
                .Where(a => filename is null || string.Equals(a.Filename, filename, StringComparison.Ordinal))
                .ToList();

            if (chosen.Count == 0)
            {
                var names = email.Attachments.Select(a => a.Filename).ToList();
                return ToolResponse.Error(filename is null
                    ? "This message has no attachments."
                    : $"No attachment named '{filename}'. Attachments on this message: " +
                      (names.Count == 0 ? "none." : string.Join(", ", names)));
            }

            var directory = ResolveDirectory(outputDirectory);
            Directory.CreateDirectory(directory);

            var saved = new List<object>();
            foreach (var attachment in chosen)
            {
                if (string.IsNullOrEmpty(attachment.AttachmentId))
                    return ToolResponse.Error($"Attachment '{attachment.Filename}' has no downloadable content.");

                var bytes = await provider.GetAttachmentAsync(messageId, attachment.AttachmentId, cancellationToken);
                var path = UniquePath(directory, SafeFileName(attachment.Filename));
                await File.WriteAllBytesAsync(path, bytes, cancellationToken);
                saved.Add(new { attachment.Filename, Path = path, Size = bytes.LongLength });
            }

            return ToolResponse.Json(new { Success = true, Saved = saved });
        }
        catch (AccountException ex)
        {
            return ToolResponse.Error(ex.Message);
        }
    }

    public static string ResolveDirectory(string? outputDirectory)
    {
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            var expanded = outputDirectory.StartsWith('~')
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), outputDirectory.TrimStart('~').TrimStart('/', '\\'))
                : outputDirectory;
            return Path.GetFullPath(expanded);
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>
    /// The filename comes from the sender, so it is reduced to a bare name: no directory parts
    /// (which could write outside the chosen folder) and no characters the file system rejects.
    /// </summary>
    public static string SafeFileName(string filename)
    {
        var name = filename.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];

        var invalid = Path.GetInvalidFileNameChars();
        name = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();

        return name is "" or "." or ".." ? "attachment" : name;
    }

    public static string UniquePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
            return path;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            path = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(path))
                return path;
        }
    }
}
