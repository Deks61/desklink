namespace DeskLink.Core;

public sealed record SharedFileInfo(string Name, long Size, DateTimeOffset LastModifiedUtc);

public sealed class FileShareService
{
    private const int CopyBufferSize = 80 * 1024;
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    private readonly Func<string> _getRootDir;

    public FileShareService(Func<string> getRootDir)
    {
        _getRootDir = getRootDir;
    }

    public string EnsureDirectoryExists()
    {
        string root = Path.GetFullPath(_getRootDir());
        Directory.CreateDirectory(root);
        return root;
    }

    public string ResolveSafePath(string? relativeName)
    {
        if (string.IsNullOrWhiteSpace(relativeName))
            throw new ArgumentException("Имя файла пустое.", nameof(relativeName));

        string trimmed = relativeName.Trim();
        if (trimmed is "." or ".."
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains(':')
            || trimmed.Contains('/')
            || trimmed.Contains('\\')
            || trimmed.IndexOfAny(InvalidChars) >= 0)
        {
            throw new UnauthorizedAccessException("Недопустимое имя файла.");
        }

        string fileName = Path.GetFileName(trimmed);
        if (!string.Equals(fileName, trimmed, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Недопустимый путь к файлу.");

        string root = EnsureDirectoryExists();
        string fullPath = Path.GetFullPath(Path.Combine(root, fileName));
        string rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Выход за пределы папки обмена запрещён.");

        return fullPath;
    }

    public IReadOnlyList<SharedFileInfo> ListFiles()
    {
        string root = EnsureDirectoryExists();
        var dir = new DirectoryInfo(root);
        return dir.EnumerateFiles()
            .Where(f => !f.Name.EndsWith(".part.tmp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new SharedFileInfo(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)))
            .ToArray();
    }

    public async Task<SharedFileInfo> SaveFileAsync(string? originalFileName, Stream content, CancellationToken ct)
    {
        string root = EnsureDirectoryExists();
        string safeName = SanitizeFileName(originalFileName);
        string targetPath = GetUniquePath(root, safeName);
        string tempPath = targetPath + ".part.tmp";

        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
            {
                await content.CopyToAsync(fs, CopyBufferSize, ct);
            }

            File.Move(tempPath, targetPath, overwrite: false);
            var info = new FileInfo(targetPath);
            return new SharedFileInfo(info.Name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best effort cleanup.
            }
            throw;
        }
    }

    public FileStream OpenRead(string fileName)
    {
        string fullPath = ResolveSafePath(fileName);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Файл не найден.", fileName);

        return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
    }

    public bool DeleteFile(string fileName)
    {
        string fullPath = ResolveSafePath(fileName);
        if (!File.Exists(fullPath))
            return false;

        File.Delete(fullPath);
        return true;
    }

    public static string SanitizeFileName(string? originalFileName)
    {
        string name = originalFileName ?? string.Empty;
        // Strip both Windows and POSIX directory segments.
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0)
            name = name[(slash + 1)..];

        name = name.Trim();
        if (name.Length == 0 || name is "." or "..")
            return $"file_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin";

        char[] chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(InvalidChars, chars[i]) >= 0 || chars[i] == ':')
                chars[i] = '_';
        }

        string cleaned = new string(chars).Trim().TrimEnd('.');
        if (cleaned.Length == 0 || cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", "_");

        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = $"file_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin";

        if (cleaned.Length > 180)
        {
            string ext = Path.GetExtension(cleaned);
            string stem = Path.GetFileNameWithoutExtension(cleaned);
            int maxStem = Math.Max(1, 180 - ext.Length);
            cleaned = stem[..Math.Min(stem.Length, maxStem)] + ext;
        }

        return cleaned;
    }

    private static string GetUniquePath(string root, string fileName)
    {
        string candidate = Path.Combine(root, fileName);
        if (!File.Exists(candidate))
            return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);

        for (int i = 1; i < 10000; i++)
        {
            string next = Path.Combine(root, $"{stem} ({i}){ext}");
            if (!File.Exists(next))
                return next;
        }

        return Path.Combine(root, $"{stem}_{Guid.NewGuid():N}{ext}");
    }
}
