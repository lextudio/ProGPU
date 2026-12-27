using System.Security.Cryptography;

namespace ProGPU.Backend;

/// <summary>
/// Compiled shaders kept in a folder of the user, so that only the first start of a program waits for the shader
/// compiler. Every failure of the file system counts as a miss: a program without the right to write there only
/// compiles its shaders at each start, as without a cache.
/// </summary>
/// <remarks>
/// One file per shader, named by the hash of everything the result depends on. Programs that draw with the same shaders
/// share the files. A file is written under another name and then moved, so that a second process never reads half a file.
/// </remarks>
internal sealed class ShaderDiskCache
{
    /// <summary><c>off</c> turns the cache off, an absolute path replaces its folder.</summary>
    public const string EnvironmentVariable = "PROGPU_SHADER_CACHE";

    internal const long DefaultSizeLimit = 64L * 1024 * 1024;
    private const int MaximumEntrySize = 16 * 1024 * 1024;
    private const string EntryExtension = ".shader";
    private static ReadOnlySpan<byte> Magic => "PGSHADR1"u8;
    private static int HeaderSize => Magic.Length + SHA256.HashSizeInBytes;

    private readonly string _directory;
    private readonly long _sizeLimit;
    private int _trimmed;

    internal ShaderDiskCache(string directory, long sizeLimit = DefaultSizeLimit)
    {
        _directory = directory;
        _sizeLimit = sizeLimit;
    }

    /// <summary>The cache of the current user, or null when it is turned off or the user has no such folder.</summary>
    internal static ShaderDiskCache? CreateDefault() => Create(
        Environment.GetEnvironmentVariable(EnvironmentVariable),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static ShaderDiskCache? Create(string? setting, string localApplicationData)
    {
        setting = setting?.Trim();
        if (string.IsNullOrEmpty(setting))
        {
            return Path.IsPathFullyQualified(localApplicationData)
                ? new ShaderDiskCache(Path.Combine(localApplicationData, "ProGPU", "ShaderCache"))
                : null;
        }
        return Path.IsPathFullyQualified(setting) ? new ShaderDiskCache(setting) : null;
    }

    /// <summary>The stored result for the hash of a shader, or null. A damaged file is a miss and is written again.</summary>
    internal byte[]? TryLoad(ReadOnlySpan<byte> key)
    {
        try
        {
            string path = GetPath(key);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length <= HeaderSize || file.Length > MaximumEntrySize)
                return null;
            byte[] content = File.ReadAllBytes(path);
            if (content.Length <= HeaderSize || !content.AsSpan().StartsWith(Magic))
                return null;
            ReadOnlySpan<byte> value = content.AsSpan(HeaderSize);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            HashEntry(key, value, hash);
            if (!hash.SequenceEqual(content.AsSpan(Magic.Length, hash.Length)))
                return null;
            KeepRecent(file);
            return value.ToArray();
        }
        catch (Exception failure) when (IsExpected(failure))
        {
            return null;
        }
    }

    internal void Store(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty || value.Length > MaximumEntrySize - HeaderSize)
            return;
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(_directory);
            if (Interlocked.Exchange(ref _trimmed, 1) == 0)
                Trim();
            string path = GetPath(key);
            byte[] content = new byte[HeaderSize + value.Length];
            Magic.CopyTo(content);
            HashEntry(key, value, content.AsSpan(Magic.Length, SHA256.HashSizeInBytes));
            value.CopyTo(content.AsSpan(HeaderSize));
            temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception failure) when (IsExpected(failure))
        {
            TryDelete(temporary);
        }
    }

    /// <summary>
    /// Deletes the entries that were not used for the longest time once the folder is over its limit, and what a
    /// process left behind that ended while it wrote. Only files this class names are touched.
    /// </summary>
    private void Trim()
    {
        var directory = new DirectoryInfo(_directory);
        foreach (FileInfo file in directory.EnumerateFiles("*.tmp"))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _) &&
                file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                TryDelete(file.FullName);
        }

        FileInfo[] entries = directory.EnumerateFiles("*" + EntryExtension)
            .OrderByDescending(static file => file.LastWriteTimeUtc).ToArray();
        if (entries.Sum(static file => file.Length) <= _sizeLimit)
            return;
        long kept = 0;
        foreach (FileInfo file in entries)
        {
            kept += file.Length;
            if (kept > _sizeLimit / 2)
                TryDelete(file.FullName);
        }
    }

    // The time of the last use decides what Trim deletes; a day is exact enough and saves a write at each start.
    private static void KeepRecent(FileInfo file)
    {
        try
        {
            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                file.LastWriteTimeUtc = DateTime.UtcNow;
        }
        catch (Exception failure) when (IsExpected(failure))
        {
        }
    }

    private string GetPath(ReadOnlySpan<byte> key) =>
        Path.Combine(_directory, Convert.ToHexStringLower(key) + EntryExtension);

    // Over the key too: a file under the name of another shader must not pass.
    private static void HashEntry(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value, Span<byte> destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(key);
        hash.AppendData(value);
        hash.GetHashAndReset(destination);
    }

    private static void TryDelete(string? path)
    {
        if (path == null)
            return;
        try
        {
            File.Delete(path);
        }
        catch (Exception failure) when (IsExpected(failure))
        {
        }
    }

    private static bool IsExpected(Exception failure) =>
        failure is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or NotSupportedException or ArgumentException;
}
