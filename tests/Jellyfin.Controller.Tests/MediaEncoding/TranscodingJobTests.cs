using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.MediaEncoding;

public class TranscodingJobTests
{
    private static TranscodingJob CreateJob()
        => new TranscodingJob(NullLogger<TranscodingJob>.Instance);

    [Fact]
    public void GetHighestServedSegmentIndexEndingAtOrBefore_NoSegmentsServed_ReturnsNull()
    {
        using var job = CreateJob();

        Assert.Null(job.GetHighestServedSegmentIndexEndingAtOrBefore(TimeSpan.FromHours(1).Ticks));
    }

    [Fact]
    public void GetHighestServedSegmentIndexEndingAtOrBefore_InitSegment_IsIgnored()
    {
        using var job = CreateJob();
        job.ReportSegmentDownloaded(-1, 0);

        Assert.Null(job.GetHighestServedSegmentIndexEndingAtOrBefore(TimeSpan.FromHours(1).Ticks));
    }

    [Fact]
    public void GetHighestServedSegmentIndexEndingAtOrBefore_SegmentEndingExactlyAtPosition_IsIncluded()
    {
        using var job = CreateJob();
        job.ReportSegmentDownloaded(0, TimeSpan.FromSeconds(6).Ticks);
        job.ReportSegmentDownloaded(1, TimeSpan.FromSeconds(12).Ticks);

        Assert.Equal(1, job.GetHighestServedSegmentIndexEndingAtOrBefore(TimeSpan.FromSeconds(12).Ticks));
        Assert.Equal(0, job.GetHighestServedSegmentIndexEndingAtOrBefore(TimeSpan.FromSeconds(11.9).Ticks));
    }

    [Fact]
    public void GetHighestServedSegmentIndexEndingAtOrBefore_SegmentsLongerThanDesired_ReturnsServedIndex()
    {
        // Keyframe-based playlists average longer segments than the desired 6s.
        const double SegmentSeconds = 6.6;
        using var job = CreateJob();
        for (var i = 0; i < 520; i++)
        {
            job.ReportSegmentDownloaded(i, TimeSpan.FromSeconds((i + 1) * SegmentSeconds).Ticks);
        }

        var keepFrom = TimeSpan.FromSeconds((520 * SegmentSeconds) - 120);

        Assert.Equal(500, job.GetHighestServedSegmentIndexEndingAtOrBefore(keepFrom.Ticks));
    }

    [Fact]
    public void ReportSegmentDownloaded_UpdatesLastDownloadedPositionTicks_AndIgnoresInitSegment()
    {
        using var job = CreateJob();

        Assert.Null(job.LastDownloadedPositionTicks);

        job.ReportSegmentDownloaded(-1, 0);
        Assert.Null(job.LastDownloadedPositionTicks);

        var firstEndTicks = TimeSpan.FromSeconds(10).Ticks;
        job.ReportSegmentDownloaded(0, firstEndTicks);
        Assert.Equal(firstEndTicks, job.LastDownloadedPositionTicks);

        // Re-fetching the fMP4 init segment must not reset LastDownloadedPositionTicks.
        job.ReportSegmentDownloaded(-1, 0);
        Assert.Equal(firstEndTicks, job.LastDownloadedPositionTicks);

        var forwardEndTicks = TimeSpan.FromSeconds(1510).Ticks;
        job.ReportSegmentDownloaded(150, forwardEndTicks);
        Assert.Equal(forwardEndTicks, job.LastDownloadedPositionTicks);

        var backwardEndTicks = TimeSpan.FromSeconds(510).Ticks;
        job.ReportSegmentDownloaded(50, backwardEndTicks);
        Assert.Equal(backwardEndTicks, job.LastDownloadedPositionTicks);
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_SeekForwardThenSeekBackWithinBuffer_DoesNotDeleteAheadOfPlayback()
    {
        const double SegmentSeconds = 10;
        var deletedFiles = new List<string>();
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        var allFiles = new List<string>
        {
            Path.Combine(Path.GetTempPath(), "stream-1.mp4")
        };

        for (var i = 0; i <= 150; i++)
        {
            allFiles.Add(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"));
        }

        // Play segments 0..60 linearly.
        for (var i = 0; i <= 60; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * SegmentSeconds).Ticks;
            job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? endTicks, endTicks);
            job.ReportSegmentDownloaded(i, endTicks);
        }

        // Seek forward within the existing buffer to segment 150.
        var forwardEndTicks = TimeSpan.FromSeconds(151 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? forwardEndTicks, forwardEndTicks);
        job.ReportSegmentDownloaded(150, forwardEndTicks);

        // Seek backward within the retained buffer to segment 50 before the cleaner fires.
        var backwardEndTicks = TimeSpan.FromSeconds(51 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? backwardEndTicks, backwardEndTicks);
        job.ReportSegmentDownloaded(50, backwardEndTicks);

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 720
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>())).Returns(allFiles);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        await cleaner.CleanSegmentsAsync(0);

        // DownloadPositionTicks stays monotonic for TranscodingThrottler.
        Assert.Equal(forwardEndTicks, job.DownloadPositionTicks);
        Assert.Equal(backwardEndTicks, job.LastDownloadedPositionTicks);
        // With SegmentKeepSeconds = 720 and LastDownloadedPositionTicks = 510s, nothing should be deleted (especially not 51..60).
        Assert.Empty(deletedFiles);
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_SeekForwardThenSeekBackWithinBuffer_DeletesOnlyBehindCurrentKeepWindow()
    {
        const double SegmentSeconds = 10;
        var deletedFiles = new HashSet<string>(StringComparer.Ordinal);
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        var allFiles = new List<string>
        {
            Path.Combine(Path.GetTempPath(), "stream-1.mp4")
        };

        for (var i = 0; i <= 150; i++)
        {
            allFiles.Add(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"));
        }

        for (var i = 0; i <= 60; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * SegmentSeconds).Ticks;
            job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? endTicks, endTicks);
            job.ReportSegmentDownloaded(i, endTicks);
        }

        // Seek forward within buffer to 150, then backward to 50.
        var forwardEndTicks = TimeSpan.FromSeconds(151 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? forwardEndTicks, forwardEndTicks);
        job.ReportSegmentDownloaded(150, forwardEndTicks);

        var backwardEndTicks = TimeSpan.FromSeconds(51 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? backwardEndTicks, backwardEndTicks);
        job.ReportSegmentDownloaded(50, backwardEndTicks);

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 120
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>())).Returns(allFiles);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        await cleaner.CleanSegmentsAsync(0);

        // Cutoff is 510s - 120s = 390s -> segments 0..38 end at <= 390s; 39..60 (including 51..60 ahead of 50) and -1.mp4 stay intact.
        Assert.Equal(39, deletedFiles.Count);
        Assert.DoesNotContain(Path.Combine(Path.GetTempPath(), "stream-1.mp4"), deletedFiles);
        for (var i = 0; i <= 38; i++)
        {
            Assert.Contains(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"), deletedFiles);
        }

        for (var i = 39; i <= 60; i++)
        {
            Assert.DoesNotContain(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"), deletedFiles);
        }
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_StoppedCleaner_DoesNotDeleteSegments()
    {
        var deletedFiles = new List<string>();
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        for (var i = 0; i <= 30; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * 10).Ticks;
            job.DownloadPositionTicks = endTicks;
            job.ReportSegmentDownloaded(i, endTicks);
        }

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 20
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>()))
            .Returns([Path.Combine(Path.GetTempPath(), "stream0.mp4"), Path.Combine(Path.GetTempPath(), "stream1.mp4")]);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        cleaner.Stop();
        await cleaner.CleanSegmentsAsync(0);

        Assert.Empty(deletedFiles);
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_BackwardSeekDuringDelay_RecomputesCutoffFromLatestPosition()
    {
        const double SegmentSeconds = 10;
        var deletedFiles = new HashSet<string>(StringComparer.Ordinal);
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        var allFiles = new List<string>
        {
            Path.Combine(Path.GetTempPath(), "stream-1.mp4")
        };

        for (var i = 0; i <= 150; i++)
        {
            allFiles.Add(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"));
        }

        for (var i = 0; i <= 60; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * SegmentSeconds).Ticks;
            job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? endTicks, endTicks);
            job.ReportSegmentDownloaded(i, endTicks);
        }

        // Seek forward within buffer to 150 before the cleaner starts.
        var forwardEndTicks = TimeSpan.FromSeconds(151 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? forwardEndTicks, forwardEndTicks);
        job.ReportSegmentDownloaded(150, forwardEndTicks);

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 120
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>())).Returns(allFiles);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        var delayStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cleanTask = cleaner.CleanSegmentsAsync(1500, delayMs =>
        {
            delayStarted.TrySetResult(delayMs);
            return releaseDelay.Task;
        });

        Assert.Equal(1500, await delayStarted.Task);
        Assert.False(cleanTask.IsCompleted);

        // Seek backward within the retained buffer while the cleaner is waiting on delayMs.
        var backwardEndTicks = TimeSpan.FromSeconds(51 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? backwardEndTicks, backwardEndTicks);
        job.ReportSegmentDownloaded(50, backwardEndTicks);

        releaseDelay.SetResult();
        await cleanTask;

        // Cutoff must be recomputed after the delay from 510s - 120s = 390s (segments 0..38), preserving 39..60 and -1.mp4.
        Assert.Equal(39, deletedFiles.Count);
        Assert.DoesNotContain(Path.Combine(Path.GetTempPath(), "stream-1.mp4"), deletedFiles);
        for (var i = 0; i <= 38; i++)
        {
            Assert.Contains(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"), deletedFiles);
        }

        for (var i = 39; i <= 60; i++)
        {
            Assert.DoesNotContain(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"), deletedFiles);
        }
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_StoppedDuringDelay_DoesNotDeleteSegments()
    {
        var deletedFiles = new List<string>();
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        for (var i = 0; i <= 30; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * 10).Ticks;
            job.DownloadPositionTicks = endTicks;
            job.ReportSegmentDownloaded(i, endTicks);
        }

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 20
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>()))
            .Returns([Path.Combine(Path.GetTempPath(), "stream0.mp4"), Path.Combine(Path.GetTempPath(), "stream1.mp4")]);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        var delayStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cleanTask = cleaner.CleanSegmentsAsync(1500, delayMs =>
        {
            delayStarted.TrySetResult(delayMs);
            return releaseDelay.Task;
        });

        Assert.Equal(1500, await delayStarted.Task);
        Assert.False(cleanTask.IsCompleted);

        cleaner.Stop();
        releaseDelay.SetResult();
        await cleanTask;

        Assert.Empty(deletedFiles);
    }

    [Fact]
    public async Task TranscodingSegmentCleaner_JobExitedDuringDelay_DoesNotDeleteSegments()
    {
        var deletedFiles = new List<string>();
        using var job = CreateJob();
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        for (var i = 0; i <= 30; i++)
        {
            var endTicks = TimeSpan.FromSeconds((i + 1) * 10).Ticks;
            job.DownloadPositionTicks = endTicks;
            job.ReportSegmentDownloaded(i, endTicks);
        }

        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = 20
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>()))
            .Returns([Path.Combine(Path.GetTempPath(), "stream0.mp4"), Path.Combine(Path.GetTempPath(), "stream1.mp4")]);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        using var cleaner = new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);

        var delayStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cleanTask = cleaner.CleanSegmentsAsync(1500, delayMs =>
        {
            delayStarted.TrySetResult(delayMs);
            return releaseDelay.Task;
        });

        Assert.Equal(1500, await delayStarted.Task);
        Assert.False(cleanTask.IsCompleted);

        job.HasExited = true;
        releaseDelay.SetResult();
        await cleanTask;

        Assert.Empty(deletedFiles);
    }
}
