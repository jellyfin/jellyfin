using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// Reads the members and types a method body refers to, straight from its IL.
/// </summary>
/// <remarks>
/// Only operands that carry a metadata token are resolved (method, field, type and member tokens).
/// That is enough to see every call, field access, object creation, cast and <c>typeof</c>.
/// </remarks>
internal static class IlReferenceReader
{
    private static readonly OpCode[] _oneByteOpCodes = new OpCode[0x100];
    private static readonly OpCode[] _twoByteOpCodes = new OpCode[0x100];

    static IlReferenceReader()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode)
            {
                continue;
            }

            var value = unchecked((ushort)opCode.Value);
            if (opCode.Size == 1)
            {
                _oneByteOpCodes[value] = opCode;
            }
            else
            {
                _twoByteOpCodes[value & 0xFF] = opCode;
            }
        }
    }

    /// <summary>
    /// Gets the members and types referenced by the body of a method or constructor.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <returns>The referenced members (<see cref="MethodBase"/>, <see cref="FieldInfo"/>) and types.</returns>
    public static IEnumerable<MemberInfo> GetReferences(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        var typeArguments = method.DeclaringType is { IsGenericType: true } declaringType ? declaringType.GetGenericArguments() : null;
        var methodArguments = method is MethodInfo { IsGenericMethod: true } || method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;

        var position = 0;
        while (position < il.Length)
        {
            OpCode opCode;
            var code = il[position++];
            if (code == 0xFE)
            {
                opCode = _twoByteOpCodes[il[position++]];
            }
            else
            {
                opCode = _oneByteOpCodes[code];
            }

            switch (opCode.OperandType)
            {
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    var token = BitConverter.ToInt32(il, position);
                    position += 4;
                    var member = Resolve(method.Module, token, typeArguments, methodArguments);
                    if (member is not null)
                    {
                        yield return member;
                    }

                    break;
                case OperandType.InlineSwitch:
                    var count = BitConverter.ToInt32(il, position);
                    position += 4 + (count * 4);
                    break;
                default:
                    position += GetOperandSize(opCode.OperandType);
                    break;
            }
        }
    }

    private static MemberInfo? Resolve(Module module, int token, Type[]? typeArguments, Type[]? methodArguments)
    {
        try
        {
            return module.ResolveMember(token, typeArguments, methodArguments);
        }
        catch (ArgumentException)
        {
            // A token that needs a generic context we cannot supply. Retry without one; the open member still names the target.
            try
            {
                return module.ResolveMember(token);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }

    private static int GetOperandSize(OperandType operandType) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        _ => 4
    };

    /// <summary>
    /// Gets a value indicating whether the reader knows every opcode. Used as a self-check.
    /// </summary>
    /// <returns><c>true</c> if the opcode tables were filled.</returns>
    public static bool IsInitialized() => _oneByteOpCodes.Any(o => o == OpCodes.Call) && _twoByteOpCodes.Any(o => o == OpCodes.Ldftn);
}
