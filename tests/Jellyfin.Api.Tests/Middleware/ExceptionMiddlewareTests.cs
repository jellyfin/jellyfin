using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Api.Middleware.Tests
{
    public static class ExceptionMiddlewareTests
    {
        [Fact]
        public static async Task BadHttpRequestException_ReturnsBadRequest()
        {
            var context = CreateContext();
            var middleware = CreateMiddleware(_ => throw new BadHttpRequestException("Unexpected end of request content.", StatusCodes.Status400BadRequest));

            await middleware.Invoke(context);

            Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        }

        [Fact]
        public static async Task BadHttpRequestException_IsNotLoggedAsError()
        {
            var context = CreateContext();
            var logger = new RecordingLogger();
            var middleware = CreateMiddleware(_ => throw new BadHttpRequestException("Unexpected end of request content.", StatusCodes.Status400BadRequest), logger);

            await middleware.Invoke(context);

            Assert.DoesNotContain(LogLevel.Error, logger.Levels);
        }

        [Fact]
        public static async Task OtherException_StillReturnsInternalServerError()
        {
            var context = CreateContext();
            var middleware = CreateMiddleware(_ => throw new InvalidOperationException("boom"));

            await middleware.Invoke(context);

            Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        }

        private static DefaultHttpContext CreateContext()
        {
            var context = new DefaultHttpContext
            {
                Request =
                {
                    Method = "POST",
                    Path = "/Sessions/Playing/Progress"
                }
            };
            context.Response.Body = new MemoryStream();
            return context;
        }

        private static ExceptionMiddleware CreateMiddleware(RequestDelegate next, RecordingLogger? logger = null)
        {
            return new ExceptionMiddleware(
                next,
                logger ?? new RecordingLogger(),
                new Mock<IServerConfigurationManager>().Object,
                new Mock<IWebHostEnvironment>().Object);
        }

        private sealed class RecordingLogger : ILogger<ExceptionMiddleware>
        {
            private readonly List<LogLevel> _levels = [];

            public IReadOnlyList<LogLevel> Levels => _levels;

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _levels.Add(logLevel);
        }
    }
}
