using System;

namespace Jellyfin.Scanner.Placeholders;

/// <summary>
/// Marks a stand-in implementation that <see cref="ScannerServiceCollectionExtensions.AddScanner"/> registers
/// only while no real implementation of the same service exists in the scanner assembly.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ScannerPlaceholderAttribute : Attribute
{
}
