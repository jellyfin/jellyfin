namespace MediaBrowser.Controller.MediaEncoding;

/// <summary>
/// Tracks hardware decoding for a single video's chapter refresh.
/// </summary>
public sealed class ChapterImageExtractionState
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ChapterImageExtractionState"/> class.
    /// </summary>
    /// <param name="encodingHelper">The helper used to select the configured decoder.</param>
    public ChapterImageExtractionState(EncodingHelper encodingHelper)
    {
        EncodingHelper = encodingHelper;
    }

    /// <summary>
    /// Gets the helper used to select the configured decoder.
    /// </summary>
    public EncodingHelper EncodingHelper { get; }

    /// <summary>
    /// Gets or sets a value indicating whether to skip further hardware attempts for this video.
    /// </summary>
    public bool HardwareFailed { get; set; }
}
