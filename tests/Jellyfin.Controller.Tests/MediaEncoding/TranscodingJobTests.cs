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
    public async Task TranscodingSegmentCleaner_SeekBackWithinBuffer_RetainsSegmentsWithinCurrentKeepWindow()
    {
        const double SegmentSeconds = 10;
        var deletedFiles = new HashSet<string>(StringComparer.Ordinal);
        using var job = CreateJob();
        var files = SeedSegments(job, 60, SegmentSeconds);
        for (var i = 61; i <= 150; i++)
        {
            files.Add(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"));
        }

        // Seek forward within the existing buffer to segment 150 before cleanup starts.
        var forwardEndTicks = TimeSpan.FromSeconds(151 * SegmentSeconds).Ticks;
        job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? forwardEndTicks, forwardEndTicks);
        job.ReportSegmentDownloaded(150, forwardEndTicks);

        using var cleaner = CreateCleaner(job, segmentKeepSeconds: 120, files, deletedFiles);

        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanTask = cleaner.CleanSegmentsAsync(1500, _ => releaseDelay.Task);

        // Seek back within the retained buffer (and re-fetch init segment -1) before deletion runs.
        var backwardEndTicks = TimeSpan.FromSeconds(51 * SegmentSeconds).Ticks;
        job.ReportSegmentDownloaded(50, backwardEndTicks);
        job.ReportSegmentDownloaded(-1, 0);

        releaseDelay.SetResult();
        await cleanTask;

        // DownloadPositionTicks stays monotonic for TranscodingThrottler; LastDownloadedPositionTicks follows the latest segment.
        Assert.Equal(forwardEndTicks, job.DownloadPositionTicks);
        Assert.Equal(backwardEndTicks, job.LastDownloadedPositionTicks);

        // Cutoff is recomputed from 510s - 120s = 390s -> delete 0..38, keep 39..60 (including 51..60 ahead of 50) and -1.mp4.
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
        var files = SeedSegments(job, 30);
        using var cleaner = CreateCleaner(job, segmentKeepSeconds: 20, files, deletedFiles);

        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanTask = cleaner.CleanSegmentsAsync(1500, _ => releaseDelay.Task);
        cleaner.Stop();
        releaseDelay.SetResult();
        await cleanTask;

        await cleaner.CleanSegmentsAsync(0);

        Assert.Empty(deletedFiles);
    }

    private static List<string> SeedSegments(TranscodingJob job, int maxIndex, double segmentSeconds = 10)
    {
        job.Type = TranscodingJobType.Hls;
        job.Path = Path.Combine(Path.GetTempPath(), "stream.m3u8");

        var files = new List<string> { Path.Combine(Path.GetTempPath(), "stream-1.mp4") };
        for (var i = 0; i <= maxIndex; i++)
        {
            files.Add(Path.Combine(Path.GetTempPath(), $"stream{i}.mp4"));
            var endTicks = TimeSpan.FromSeconds((i + 1) * segmentSeconds).Ticks;
            job.DownloadPositionTicks = Math.Max(job.DownloadPositionTicks ?? endTicks, endTicks);
            job.ReportSegmentDownloaded(i, endTicks);
        }

        return files;
    }

    private static TranscodingSegmentCleaner CreateCleaner(
        TranscodingJob job,
        int segmentKeepSeconds,
        IReadOnlyList<string> files,
        ICollection<string> deletedFiles)
    {
        var config = new Mock<IConfigurationManager>();
        config.Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions
            {
                EnableSegmentDeletion = true,
                SegmentKeepSeconds = segmentKeepSeconds
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFilePaths(It.IsAny<string>())).Returns(files);
        fileSystem.Setup(x => x.DeleteFile(It.IsAny<string>())).Callback((string path) => deletedFiles.Add(path));

        return new TranscodingSegmentCleaner(
            job,
            NullLogger<TranscodingSegmentCleaner>.Instance,
            config.Object,
            fileSystem.Object,
            Mock.Of<IMediaEncoder>(),
            6);
    }
}
