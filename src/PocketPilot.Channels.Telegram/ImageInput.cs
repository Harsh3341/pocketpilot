using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// An image waiting to be downloaded from Telegram.
/// </summary>
public sealed record ImageSource(string FileId, string FileName, string MediaType, long? DeclaredSize);

/// <summary>
/// Resolves, downloads and cleans up image attachments from Telegram messages.
/// </summary>
public static class ImageInput
{
    /// <summary>
    /// Maximum accepted attachment size for metadata checks and downloads, set to 10 MiB.
    /// </summary>
    public const long MaxImageBytes = 10 * 1024 * 1024;
    /// <summary>
    /// Default prompt used when an image arrives without a caption.
    /// </summary>
    public const string DefaultPrompt = "Look at this image.";

    private static readonly Dictionary<string, string> SupportedMime =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = ".jpg",
            ["image/jpg"] = ".jpg",
            ["image/png"] = ".png",
            ["image/gif"] = ".gif",
            ["image/webp"] = ".webp",
        };
    /// <summary>
    /// Selects the largest photo variant or validates an image document by MIME type and declared size.
    /// Returns null source and null error when the message contains no image.
    /// Unsupported or oversized attachments return a user-facing error without downloading.
    /// </summary>
    /// <returns>The file metadata, a validation error, or two nulls when no image is present.</returns>
    public static (ImageSource? Source, string? Error) Describe(TelegramMessage message)
    {
        TelegramPhotoSize? photo = PickLargestPhoto(message.Photo);
        if (photo is not null)
        {
            if (photo.FileSize is > MaxImageBytes)
                return (null, $"That photo is larger than {MaxImageBytes / (1024 * 1024)} MB. Send a smaller one.");
            return (new ImageSource(photo.FileId, "photo.jpg", "image/jpeg", photo.FileSize), null);
        }

        TelegramDocument? document = message.Document;
        if (document is null) return (null, null);

        string mime = (document.MimeType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (!SupportedMime.ContainsKey(mime))
            return (null, "Only image attachments are supported (JPEG, PNG, GIF, WebP).");

        if (document.FileSize is > MaxImageBytes)
            return (null, $"That file is larger than {MaxImageBytes / (1024 * 1024)} MB. Send a smaller one.");

        string name = string.IsNullOrWhiteSpace(document.FileName)
            ? "image" + SupportedMime[mime]
            : Path.GetFileName(document.FileName);
        return (new ImageSource(document.FileId, name, mime, document.FileSize), null);
    }
    /// <summary>
    /// Downloads a previously described image into the local attachments directory.
    /// Checks Telegram's reported size and applies the streaming limit during transfer.
    /// Deletes the uniquely named partial file if transfer or validation fails.
    /// </summary>
    public static async Task<AttachmentDto> DownloadAsync(
        TelegramClient telegram, ImageSource source, string dataDir, CancellationToken ct = default)
    {
        string directory = Path.Combine(dataDir, "attachments");
        Directory.CreateDirectory(directory);

        TelegramFile file = await telegram.GetFileAsync(source.FileId, ct);
        string extension = SupportedMime[source.MediaType];
        if (file.FileSize > MaxImageBytes)
            throw new TelegramException($"Image is larger than {MaxImageBytes / (1024 * 1024)} MB.");

        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
        try
        {
            await using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                await telegram.DownloadFileAsync(file.FilePath, stream, MaxImageBytes, ct);
            }
            long size = new FileInfo(path).Length;
            if (size == 0) throw new TelegramException("The downloaded image was empty.");
            return new AttachmentDto(path, source.MediaType, source.FileName, size);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private static TelegramPhotoSize? PickLargestPhoto(IReadOnlyList<TelegramPhotoSize>? sizes)
    {
        if (sizes is null || sizes.Count == 0) return null;
        TelegramPhotoSize best = sizes[0];
        foreach (TelegramPhotoSize size in sizes)
        {
            if ((long)size.Width * size.Height > (long)best.Width * best.Height ||
                (size.Width == best.Width && size.Height == best.Height &&
                 (size.FileSize ?? 0) > (best.FileSize ?? 0)))
                best = size;
        }
        return best;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Debug($"delete attachment: {ex.Message}"); }
    }
}
