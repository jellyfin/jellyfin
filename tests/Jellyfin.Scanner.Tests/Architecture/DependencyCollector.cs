using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// Collects everything a type depends on: its signatures (base type, interfaces, fields, properties, method and
/// constructor parameters) and the members its method bodies use. Nested types, which include compiler-generated
/// lambda closures and async state machines, are attributed to the type that declares them.
/// </summary>
internal static class DependencyCollector
{
    private const BindingFlags DeclaredMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Gets the references of a type and of all its nested types.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The references.</returns>
    public static IEnumerable<TypeReference> GetReferences(Type type)
        => GetReferences(type, type);

    private static IEnumerable<TypeReference> GetReferences(Type owner, Type type)
    {
        foreach (var t in Expand(type.BaseType))
        {
            yield return new TypeReference(owner, t, $"base type of {type.Name}");
        }

        foreach (var t in type.GetInterfaces().SelectMany(Expand))
        {
            yield return new TypeReference(owner, t, $"interface of {type.Name}");
        }

        foreach (var field in type.GetFields(DeclaredMembers))
        {
            foreach (var t in Expand(field.FieldType))
            {
                yield return new TypeReference(owner, t, $"field {type.Name}.{field.Name}");
            }
        }

        foreach (var property in type.GetProperties(DeclaredMembers))
        {
            foreach (var t in Expand(property.PropertyType))
            {
                yield return new TypeReference(owner, t, $"property {type.Name}.{property.Name}");
            }
        }

        var methods = type.GetMethods(DeclaredMembers).Cast<MethodBase>().Concat(type.GetConstructors(DeclaredMembers));
        foreach (var method in methods)
        {
            var signature = method.GetParameters().Select(p => p.ParameterType);
            if (method is MethodInfo methodInfo)
            {
                signature = signature.Append(methodInfo.ReturnType);
            }

            foreach (var t in signature.SelectMany(Expand))
            {
                yield return new TypeReference(owner, t, $"signature of {type.Name}.{method.Name}");
            }

            foreach (var member in IlReferenceReader.GetReferences(method))
            {
                yield return new TypeReference(owner, member, $"body of {type.Name}.{method.Name}");

                var memberTypes = member switch
                {
                    Type t => Expand(t),
                    FieldInfo f => Expand(f.FieldType),
                    MethodBase m => Expand(m.DeclaringType),
                    _ => []
                };

                foreach (var t in memberTypes)
                {
                    yield return new TypeReference(owner, t, $"body of {type.Name}.{method.Name}");
                }
            }
        }

        foreach (var nested in type.GetNestedTypes(DeclaredMembers))
        {
            foreach (var reference in GetReferences(owner, nested))
            {
                yield return reference;
            }
        }
    }

    /// <summary>
    /// Expands a type into itself, its generic definition, its generic arguments and its element type, recursively.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The expanded types.</returns>
    private static IEnumerable<Type> Expand(Type? type)
    {
        if (type is null || type.IsGenericParameter)
        {
            yield break;
        }

        if (type.HasElementType)
        {
            foreach (var t in Expand(type.GetElementType()))
            {
                yield return t;
            }

            yield break;
        }

        yield return type;

        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            yield return type.GetGenericTypeDefinition();
            foreach (var t in type.GetGenericArguments().SelectMany(Expand))
            {
                yield return t;
            }
        }
    }
}
