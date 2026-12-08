using System.Text.Json;

namespace TallyCaster.Core;

public sealed record PlaylistEntry(string Path, TimeSpan InPoint);

/// <summary>Only the ordered local file references and confirmed in-points survive a restart.</summary>
public sealed class PlaylistStore(string filePath)
{
    public IReadOnlyList<PlaylistEntry> Load()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            var entries = JsonSerializer.Deserialize<List<PlaylistEntry>>(stream);
            if (entries is null || entries.Any(e => e is null || string.IsNullOrWhiteSpace(e.Path) ||
                !Path.IsPathFullyQualified(e.Path) || e.InPoint < TimeSpan.Zero))
            {
                throw new InvalidDataException("Invalid playlist entry.");
            }

            return entries;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void Save(IEnumerable<PlaylistEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temp = filePath + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, entries);
        }

        File.Move(temp, filePath, overwrite: true);
    }
}
