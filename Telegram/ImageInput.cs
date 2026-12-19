namespace PocketPilot.Telegram;

/// <summary>An image waiting to be downloaded from Telegram.</summary>
public sealed record ImageSource(string FileId, string FileName, string MediaType, long? DeclaredSize);

/// <summary>A downloaded image stored on disk for one turn.</summary>
public sealed record ImageAttachment(string Path, string MediaType, string FileName, long Size)
{
    /// <summary>Human-readable size like "1.2 MB".</summary>
    public string SizeLabel => ImageInput.FormatSize(Size);
}

/// <summary>Resolves, downloads and cleans up image attachments from Telegram messages.</summary>
public static class ImageInput
{
    /// <summary>Largest image accepted from Telegram.</summary>
    public const long MaxImageBytes = 10 * 1024 * 1024;

    /// <summary>Prompt used when an image arrives without a caption.</summary>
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
    /// Finds an image in a message. Returns a source, an error to show the user,
    /// or neither when the message has no image attachment.
    /// </summary>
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

    /// <summary>Downloads the image into the data directory and returns its local path.</summary>
    public static async Task<ImageAttachment> DownloadAsync(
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
            return new ImageAttachment(path, source.MediaType, source.FileName, size);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>Deletes a downloaded image after its turn finishes.</summary>
    public static void Cleanup(ImageAttachment? attachment)
    {
        if (attachment is not null) TryDelete(attachment.Path);
    }

    /// <summary>Formats a byte count for messages and activity lines.</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    /// <summary>Picks the highest-resolution photo size in a message.</summary>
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
