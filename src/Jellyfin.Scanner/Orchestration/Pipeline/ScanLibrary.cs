using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// A library and what of it is scanned.
/// </summary>
/// <param name="Id">The ID of the library.</param>
/// <param name="Name">The name, for the log.</param>
/// <param name="Roots">The roots, or the parts of them.</param>
internal sealed record ScanLibrary(Guid Id, string Name, IReadOnlyList<LibraryScanRoot> Roots);
