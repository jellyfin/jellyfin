namespace Jellyfin.Scanner.Tests.Parity;

/// <summary>
/// What happens to a library before the results are compared.
/// </summary>
public enum ParityScenario
{
    /// <summary>
    /// The library is scanned for the first time.
    /// </summary>
    NewLibrary,

    /// <summary>
    /// Nothing changes before the second scan.
    /// </summary>
    SecondScan,

    /// <summary>
    /// Files are added before the second scan.
    /// </summary>
    AddedFiles,

    /// <summary>
    /// Files are deleted before the second scan.
    /// </summary>
    RemovedFiles
}
