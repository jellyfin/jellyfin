using System;
using System.Collections.Generic;
using Jellyfin.MediaEncoding.Hls.Extractors;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.MediaEncoding.Hls.Tests.Extractors
{
    public class MatroskaKeyframeExtractorTests
    {
        [Theory]
        [InlineData("http://provider.example/movie/123.mkv")]
        [InlineData("https://provider.example/movie/123.MKV")]
        [InlineData("/this/path/does/not/exist.mkv")]
        public void TryExtractKeyframes_NonLocalOrMissingFile_ReturnsFalseWithoutLogging(string path)
        {
            var logger = new CapturingLogger();
            var extractor = new MatroskaKeyframeExtractor(logger);

            var result = extractor.TryExtractKeyframes(Guid.NewGuid(), path, out var keyframeData);

            Assert.False(result);
            Assert.Null(keyframeData);
            Assert.Empty(logger.Errors);
        }

        [Fact]
        public void TryExtractKeyframes_NonMkvPath_ReturnsFalse()
        {
            var extractor = new MatroskaKeyframeExtractor(new CapturingLogger());

            Assert.False(extractor.TryExtractKeyframes(Guid.NewGuid(), "/movie.mp4", out var keyframeData));
            Assert.Null(keyframeData);
        }

        private sealed class CapturingLogger : ILogger<MatroskaKeyframeExtractor>
        {
            public List<string> Errors { get; } = new();

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Error)
                {
                    Errors.Add(formatter(state, exception));
                }
            }
        }
    }
}
