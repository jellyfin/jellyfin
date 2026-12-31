using System;
using System.Reflection;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// A reference from a type to another type or member.
/// </summary>
/// <param name="Source">The type that holds the reference (nested types are reported as their outermost type).</param>
/// <param name="Target">The referenced type or member.</param>
/// <param name="Via">Where the reference was found, for the failure message.</param>
internal sealed record TypeReference(Type Source, MemberInfo Target, string Via);
