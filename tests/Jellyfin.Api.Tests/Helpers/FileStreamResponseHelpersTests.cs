using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public sealed class FileStreamResponseHelpersTests : IDisposable
{
    private readonly string _outputPath = Path.Combine(Path.GetTempPath(), $"jf-test-{Guid.NewGuid():N}.mkv");
    private readonly Mock<ITranscodeManager> _transcodeManager = new();
    private readonly TestHttpResponseFeature _responseFeature = new();
    private readonly DefaultHttpContext _httpContext = new();

    public FileStreamResponseHelpersTests()
    {
        _transcodeManager
            .Setup(m => m.LockAsync(_outputPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<IDisposable>());
        _httpContext.Features.Set<IHttpResponseFeature>(_responseFeature);
    }

    public enum JobState
    {
        None,
        Running,
        Stopped,
        Completed
    }

    public void Dispose() => File.Delete(_outputPath);

    [Fact]
    public async Task GetTranscodedFile_CompletedJob_ReturnsSeekableFileStreamWithRangeProcessing()
    {
        await WriteOutputFileAsync();
        var job = SetupExistingJob(JobState.Completed);

        var result = await GetTranscodedFileAsync(isHeadRequest: false);

        await AssertCompletedResultAsync(result);
        await _responseFeature.FireOnCompletedAsync();
        _transcodeManager.Verify(m => m.OnTranscodeEndRequest(job!), Times.Once);
    }

    // A file without a tracked job may belong to a job that is being stopped, and a stopped
    // job's ffmpeg exits with code 0 even though its output is truncated.
    [Theory]
    [InlineData(JobState.None)]
    [InlineData(JobState.Running)]
    [InlineData(JobState.Stopped)]
    public async Task GetTranscodedFile_IncompleteJob_ReturnsProgressiveFileStreamWithAcceptRangesNone(JobState jobState)
    {
        await WriteOutputFileAsync();
        SetupExistingJob(jobState);

        var result = await GetTranscodedFileAsync(isHeadRequest: false);

        var fileStreamResult = Assert.IsType<FileStreamResult>(result);
        await using (fileStreamResult.FileStream)
        {
            Assert.IsType<ProgressiveFileStream>(fileStreamResult.FileStream);
            Assert.False(fileStreamResult.EnableRangeProcessing);
            Assert.Equal("none", _httpContext.Response.Headers[HeaderNames.AcceptRanges].ToString());
        }
    }

    [Fact]
    public async Task GetTranscodedFile_StartFfMpegCompletesImmediately_ReturnsSeekableFileStreamWithRangeProcessing()
    {
        var job = CreateJob(JobState.Completed)!;
        _transcodeManager
            .Setup(m => m.StartFfMpeg(
                It.IsAny<StreamState>(),
                _outputPath,
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                TranscodingJobType.Progressive,
                It.IsAny<CancellationTokenSource>(),
                It.IsAny<string?>()))
            .Returns(async () =>
            {
                await WriteOutputFileAsync();
                return job;
            });

        var result = await GetTranscodedFileAsync(isHeadRequest: false);

        await AssertCompletedResultAsync(result);
    }

    [Fact]
    public async Task GetTranscodedFile_HeadRequest_CompletedJob_ReturnsSeekableFileStreamWithRangeProcessing()
    {
        await WriteOutputFileAsync();
        SetupExistingJob(JobState.Completed);

        var result = await GetTranscodedFileAsync(isHeadRequest: true);

        await AssertCompletedResultAsync(result);
    }

    [Theory]
    [InlineData(JobState.None)]
    [InlineData(JobState.Running)]
    [InlineData(JobState.Stopped)]
    public async Task GetTranscodedFile_HeadRequest_IncompleteJob_ReturnsOkWithAcceptRangesNone(JobState jobState)
    {
        await WriteOutputFileAsync();
        SetupExistingJob(jobState);

        await AssertHeadOkWithAcceptRangesNoneAsync();
    }

    [Fact]
    public async Task GetTranscodedFile_HeadRequest_CompletedJobFileDeleted_ReturnsOkWithAcceptRangesNone()
    {
        SetupExistingJob(JobState.Completed);

        await AssertHeadOkWithAcceptRangesNoneAsync();
    }

    private static TranscodingJob? CreateJob(JobState jobState)
    {
        if (jobState == JobState.None)
        {
            return null;
        }

        var job = new TranscodingJob(NullLogger<TranscodingJob>.Instance)
        {
            HasExited = jobState != JobState.Running,
            ExitCode = 0
        };

        if (jobState == JobState.Stopped)
        {
            job.Stop();
        }

        return job;
    }

    private TranscodingJob? SetupExistingJob(JobState jobState)
    {
        var job = CreateJob(jobState);
        _transcodeManager.Setup(m => m.OnTranscodeBeginRequest(_outputPath, TranscodingJobType.Progressive)).Returns(job);
        _transcodeManager.Setup(m => m.GetTranscodingJob(_outputPath, TranscodingJobType.Progressive)).Returns(job);
        return job;
    }

    private Task WriteOutputFileAsync()
        => File.WriteAllBytesAsync(_outputPath, [0x1a, 0x45, 0xdf, 0xa3], TestContext.Current.CancellationToken);

    private async Task<ActionResult> GetTranscodedFileAsync(bool isHeadRequest)
    {
        using var state = new StreamState(Mock.Of<IMediaSourceManager>(), TranscodingJobType.Progressive, _transcodeManager.Object)
        {
            OutputFilePath = _outputPath,
            MediaSource = new MediaSourceInfo()
        };
        using var cts = new CancellationTokenSource();

        return await FileStreamResponseHelpers.GetTranscodedFile(
            state,
            isHeadRequest,
            _httpContext,
            _transcodeManager.Object,
            string.Empty,
            TranscodingJobType.Progressive,
            cts);
    }

    private async Task AssertCompletedResultAsync(ActionResult result)
    {
        var fileResult = Assert.IsType<FileStreamResult>(result);
        await using (fileResult.FileStream)
        {
            var fileStream = Assert.IsType<FileStream>(fileResult.FileStream);
            Assert.Equal(_outputPath, fileStream.Name);
            Assert.True(fileStream.CanSeek);
            Assert.Equal("video/x-matroska", fileResult.ContentType);
            Assert.True(fileResult.EnableRangeProcessing);
            Assert.False(_httpContext.Response.Headers.ContainsKey(HeaderNames.AcceptRanges));
        }
    }

    private async Task AssertHeadOkWithAcceptRangesNoneAsync()
    {
        var result = await GetTranscodedFileAsync(isHeadRequest: true);

        Assert.IsType<OkResult>(result);
        Assert.Equal("none", _httpContext.Response.Headers[HeaderNames.AcceptRanges].ToString());
        Assert.Equal("video/x-matroska", _httpContext.Response.Headers[HeaderNames.ContentType].ToString());
    }

    private sealed class TestHttpResponseFeature : IHttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _onCompletedCallbacks = [];

        public int StatusCode { get; set; } = StatusCodes.Status200OK;

        public string? ReasonPhrase { get; set; }

        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();

        public Stream Body { get; set; } = Stream.Null;

        public bool HasStarted => false;

        public void OnStarting(Func<object, Task> callback, object state)
        {
        }

        public void OnCompleted(Func<object, Task> callback, object state)
        {
            _onCompletedCallbacks.Add((callback, state));
        }

        public async Task FireOnCompletedAsync()
        {
            foreach (var (callback, state) in _onCompletedCallbacks)
            {
                await callback(state);
            }
        }
    }
}
