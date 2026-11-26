namespace TallyCaster.Core;

/// <summary>Video and audio bitrates selectable on the Streaming settings tab (REQ-009).</summary>
public readonly record struct OutputQuality(int VideoKbps, int AudioKbps)
{
    public const int DefaultVideoKbps = 2000;
    public const int DefaultAudioKbps = 128;

    public static IReadOnlyList<int> VideoChoices { get; } = [500, 750, 1000, 1500, 2000, 2500, 3000];

    /// <summary>The AAC-LC bitrates the Media Foundation AAC Encoder accepts as-is.</summary>
    public static IReadOnlyList<int> AudioChoices { get; } = [96, 128, 160, 192];

    public static OutputQuality Default => new(DefaultVideoKbps, DefaultAudioKbps);

    public bool IsValid => VideoChoices.Contains(VideoKbps) && AudioChoices.Contains(AudioKbps);

    /// <summary>Recommended upload bandwidth: twice the total output bitrate.</summary>
    public int RecommendedUplinkKbps => (VideoKbps + AudioKbps) * 2;

    /// <summary>Restores saved values, replacing each value that is not a current choice by its default.</summary>
    public static OutputQuality TryRestore(int? videoKbps, int? audioKbps, out bool corrected)
    {
        var video = videoKbps is { } v && VideoChoices.Contains(v) ? v : DefaultVideoKbps;
        var audio = audioKbps is { } a && AudioChoices.Contains(a) ? a : DefaultAudioKbps;
        corrected = video != videoKbps || audio != audioKbps;
        return new OutputQuality(video, audio);
    }
}
