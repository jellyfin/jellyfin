namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The job types the server ships with. Plugins may define their own job type strings.
/// </summary>
public static class PostProcessingJobTypes
{
    /// <summary>
    /// Extract chapter images.
    /// </summary>
    public const string ChapterImages = "ChapterImages";

    /// <summary>
    /// Generate trickplay images.
    /// </summary>
    public const string Trickplay = "Trickplay";

    /// <summary>
    /// Detect media segments (intros, credits).
    /// </summary>
    public const string MediaSegments = "MediaSegments";

    /// <summary>
    /// Extract embedded subtitles and download missing ones.
    /// </summary>
    public const string Subtitles = "Subtitles";

    /// <summary>
    /// Extract keyframes.
    /// </summary>
    public const string Keyframes = "Keyframes";

    /// <summary>
    /// Download lyrics.
    /// </summary>
    public const string Lyrics = "Lyrics";

    /// <summary>
    /// Compute audio normalization (LUFS).
    /// </summary>
    public const string AudioNormalization = "AudioNormalization";
}
