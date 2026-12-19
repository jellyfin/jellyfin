using Xunit;

namespace Jellyfin.Server.Integration.Tests.Scanner;

public sealed class LegacyScannerEntryPointTests(LegacyScannedServer server) : EntryPointTests<LegacyScannedServer>(server, false), IClassFixture<LegacyScannedServer>;
