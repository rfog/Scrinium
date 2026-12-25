using System.Security.Cryptography;

namespace Scrinium.Ocr;

internal static class FileHash
{
    /// <summary>SHA-256 of the file, in upper case hexadecimal.</summary>
    public static string Of(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream));
    }
}
