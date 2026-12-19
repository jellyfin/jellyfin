using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Audio;

/// <summary>
/// Measures how loud audio files are with ffmpeg.
/// </summary>
internal sealed partial class LoudnessMeter : ILoudnessMeter
{
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ILogger<LoudnessMeter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoudnessMeter"/> class.
    /// </summary>
    /// <param name="mediaEncoder">Knows where ffmpeg is.</param>
    /// <param name="applicationPaths">The paths of the server.</param>
    /// <param name="logger">The logger.</param>
    public LoudnessMeter(IMediaEncoder mediaEncoder, IApplicationPaths applicationPaths, ILogger<LoudnessMeter> logger)
    {
        _mediaEncoder = mediaEncoder;
        _applicationPaths = applicationPaths;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<float?> MeasureAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count == 1)
        {
            return await RunAsync($"-i \"{paths[0].EscapeProcessArgument()}\"", cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(_applicationPaths.TempDirectory);
        var listPath = Path.Join(_applicationPaths.TempDirectory, Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".concat");
        try
        {
            await File.WriteAllLinesAsync(listPath, paths.Select(GetListEntry), cancellationToken).ConfigureAwait(false);
            return await RunAsync($"-f concat -safe 0 -i \"{listPath}\"", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(listPath);
            }
            catch (IOException ex)
            {
                _logger.LogError(ex, "Failed to delete concat file {Path}", listPath);
            }
        }
    }

    /// <summary>
    /// Gets the line for a file in the list that ffmpeg concatenates.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The line.</returns>
    internal static string GetListEntry(string path) => $"file '{path.Replace("'", @"'\''", StringComparison.Ordinal)}'";

    /// <summary>
    /// Reads the loudness from a line that ffmpeg writes.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns>The loudness, or <c>null</c> if the line does not have it.</returns>
    internal static float? Parse(string line)
        => LoudnessRegex().Match(line) is { Success: true } match
            && float.TryParse(match.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var loudness)
            && float.IsFinite(loudness)
                ? loudness
                : null;

    [GeneratedRegex(@"^\s+I:\s+(.*?)\s+LUFS")]
    private static partial Regex LoudnessRegex();

    private async Task<float?> RunAsync(string input, CancellationToken cancellationToken)
    {
        var arguments = $"-hide_banner {input} -af ebur128=framelog=verbose -f null -";
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _mediaEncoder.EncoderPath,
                Arguments = arguments,
                StandardErrorEncoding = Encoding.UTF8,
                RedirectStandardError = true
            }
        };

        _logger.LogDebug("Starting ffmpeg with arguments: {Arguments}", arguments);
        process.Start();

        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error setting ffmpeg process priority");
        }

        try
        {
            float? loudness = null;
            await foreach (var line in process.StandardError.ReadAllLinesAsync(cancellationToken).ConfigureAwait(false))
            {
                loudness ??= Parse(line);
            }

            // Otherwise the list cannot be deleted on Windows.
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (loudness is null)
            {
                _logger.LogError("ffmpeg did not report a loudness with arguments: {Arguments}", arguments);
            }

            return loudness;
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
    }
}
