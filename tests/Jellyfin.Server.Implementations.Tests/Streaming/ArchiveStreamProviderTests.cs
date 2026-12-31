using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Streaming;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Streaming;

public sealed class ArchiveStreamProviderTests : IDisposable
{
    private readonly ArchiveStreamProvider _provider = new(NullLogger<ArchiveStreamProvider>.Instance);
    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-cbz-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    [Theory]
    [InlineData("/books/a.epub", DlnaProfileType.Book, "cbz", MediaStreamProtocol.http, PlayMethod.Transcode, false)]
    [InlineData("/books/a.pdf", DlnaProfileType.Video, "cbz", MediaStreamProtocol.http, PlayMethod.Transcode, false)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "cbz", MediaStreamProtocol.http, PlayMethod.Transcode, true)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "cbt", MediaStreamProtocol.http, PlayMethod.Transcode, true)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "CBT", MediaStreamProtocol.http, PlayMethod.Transcode, true)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "zip", MediaStreamProtocol.http, PlayMethod.Transcode, false)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "cbz", MediaStreamProtocol.hls, PlayMethod.Transcode, false)]
    [InlineData("/books/a.pdf", DlnaProfileType.Book, "cbz", MediaStreamProtocol.http, PlayMethod.DirectStream, false)]
    public void Supports_OnlyPdfToProgressiveCbzOrCbtTranscode(string path, DlnaProfileType type, string container, MediaStreamProtocol protocol, PlayMethod playMethod, bool expected)
    {
        var item = new Book { Path = path };
        var profile = new TranscodingProfile { Type = type, Container = container, Protocol = protocol };

        Assert.Equal(expected, _provider.Supports(item, profile, playMethod));
    }

    [Fact]
    public async Task Stream_EmptyPath_ThrowsFileNotFound()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => _provider.OpenStreamAsync(new MediaSourceInfo(), Guid.NewGuid(), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Stream_CorruptPdf_FailsInsteadOfHanging()
    {
        var path = Path.Combine(_directory, "corrupt.pdf");
        File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes("%PDF-1.4\n"), .. RandomNumberGenerator.GetBytes(4096)]);

        await using var stream = await _provider.OpenStreamAsync(new MediaSourceInfo { Path = path }, Guid.NewGuid(), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => stream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Stream_MissingFile_FailsInsteadOfHanging()
    {
        var path = Path.Combine(_directory, "missing.pdf");

        await using var stream = await _provider.OpenStreamAsync(new MediaSourceInfo { Path = path }, Guid.NewGuid(), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => stream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
    }
}
