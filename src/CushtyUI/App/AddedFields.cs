using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;

namespace CushtyUI;

/// <summary>
/// Finds a field a hot reload added with a value of its own (<c>_name = new()</c>). An object made before the patch
/// has the field but not the value, since a constructor runs once: a page reading it finds null.
/// </summary>
internal static class AddedFields
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Instance
        | BindingFlags.Static;

    /// <summary>The first such field of the types a patch updated, as "MainApp._name", or null.</summary>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2065:UnrecognizedReflectionPattern",
        Justification = "Runs only after a patch, which a trimmed app never takes.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2075:UnrecognizedReflectionPattern",
        Justification = "Runs only after a patch, which a trimmed app never takes.")]
    public static string? In(Type[] updated)
    {
        foreach (Type type in updated)
        {
            // The compiler's own types make their values as they're asked for, and one the patch brought has no
            // objects yet.
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
                || IsAdded(type, TableIndex.TypeDef, type.Module))
            {
                continue;
            }

            ConstructorInfo[] constructors = type.GetConstructors(Declared);
            foreach (FieldInfo field in type.GetFields(Declared))
            {
                if (IsAdded(field, TableIndex.Field, type.Module)
                    && Array.Exists(constructors, constructor => Sets(constructor, field)))
                {
                    return $"{type.Name}.{Named(field)}";
                }
            }
        }

        return null;
    }

    /// <summary>Whether a constructor gives the field a value.</summary>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "Runs only after a patch, which a trimmed app never takes.")]
    internal static bool Sets(ConstructorInfo constructor, FieldInfo field)
    {
        const int Operand = sizeof(int);
        byte store = (byte)(field.IsStatic ? OpCodes.Stsfld : OpCodes.Stfld).Value;
        ReadOnlySpan<byte> code = constructor.GetMethodBody()?.GetILAsByteArray();
        for (int i = 0; i + Operand < code.Length; i++)
        {
            if (code[i] == store
                && BinaryPrimitives.ReadInt32LittleEndian(code[(i + 1)..]) == field.MetadataToken)
            {
                return true;
            }
        }

        return false;
    }

    // Past the rows of the assembly as it was compiled, which its metadata still is after a patch.
    private static unsafe bool IsAdded(MemberInfo member, TableIndex table, Module module)
    {
        if (!module.Assembly.TryGetRawMetadata(out byte* metadata, out int length))
        {
            return false;
        }

        int compiled = new MetadataReader(metadata, length).GetTableRowCount(table);
        return MetadataTokens.GetRowNumber(MetadataTokens.EntityHandle(member.MetadataToken)) > compiled;
    }

    // A property's field is named <Name>k__BackingField.
    private static string Named(FieldInfo field) =>
        field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>')] : field.Name;
}
