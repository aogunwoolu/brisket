using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Brisket;

/// <summary>
/// Encrypts what the Store build keeps on this PC: the history database, copied pictures and local pinboards.
/// The key is random, and Windows protects it for your account (DPAPI). Files are AES-256-GCM. Reading also takes
/// plain files, which is what pinboards in OneDrive are, so your other PCs can open them.
/// Other builds keep plain files, as they always have.
/// </summary>
public static class Vault
{
    private static readonly byte[] Magic = "BRKT1"u8.ToArray();
    private const int NonceSize = 12, TagSize = 16;
    private static readonly Lazy<byte[]> Key = new(LoadKey);

    public static bool On => StorePackage.IsStoreBuild;

    /// <summary>The database password, or null when this build doesn't encrypt.</summary>
    public static string? DatabasePassword => On ? Convert.ToHexString(Key.Value) : null;

    private static byte[] LoadKey()
    {
        var path = Path.Combine(ClipStore.Folder, "key.bin");
        try
        {
            if (File.Exists(path)) return ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            // Windows can't unlock it any more (a reset password, or files from another PC). Start again with a new key.
        }
        var key = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(ClipStore.Folder);
        File.WriteAllBytes(path, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        return key;
    }

    public static void Write(string path, byte[] data, bool plain = false)
    {
        if (!On || plain) { File.WriteAllBytes(path, data); return; }
        var file = new byte[Magic.Length + NonceSize + TagSize + data.Length];
        Magic.CopyTo(file, 0);
        var nonce = file.AsSpan(Magic.Length, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key.Value, TagSize);
        aes.Encrypt(nonce, data, file.AsSpan(Magic.Length + NonceSize + TagSize), file.AsSpan(Magic.Length + NonceSize, TagSize));
        File.WriteAllBytes(path, file);
    }

    public static byte[] Read(string path)
    {
        var file = File.ReadAllBytes(path);
        if (!IsEncrypted(file)) return file;
        var data = new byte[file.Length - Magic.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Key.Value, TagSize);
        aes.Decrypt(file.AsSpan(Magic.Length, NonceSize), file.AsSpan(Magic.Length + NonceSize + TagSize), file.AsSpan(Magic.Length + NonceSize, TagSize), data);
        return data;
    }

    /// <summary>Reads a text file, with or without a byte order mark.</summary>
    public static string ReadText(string path)
    {
        using var reader = new StreamReader(new MemoryStream(Read(path)), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool IsEncrypted(byte[] file) =>
        file.Length >= Magic.Length + NonceSize + TagSize && file.AsSpan(0, Magic.Length).SequenceEqual(Magic);

    // Other apps can't read an encrypted picture, so dragging, pasting or editing one hands them a plain temporary copy.

    private static string ExportFolder => Path.Combine(StorePackage.TempFolder, "Out");

    /// <summary>A path another app can open: the file itself if it's plain, otherwise a temporary copy.</summary>
    public static string Export(string path)
    {
        if (!On) return path;
        var copy = Path.Combine(ExportFolder, Path.GetFileName(path));
        if (File.Exists(copy)) { File.SetLastWriteTimeUtc(copy, DateTime.UtcNow); return copy; }
        if (!IsEncrypted(File.ReadAllBytes(path))) return path;
        Directory.CreateDirectory(ExportFolder);
        File.WriteAllBytes(copy, Read(path));
        return copy;
    }

    /// <summary>Deletes temporary copies older than <paramref name="age"/>.</summary>
    public static void CleanExports(TimeSpan age)
    {
        if (!On || !Directory.Exists(ExportFolder)) return;
        foreach (var f in Directory.EnumerateFiles(ExportFolder))
            try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) >= age) File.Delete(f); } catch { } // still open somewhere
    }
}
