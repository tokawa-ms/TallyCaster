using System.Text.Json;

namespace TallyCaster.Core;

/// <summary>A user-selected show file contains only file references and ordered cue points.</summary>
public sealed record ShowFile(int Version, string[] MediaPool, PlaylistEntry[] Playlist)
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
    };

    /// <summary>Reads and validates both lists before either can replace the active show.</summary>
    public static async Task<ShowFile> LoadAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var show = await JsonSerializer.DeserializeAsync<ShowFile>(stream, Options).ConfigureAwait(false);
        if (show is not { Version: CurrentVersion, MediaPool: not null, Playlist: not null } ||
            show.MediaPool.Any(p => !ValidPath(p)) ||
            show.MediaPool.Distinct(StringComparer.OrdinalIgnoreCase).Count() != show.MediaPool.Length ||
            show.Playlist.Any(e => e is null || !ValidPath(e.Path) || e.InPoint < TimeSpan.Zero))
        {
            throw new InvalidDataException("Invalid or unsupported show file.");
        }

        return show;
    }

    private static bool ValidPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !string.IsNullOrEmpty(Path.GetFileName(path));

    /// <summary>Replaces the destination only after the complete JSON has been written.</summary>
    public async Task SaveAsync(string path)
    {
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetRandomFileName());
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, this, Options).ConfigureAwait(false);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
