namespace Cubby.Shop;

/// <summary>
/// Pictures and 3D models that staff upload for products. The first bytes decide what a file is, never its name or
/// the type the browser claims, so only WebP, PNG, JPEG and binary glTF are kept.
/// </summary>
public sealed class Uploads(Settings settings)
{
    public const int MostBytes = 8 * 1024 * 1024;

    public sealed record Saved(string Path);

    public async Task<Saved> Save(User? user, Stream body, CancellationToken cancel)
    {
        ShopService.RequireAdmin(user);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancel)) > 0)
        {
            if (buffer.Length + read > MostBytes) throw new ShopException(413, "That file is too big. Pictures and models can be at most 8 MB.");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        var extension = Kind(bytes) ?? throw new ShopException(400, "Upload a WebP, PNG or JPEG picture, or a .glb model.");
        var name = $"{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()}.{extension}";
        Directory.CreateDirectory(settings.UploadsDir);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(settings.UploadsDir, name), bytes, cancel);
        return new Saved($"/uploads/{name}");
    }

    /// <summary>The file's kind from its first bytes, or null.</summary>
    public static string? Kind(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8)) return "webp";
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "jpg";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("glTF"u8) && bytes[4] == 2 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0) return "glb";
        return null;
    }
}
