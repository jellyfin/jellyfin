using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.LiveTv;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Middleware.Tests;

public class ExceptionMiddlewareTests
{
    [Fact]
    public async Task Invoke_TunerCapacityReached_ReturnsConflictProblem()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        context.Response.Body = body;
        var environment = Mock.Of<IWebHostEnvironment>(e => e.EnvironmentName == Environments.Production);
        var middleware = new ExceptionMiddleware(
            _ => throw new TunerCapacityReachedException(),
            NullLogger<ExceptionMiddleware>.Instance,
            Mock.Of<IServerConfigurationManager>(),
            environment);

        await middleware.Invoke(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType, StringComparison.Ordinal);
        body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("All eligible live TV tuner slots are in use.", problem.RootElement.GetProperty("title").GetString());
        Assert.Equal("TunerCapacityReached", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(StatusCodes.Status409Conflict, problem.RootElement.GetProperty("status").GetInt32());
    }
}
