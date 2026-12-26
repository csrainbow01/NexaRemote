namespace NexaRemote.App;

internal sealed record FileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsDrive,
    long Size,
    DateTime Modified,
    string Type);

internal static class FileListing
{
    public const string RootPath = "";
    public const int PageSize = 48;

    public static string DisplayPath(string path) =>
        IsRoot(path) ? "This PC" : path;

    public static bool IsRoot(string? path) =>
        string.IsNullOrWhiteSpace(path);

    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || string.Equals(path.Trim(), "This PC", StringComparison.OrdinalIgnoreCase))
        {
            return RootPath;
        }

        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string? Parent(string? path)
    {
        var normalized = Normalize(path);
        if (IsRoot(normalized))
        {
            return null;
        }

        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            return RootPath;
        }

        var parent = Directory.GetParent(normalized);
        return parent is null ? RootPath : parent.FullName;
    }

    public static string Combine(string? directory, string name)
    {
        var normalized = Normalize(directory);
        return IsRoot(normalized) ? name : Path.Combine(normalized, name);
    }

    public static IReadOnlyList<FileEntry> List(string? path)
    {
        var normalized = Normalize(path);
        if (IsRoot(normalized))
        {
            return ListDrives();
        }

        var entries = new List<FileEntry>();
        foreach (var directory in SafeEnumerateDirectories(normalized))
        {
            entries.Add(CreateDirectoryEntry(directory, isDrive: false));
        }

        foreach (var file in SafeEnumerateFiles(normalized))
        {
            entries.Add(CreateFileEntry(file));
        }

        return entries
            .OrderBy(entry => entry.IsDirectory ? 0 : 1)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static FileEntry CreateFileEntry(string path)
    {
        long size = 0;
        DateTime modified = DateTime.MinValue;
        try
        {
            var info = new FileInfo(path);
            size = info.Length;
            modified = info.LastWriteTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return new FileEntry(
            Path.GetFileName(path),
            path,
            IsDirectory: false,
            IsDrive: false,
            size,
            modified,
            DescribeFileType(path));
    }

    private static IReadOnlyList<FileEntry> ListDrives()
    {
        var entries = new List<FileEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                    ? "Local Disk"
                    : drive.VolumeLabel.Trim();
                entries.Add(new FileEntry(
                    label,
                    drive.RootDirectory.FullName,
                    IsDirectory: true,
                    IsDrive: true,
                    drive.TotalSize,
                    DateTime.MinValue,
                    "Disk"));
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return entries
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static FileEntry CreateDirectoryEntry(string path, bool isDrive)
    {
        DateTime modified = DateTime.MinValue;
        try
        {
            modified = new DirectoryInfo(path).LastWriteTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return new FileEntry(
            isDrive
                ? new DirectoryInfo(path).Name
                : Path.GetFileName(path),
            path,
            IsDirectory: true,
            isDrive,
            0,
            modified,
            isDrive ? "Disk" : "Folder");
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).ToList();
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path).ToList();
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static string DescribeFileType(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length <= 1)
        {
            return "File";
        }

        return extension[1..].ToUpperInvariant() + " File";
    }
}
