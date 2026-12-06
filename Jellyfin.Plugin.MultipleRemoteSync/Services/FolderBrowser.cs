namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Lets the admin browse, create and check folders on the server to pick download destinations.
/// </summary>
public class FolderBrowser
{
    private readonly LocalLibraryReader _localReader;

    public FolderBrowser(LocalLibraryReader localReader)
    {
        _localReader = localReader;
    }

    public FolderListing List(string? path)
    {
        var current = NormalizeExisting(string.IsNullOrWhiteSpace(path) ? "/" : path);
        var folders = new List<FolderEntry>();
        try
        {
            folders = Directory
                .EnumerateDirectories(current, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false })
                .Select(d => new FolderEntry { Name = Path.GetFileName(d), Path = d })
                .Where(f => !f.Name.StartsWith('.'))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable folder: return it without children.
        }

        return new FolderListing
        {
            Path = current,
            Parent = Directory.GetParent(current)?.FullName,
            Folders = folders,
            Suggestions = GetSuggestions()
        };
    }

    public string Create(string parent, string name)
    {
        var parentPath = NormalizeExisting(parent);
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"Invalid folder name '{name}'");
        }

        var path = Path.Combine(parentPath, name);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Cannot create '{path}': {ex.Message}");
        }

        return path;
    }

    /// <summary>
    /// True when the server process can create files in the folder (tested with a temporary file).
    /// </summary>
    public bool IsWritable(string path)
    {
        var folder = NormalizeExisting(path);
        var probe = Path.Combine(folder, $".mrs-write-test-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private List<string> GetSuggestions()
    {
        var config = Plugin.Instance?.Configuration;
        var candidates = new List<string> { "/media" };
        foreach (var location in _localReader.GetLibraries().SelectMany(l => l.Locations))
        {
            candidates.Add(location);
            var parent = Directory.GetParent(location)?.FullName;
            if (parent is not null && parent != "/")
            {
                candidates.Add(parent);
            }
        }

        candidates.AddRange(config?.AlternatePaths ?? []);
        candidates.AddRange(config?.Syncs.Where(s => s.DestinationType == Models.DestinationType.Custom).Select(s => s.DestinationPath) ?? []);

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    private static string NormalizeExisting(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException($"Path must be absolute: '{path}'");
        }

        var full = Path.GetFullPath(path);
        if (full.Length > 1)
        {
            full = Path.TrimEndingDirectorySeparator(full);
        }

        if (!Directory.Exists(full))
        {
            throw new ArgumentException($"Folder does not exist: '{full}'");
        }

        return full;
    }
}

public class FolderListing
{
    public string Path { get; set; } = "/";

    public string? Parent { get; set; }

    public List<FolderEntry> Folders { get; set; } = [];

    public List<string> Suggestions { get; set; } = [];
}

public class FolderEntry
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;
}

public class CreateFolderRequest
{
    public string Parent { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}
