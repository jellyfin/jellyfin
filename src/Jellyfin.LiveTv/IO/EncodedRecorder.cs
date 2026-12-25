#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.LiveTv.IO
{
    public class EncodedRecorder : IRecorder
    {
        private const int AnalyzeDurationSeconds = 5;
        private const int MaxPlaylistChars = 256 * 1024;

        private readonly ILogger _logger;
        private readonly IMediaEncoder _mediaEncoder;
        private readonly IServerApplicationPaths _appPaths;
        private readonly IServerConfigurationManager _serverConfigurationManager;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;
        private TaskCompletionSource<bool> _taskCompletionSource;
        private bool _hasExited;
        private FileStream _logFileStream;
        private string _targetPath;
        private Process _process;
        private bool _disposed;

        public EncodedRecorder(
            ILogger logger,
            IMediaEncoder mediaEncoder,
            IServerApplicationPaths appPaths,
            IServerConfigurationManager serverConfigurationManager,
            IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _mediaEncoder = mediaEncoder;
            _appPaths = appPaths;
            _serverConfigurationManager = serverConfigurationManager;
            _httpClientFactory = httpClientFactory;
        }

        private static bool CopySubtitles => false;

        public string GetOutputPath(MediaSourceInfo mediaSource, string targetFile)
        {
            return Path.ChangeExtension(targetFile, ".ts");
        }

        public async Task Record(IDirectStreamProvider directStreamProvider, MediaSourceInfo mediaSource, string targetFile, TimeSpan duration, Action onStarted, CancellationToken cancellationToken)
        {
            // The media source is infinite so we need to handle stopping ourselves
            using var durationToken = new CancellationTokenSource(duration);
            using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, durationToken.Token);

            await RecordFromFile(mediaSource, mediaSource.Path, targetFile, onStarted, cancellationTokenSource.Token).ConfigureAwait(false);

            _logger.LogInformation("Recording completed to file {Path}", targetFile);
        }

        private async Task RecordFromFile(MediaSourceInfo mediaSource, string inputFile, string targetFile, Action onStarted, CancellationToken cancellationToken)
        {
            _targetPath = targetFile;
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
            if (!File.Exists(targetFile))
            {
                FileHelper.CreateEmpty(targetFile);
            }

            string streamMapArgs = null;
            var isHls = IsHls(mediaSource, inputFile);
            if (isHls)
            {
                streamMapArgs = await GetHlsStreamMapArgs(mediaSource, inputFile, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var started = false;
            void OnStartedOnce()
            {
                if (!started)
                {
                    started = true;
                    onStarted();
                }
            }

            try
            {
                await RunFfmpeg(mediaSource, inputFile, targetFile, isHls, streamMapArgs, OnStartedOnce, cancellationToken).ConfigureAwait(false);
            }
            catch (FfmpegException) when (streamMapArgs is not null && !cancellationToken.IsCancellationRequested && new FileInfo(targetFile).Length == 0)
            {
                // A selected stream is gone from the source since the probe.
                _logger.LogWarning("Recording the selected streams failed for {Path}; letting ffmpeg select the recorded streams", _targetPath);
                await RunFfmpeg(mediaSource, inputFile, targetFile, isHls, null, OnStartedOnce, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task RunFfmpeg(MediaSourceInfo mediaSource, string inputFile, string targetFile, bool isHls, string streamMapArgs, Action onStarted, CancellationToken cancellationToken)
        {
            // The process, exit state, completion and log fields are shared by the recorder. Attempts run
            // one at a time, and a fallback only starts after the previous ffmpeg has exited, so each
            // attempt resets them here.
            _hasExited = false;
            _taskCompletionSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var processStartInfo = new ProcessStartInfo
            {
                CreateNoWindow = true,
                UseShellExecute = false,

                StandardErrorEncoding = Encoding.UTF8,
                RedirectStandardError = true,
                RedirectStandardInput = true,

                FileName = _mediaEncoder.EncoderPath,
                Arguments = GetCommandLineArgs(mediaSource, inputFile, targetFile, isHls, streamMapArgs),

                WindowStyle = ProcessWindowStyle.Hidden,
                ErrorDialog = false
            };

            _logger.LogInformation("{Filename} {Arguments}", processStartInfo.FileName, processStartInfo.Arguments);

            var logFilePath = Path.Combine(_appPaths.LogDirectoryPath, "record-transcode-" + Guid.NewGuid() + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(logFilePath));

            // FFMpeg writes debug/error info to stderr. This is useful when debugging so let's put it in the log directory.
            _logFileStream = new FileStream(logFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, IODefaults.FileStreamBufferSize, FileOptions.Asynchronous);

            await JsonSerializer.SerializeAsync(_logFileStream, mediaSource, _jsonOptions, cancellationToken).ConfigureAwait(false);
            await _logFileStream.WriteAsync(Encoding.UTF8.GetBytes(Environment.NewLine + Environment.NewLine + processStartInfo.FileName + " " + processStartInfo.Arguments + Environment.NewLine + Environment.NewLine), cancellationToken).ConfigureAwait(false);

            var process = new Process
            {
                StartInfo = processStartInfo,
                EnableRaisingEvents = true
            };
            process.Exited += (_, _) => OnFfMpegProcessExited(process);
            _process = process;
            var logFileStream = _logFileStream;

            // This attempt owns the process, so a fast exit can't dispose it while it's still being set up.
            using (process)
            {
                process.Start();

                using var registration = cancellationToken.Register(Stop);

                // A cancel that came in while starting has stopped ffmpeg; don't mark the recording started.
                if (!cancellationToken.IsCancellationRequested)
                {
                    onStarted();
                }

                // Important - don't await the log task or we won't be able to kill ffmpeg when the user stops playback
                _ = StartStreamingLog(process.StandardError.BaseStream, logFileStream);

                _logger.LogInformation("ffmpeg recording process started for {Path}", _targetPath);

                // Block until ffmpeg exits
                await _taskCompletionSource.Task.ConfigureAwait(false);
            }
        }

        private static bool IsHls(MediaSourceInfo mediaSource, string inputFile)
        {
            if (string.IsNullOrEmpty(inputFile))
            {
                return false;
            }

            if (string.Equals(mediaSource.Container, "hls", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var path = Uri.TryCreate(inputFile, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.AbsolutePath : inputFile;
            return path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        }

        // Returns null to leave stream selection to ffmpeg. See HlsVariantSelector for why.
        private async Task<string> GetHlsStreamMapArgs(MediaSourceInfo mediaSource, string inputFile, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                // The recording is already due, so the playlist read and probe share one short deadline.
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var playlist = await ReadPlaylist(mediaSource, inputFile, timeout.Token).ConfigureAwait(false);
                if (!HlsVariantSelector.HasMultipleVariants(playlist))
                {
                    return null;
                }

                var mapArgs = await ProbeStreamMapArgs(mediaSource, inputFile, playlist, timeout.Token).ConfigureAwait(false);
                _logger.LogInformation(
                    "Recording stream selection for {Path} took {ElapsedMs} ms: {MapArgs}",
                    _targetPath,
                    stopwatch.ElapsedMilliseconds,
                    mapArgs ?? "automatic");
                return mapArgs;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Any failure only costs the variant choice; the recording goes ahead as before.
                _logger.LogWarning(
                    ex,
                    "Could not read the variants of {Input} after {ElapsedMs} ms; letting ffmpeg select the recorded streams",
                    inputFile,
                    stopwatch.ElapsedMilliseconds);
                return null;
            }
        }

        // Sends the source's user agent like playback does, so sources that check it can be recorded.
        internal static string GetUserAgentArgument(MediaSourceInfo mediaSource)
        {
            if (mediaSource.Protocol != MediaProtocol.Http
                || mediaSource.RequiredHttpHeaders is null
                || !mediaSource.RequiredHttpHeaders.TryGetValue(HeaderNames.UserAgent, out var userAgent)
                || string.IsNullOrWhiteSpace(userAgent))
            {
                return null;
            }

            return "-user_agent \"" + userAgent.EscapeProcessArgument() + "\"";
        }

        private async Task<string> ReadPlaylist(MediaSourceInfo mediaSource, string inputFile, CancellationToken cancellationToken)
        {
            if (mediaSource.Protocol != MediaProtocol.Http)
            {
                return await File.ReadAllTextAsync(inputFile, cancellationToken).ConfigureAwait(false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, inputFile);
            foreach (var header in mediaSource.RequiredHttpHeaders ?? new Dictionary<string, string>())
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // A master playlist is small; don't buffer whatever a misbehaving source sends.
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var reader = new StreamReader(stream);
                var buffer = new char[MaxPlaylistChars];
                var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                return new string(buffer, 0, read);
            }
        }

        private async Task<string> ProbeStreamMapArgs(MediaSourceInfo mediaSource, string inputFile, string playlist, CancellationToken cancellationToken)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    FileName = _mediaEncoder.ProbePath,
                    Arguments = HlsVariantSelector.GetProbeArguments(inputFile, AnalyzeDurationSeconds * 1000000L, GetUserAgentArgument(mediaSource)),
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ErrorDialog = false
                }
            };

            try
            {
                process.Start();
                var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                if (process.ExitCode != 0)
                {
                    _logger.LogWarning("ffprobe exited with code {ExitCode} probing the variants of {Input}", process.ExitCode, inputFile);
                    return null;
                }

                return HlsVariantSelector.GetMapArguments(output, playlist);
            }
            finally
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Never started, or exited in the meantime.
                }
            }
        }

        private string GetCommandLineArgs(MediaSourceInfo mediaSource, string inputTempFile, string targetFile, bool isHls, string streamMapArgs)
        {
            string videoArgs = "-codec:v:0 copy -fflags +genpts";

            var flags = new List<string>();
            if (mediaSource.IgnoreDts)
            {
                flags.Add("+igndts");
            }

            if (mediaSource.IgnoreIndex)
            {
                flags.Add("+ignidx");
            }

            if (mediaSource.GenPtsInput)
            {
                flags.Add("+genpts");
            }

            var inputModifier = "-async 1";

            if (flags.Count > 0)
            {
                inputModifier += " -fflags " + string.Join(string.Empty, flags);
            }

            if (mediaSource.ReadAtNativeFramerate)
            {
                inputModifier += " -re";

                // Set a larger catchup value to revert to the old behavior,
                // otherwise, remuxing might stall due to this new option
                if (_mediaEncoder.EncoderVersion >= new Version(8, 0))
                {
                    inputModifier += " -readrate_catchup 100";
                }
            }

            if (mediaSource.RequiresLooping)
            {
                inputModifier += " -stream_loop -1 -reconnect_at_eof 1 -reconnect_streamed 1 -reconnect_delay_max 2";
            }

            var userAgentArg = GetUserAgentArgument(mediaSource);
            if (userAgentArg is not null)
            {
                inputModifier += " " + userAgentArg;
            }

            var analyzeDuration = " -analyzeduration " +
                  (AnalyzeDurationSeconds * 1000000).ToString(CultureInfo.InvariantCulture);
            inputModifier += analyzeDuration;

            var segmentArgs = isHls ? HlsVariantSelector.GetSegmentDemuxerArguments(_mediaEncoder.EncoderVersion) : null;
            if (!string.IsNullOrEmpty(segmentArgs))
            {
                inputModifier += " " + segmentArgs;
            }

            var subtitleArgs = CopySubtitles ? " -codec:s copy" : " -sn";

            // var outputParam = string.Equals(Path.GetExtension(targetFile), ".mp4", StringComparison.OrdinalIgnoreCase) ?
            //    " -f mp4 -movflags frag_keyframe+empty_moov" :
            //    string.Empty;

            var outputParam = string.Empty;

            var threads = EncodingHelper.GetNumberOfThreads(null, _serverConfigurationManager.GetEncodingOptions(), null);
            var commandLineArgs = string.Format(
                CultureInfo.InvariantCulture,
                "-i \"{0}\" {2} -map_metadata -1 -threads {6} {3}{4}{5} -y \"{1}\"",
                inputTempFile.EscapeProcessArgument(),
                targetFile.EscapeProcessArgument(),
                string.IsNullOrEmpty(streamMapArgs) ? videoArgs : streamMapArgs + " " + videoArgs,
                string.IsNullOrEmpty(streamMapArgs) ? GetAudioArgs(mediaSource) : "-codec:a copy",
                subtitleArgs,
                outputParam,
                threads);

            return inputModifier + " " + commandLineArgs;
        }

        private static string GetAudioArgs(MediaSourceInfo mediaSource)
        {
            return "-codec:a:0 copy";
        }

        protected string GetOutputSizeParam()
            => "-vf \"yadif=0:-1:0\"";

        private void Stop()
        {
            if (!_hasExited)
            {
                try
                {
                    _logger.LogInformation("Stopping ffmpeg recording process for {Path}", _targetPath);

                    _process.StandardInput.WriteLine("q");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error stopping recording transcoding job for {Path}", _targetPath);
                }

                if (_hasExited)
                {
                    return;
                }

                try
                {
                    _logger.LogInformation("Calling recording process.WaitForExit for {Path}", _targetPath);

                    if (_process.WaitForExit(10000))
                    {
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error waiting for recording process to exit for {Path}", _targetPath);
                }

                if (_hasExited)
                {
                    return;
                }

                try
                {
                    _logger.LogInformation("Killing ffmpeg recording process for {Path}", _targetPath);

                    _process.Kill();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error killing recording transcoding job for {Path}", _targetPath);
                }
            }
        }

        /// <summary>
        /// Processes the exited.
        /// </summary>
        private void OnFfMpegProcessExited(Process process)
        {
            _hasExited = true;

            _logFileStream?.Dispose();
            _logFileStream = null;

            var exitCode = process.ExitCode;

            _logger.LogInformation("FFMpeg recording exited with code {ExitCode} for {Path}", exitCode, _targetPath);

            if (exitCode == 0)
            {
                _taskCompletionSource.TrySetResult(true);
            }
            else
            {
                _taskCompletionSource.TrySetException(
                    new FfmpegException(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "Recording for {0} failed. Exit code {1}",
                            _targetPath,
                            exitCode)));
            }
        }

        private async Task StartStreamingLog(Stream source, FileStream target)
        {
            try
            {
                using (var reader = new StreamReader(source))
                {
                    await foreach (var line in reader.ReadAllLinesAsync().ConfigureAwait(false))
                    {
                        var bytes = Encoding.UTF8.GetBytes(Environment.NewLine + line);

                        await target.WriteAsync(bytes.AsMemory()).ConfigureAwait(false);
                        await target.FlushAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading ffmpeg recording log");
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and optionally managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            if (disposing)
            {
                _logFileStream?.Dispose();
                _process?.Dispose();
            }

            _logFileStream = null;
            _process = null;

            _disposed = true;
        }
    }
}
