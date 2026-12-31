using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Attachments;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Attachments
{
    public class AttachmentExtractorTests
    {
        [Theory]
        [InlineData("bmp")]
        [InlineData("gif")]
        [InlineData("mjpeg")]
        [InlineData("png")]
        [InlineData("PNG")]
        [InlineData("webp")]
        public async Task ExtractAllAttachments_EmbeddedImageOnly_DoesNotInvokeFfmpeg(string codec)
        {
            var outputFolder = Directory.CreateTempSubdirectory("jellyfin-attachment-tests-").FullName;
            try
            {
                using var extractor = CreateExtractor(outputFolder);
                var mediaSource = CreateMediaSource(new MediaAttachment
                {
                    Index = 2,
                    Codec = codec,
                    FileName = "Cover." + codec,
                    MimeType = "image/" + codec
                });

                await extractor.ExtractAllAttachments("/media/movie.mkv", mediaSource, CancellationToken.None);

                Assert.Empty(Directory.GetFiles(outputFolder));
            }
            finally
            {
                Directory.Delete(outputFolder, true);
            }
        }

        [Fact]
        public async Task ExtractAllAttachments_ImageAndFont_StillExtractsFont()
        {
            var outputFolder = Directory.CreateTempSubdirectory("jellyfin-attachment-tests-").FullName;
            try
            {
                var logger = new CapturingLogger();
                using var extractor = CreateExtractor(outputFolder, logger);
                var mediaSource = CreateMediaSource(
                    new MediaAttachment { Index = 2, Codec = "png", FileName = "Cover.png", MimeType = "image/png" },
                    new MediaAttachment { Index = 3, Codec = "ttf", FileName = "font.ttf", MimeType = "application/x-truetype-font" });

                // The bogus encoder path throws on start, proving the font attachment
                // is still handed to ffmpeg instead of being skipped with the image.
                await Assert.ThrowsAnyAsync<Win32Exception>(
                    () => extractor.ExtractAllAttachments("/media/movie.mkv", mediaSource, CancellationToken.None));

                // The logged ffmpeg arguments must dump the font (index 3) and
                // must not mention the embedded image (index 2) at all.
                var log = string.Join("\n", logger.Messages);
                Assert.Contains("-dump_attachment:3", log, StringComparison.Ordinal);
                Assert.DoesNotContain("-dump_attachment:2", log, StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(outputFolder, true);
            }
        }

        [Fact]
        public async Task ExtractAllAttachments_NullCodec_IsNotSkipped()
        {
            var outputFolder = Directory.CreateTempSubdirectory("jellyfin-attachment-tests-").FullName;
            try
            {
                using var extractor = CreateExtractor(outputFolder);
                var mediaSource = CreateMediaSource(new MediaAttachment { Index = 2, Codec = null, FileName = "unknown.bin" });

                await Assert.ThrowsAnyAsync<Win32Exception>(
                    () => extractor.ExtractAllAttachments("/media/movie.mkv", mediaSource, CancellationToken.None));
            }
            finally
            {
                Directory.Delete(outputFolder, true);
            }
        }

        [Theory]
        [InlineData("bmp")]
        [InlineData("gif")]
        [InlineData("mjpeg")]
        [InlineData("png")]
        [InlineData("PNG")]
        [InlineData("webp")]
        public async Task GetAttachment_EmbeddedImage_ThrowsResourceNotFound(string codec)
        {
            var mediaSource = CreateMediaSource(new MediaAttachment
            {
                Index = 2,
                Codec = codec,
                FileName = "Cover." + codec,
                MimeType = "image/" + codec
            });

            var mediaSourceManager = new Mock<IMediaSourceManager>();
            mediaSourceManager
                .Setup(m => m.GetPlaybackMediaSources(
                    It.IsAny<BaseItem>(),
                    null,
                    true,
                    false,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<MediaSourceInfo> { mediaSource });

            using var extractor = new AttachmentExtractor(
                NullLogger<AttachmentExtractor>.Instance,
                Mock.Of<IFileSystem>(),
                Mock.Of<IMediaEncoder>(),
                mediaSourceManager.Object,
                Mock.Of<IPathManager>());

            await Assert.ThrowsAsync<ResourceNotFoundException>(
                () => extractor.GetAttachment(Mock.Of<BaseItem>(), mediaSource.Id, 2, CancellationToken.None));
        }

        private static AttachmentExtractor CreateExtractor(string outputFolder, ILogger<AttachmentExtractor>? logger = null)
        {
            var mediaEncoder = new Mock<IMediaEncoder>();
            mediaEncoder
                .Setup(e => e.GetInputArgument(It.IsAny<string>(), It.IsAny<MediaSourceInfo>()))
                .Returns("file:\"/media/movie.mkv\"");
            // A bogus encoder path proves whether ffmpeg is started at all:
            // starting it throws instead of completing.
            mediaEncoder.SetupGet(e => e.EncoderPath).Returns("/nonexistent/ffmpeg");

            var pathManager = new Mock<IPathManager>();
            pathManager
                .Setup(p => p.GetAttachmentFolderPath(It.IsAny<string>()))
                .Returns(outputFolder);
            pathManager
                .Setup(p => p.GetAttachmentPath(It.IsAny<string>(), It.IsAny<string>()))
                .Returns((string _, string fileName) => Path.Combine(outputFolder, fileName));

            return new AttachmentExtractor(
                logger ?? NullLogger<AttachmentExtractor>.Instance,
                Mock.Of<IFileSystem>(),
                mediaEncoder.Object,
                Mock.Of<IMediaSourceManager>(),
                pathManager.Object);
        }

        private static MediaSourceInfo CreateMediaSource(params MediaAttachment[] attachments)
        {
            return new MediaSourceInfo
            {
                Id = Guid.NewGuid().ToString(),
                MediaStreams = new List<MediaStream>(),
                MediaAttachments = new List<MediaAttachment>(attachments)
            };
        }

        private sealed class CapturingLogger : ILogger<AttachmentExtractor>
        {
            public List<string> Messages { get; } = new();

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                Messages.Add(formatter(state, exception));
            }
        }
    }
}
