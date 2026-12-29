using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Net.Mime;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SharpCompress.Common;
using SharpCompress.Writers;
using SkiaSharp;

namespace Emby.Server.Implementations.Streaming;

/// <summary>
/// Stream provider for progressive book streams. Converts PDFs into a CBZ or CBT archive of rasterized images.
/// </summary>
/// <remarks>
/// Both output formats were chosen because they support early playback. A client reading the stream can show pages
/// as they arrive instead of waiting for the whole archive.
/// </remarks>
public class ArchiveStreamProvider : IStreamProvider
{
    private readonly ILogger<ArchiveStreamProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveStreamProvider"/> class.
    /// </summary>
    /// <param name="logger">Logger instance.</param>
    public ArchiveStreamProvider(ILogger<ArchiveStreamProvider> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool Supports(BaseItem item, TranscodingProfile profile, PlayMethod playMethod)
        => playMethod == PlayMethod.Transcode
            && profile.Protocol == MediaStreamProtocol.http
            && profile.Type == DlnaProfileType.Book
            && (string.Equals(profile.Container, "cbz", StringComparison.OrdinalIgnoreCase) || string.Equals(profile.Container, "cbt", StringComparison.OrdinalIgnoreCase))
            && MimeTypes.GetMimeType(item.Path) == MediaTypeNames.Application.Pdf;

    /// <inheritdoc />
    public ValueTask<Stream> OpenStreamAsync(MediaSourceInfo mediaSource, Guid streamId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(mediaSource.Path))
        {
            throw new FileNotFoundException($"media source not found: {streamId}");
        }

        var pipe = new Pipe();
        var tar = string.Equals(mediaSource.TranscodingContainer, "cbt", StringComparison.OrdinalIgnoreCase);
        _logger.LogInformation("converting PDF to {Container} for stream {StreamId}: {Path}", tar ? "CBT" : "CBZ", streamId, mediaSource.Path);

        // failed or cancelled conversion must end the response instead of leaving the reader waiting
        _ = WriteArchiveAsync(mediaSource.Path, pipe.Writer, tar, streamId, cancellationToken).ContinueWith(
            task =>
            {
                if (task.IsFaulted)
                {
                    _logger.LogError(task.Exception, "failed to convert PDF for stream {StreamId}", streamId);
                }

                pipe.Writer.Complete(task.Exception?.GetBaseException() ?? new OperationCanceledException(cancellationToken));
            },
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion,
            TaskScheduler.Default);

        return ValueTask.FromResult(pipe.Reader.AsStream());
    }

    private async Task WriteArchiveAsync(string path, PipeWriter writer, bool tar, Guid streamId, CancellationToken cancellationToken)
    {
        using var pdfStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);

        // zip entries need deflate compression because it ends each page with a built-in end marker before the data descriptor
        // this allows clients to determine when each page ends and start playback immediately after the first page is sent in the stream
        var options = tar ? new WriterOptions(CompressionType.None) : new WriterOptions(CompressionType.Deflate);

        await using (var archive = await WriterFactory.OpenAsyncWriter(writer.AsStream(leaveOpen: true), tar ? ArchiveType.Tar : ArchiveType.Zip, options, cancellationToken).ConfigureAwait(false))
        {
            await foreach (var (name, data) in RenderPagesAsync(pdfStream, streamId, cancellationToken).ConfigureAwait(false))
            {
                using var entry = new MemoryStream(data, false);
                await archive.WriteAsync(name, entry, DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
            }
        }

        _logger.LogDebug("converted PDF to archive for stream {StreamId}", streamId);
        await writer.CompleteAsync().ConfigureAwait(false);
    }

    private static async IAsyncEnumerable<(string Name, byte[] Data)> RenderPagesAsync(Stream pdfStream, Guid streamId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pageIndex = 0;

#pragma warning disable CA1416
        await foreach (var bitmap in Conversion.ToImagesAsync(pdfStream, leaveOpen: true, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            using (bitmap)
            {
                using var pixmap = bitmap.PeekPixels();
                using var encodedData = pixmap.Encode(SKEncodedImageFormat.Jpeg, 80) ?? throw new InvalidOperationException($"failed to encode page {pageIndex + 1} for stream {streamId}");

                yield return ($"page-{++pageIndex:D4}.jpg", encodedData.ToArray());
            }
        }
#pragma warning restore CA1416
    }
}
