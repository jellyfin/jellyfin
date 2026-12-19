using Xunit;

namespace Jellyfin.Server.Integration.Tests.Scanner;

public sealed class NewScannerEntryPointTests(ScannedServer server) : EntryPointTests<ScannedServer>(server, true), IClassFixture<ScannedServer>;
