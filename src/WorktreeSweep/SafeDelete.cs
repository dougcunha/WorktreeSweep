namespace WorktreeSweep;

/// <summary>
/// Removes a folder tree that has no regular files. Links (symlinks and junctions) are
/// removed as links: the content of the link target is never read or removed.
/// </summary>
internal static class SafeDelete
{
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// True only for symlinks and junctions. Other reparse points, such as on-demand OneDrive
    /// and Dropbox files, are real files and count as regular files.
    /// </summary>
    public static bool IsLink(FileSystemInfo info) => info.LinkTarget is not null;

    /// <summary>True when the folder has at least 1 regular file. Does not go into links.</summary>
    public static bool HasRegularFiles(string dir)
    {
        try
        {
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options))
            {
                if (IsLink(entry))
                {
                    continue;
                }

                // A file, or a reparse point that is not a link (cloud placeholder): counts as a file.
                if (entry is FileInfo || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }

                if (HasRegularFiles(entry.FullName))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return true; // No access: treat as "has files" so that nothing is removed.
        }
    }

    /// <summary>Removes the folder. Throws if it finds a regular file.</summary>
    public static void DeleteEmptyTree(string dir)
    {
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options))
        {
            if (IsLink(entry))
            {
                RemoveLink(entry);
            }
            else if (entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                DeleteEmptyTree(entry.FullName);
            }
            else
            {
                throw new IOException($"regular file found, the folder was not removed: {entry.FullName}");
            }
        }

        Directory.Delete(dir, recursive: false);
    }

    private static void RemoveLink(FileSystemInfo link)
    {
        if (OperatingSystem.IsWindows() && link is DirectoryInfo)
        {
            // RemoveDirectory removes the junction or the folder symlink, not its target.
            Directory.Delete(link.FullName, recursive: false);
        }
        else
        {
            // unlink removes the link, also when it points to a folder.
            File.Delete(link.FullName);
        }
    }
}
