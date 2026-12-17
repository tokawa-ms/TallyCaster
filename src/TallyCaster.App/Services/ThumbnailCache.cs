using System.Windows.Media;
using System.Windows.Media.Imaging;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.Services;

/// <summary>A restored queue entry can be visible before its clip has been registered.</summary>
public sealed record ThumbnailRequest(string Path, MediaAsset? Asset, TimeSpan Position);

internal sealed class ThumbnailCache(Func<string, Task<RegistrationResult>> register)
{
    private readonly SemaphoreSlim _reader = new(1);
    private readonly OrderedDictionary<(string Path, FileStamp Stamp, TimeSpan Position), BitmapSource> _images = [];

    public async Task<BitmapSource> GetAsync(ThumbnailRequest request)
    {
        // Only one additional decoder at a time, even when a whole list becomes visible.
        await _reader.WaitAsync();
        try
        {
            MediaAsset? asset = request.Asset;
            if (asset is null)
            {
                var result = await register(request.Path);
                asset = result.Asset ?? throw new MediaException(result.Error, result.NativeCode);
            }

            var key = (asset.Path, asset.Stamp, request.Position);
            if (_images.TryGetValue(key, out var cached)) return cached;

            byte[] pixels = await MediaEngine.ReadThumbnailAsync(asset, request.Position);
            var image = BitmapSource.Create(MediaEngine.ThumbnailWidth, MediaEngine.ThumbnailHeight,
                96, 96, PixelFormats.Bgra32, null, pixels, MediaEngine.ThumbnailWidth * 4);
            image.Freeze();
            if (_images.Count >= 256) _images.RemoveAt(0);
            _images.Add(key, image);
            return image;
        }
        finally
        {
            _reader.Release();
        }
    }
}
