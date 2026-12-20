using System.Text.Json;

namespace TallyCaster.Core;

/// <summary>Persists media references independently of the remaining playout queue.</summary>
public sealed class MediaPoolStore(string filePath)
{
    public IReadOnlyList<string> Load()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            var paths = JsonSerializer.Deserialize<List<string>>(stream);
            if (paths is null || paths.Any(p => string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p)) ||
                paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count)
                throw new InvalidDataException("Invalid media pool.");
            return paths;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void Save(IEnumerable<string> paths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temp = filePath + ".tmp";
        using (var stream = File.Create(temp)) JsonSerializer.Serialize(stream, paths);
        File.Move(temp, filePath, overwrite: true);
    }
}
