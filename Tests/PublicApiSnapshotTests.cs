// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Text;
using CadViewer3D;
using CadViewer3D.PdfUnderlay;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class PublicApiSnapshotTests
{
    [Fact]
    public void PublicApiMatchesApprovedSnapshot()
    {
        var actual = BuildSnapshot(
            typeof(CadViewer3D.CADViewerControl).Assembly,
            typeof(PdfUnderlaySupport).Assembly);

        var repoRoot = LocateRepositoryRoot();
        var approvedPath = Path.Combine(repoRoot, "Tests", "PublicApi.Approved.txt");

        if (string.Equals(Environment.GetEnvironmentVariable("CADVIEWER_UPDATE_PUBLIC_API"), "1", StringComparison.Ordinal))
        {
            File.WriteAllText(approvedPath, actual, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        Assert.True(File.Exists(approvedPath), $"Approved public API snapshot not found at '{approvedPath}'.");
        var expected = NormalizeLineEndings(File.ReadAllText(approvedPath, Encoding.UTF8));
        Assert.Equal(expected, NormalizeLineEndings(actual));
    }

    private static string BuildSnapshot(params Assembly[] assemblies)
    {
        var sb = new StringBuilder();
        foreach (var assembly in assemblies.OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
        {
            sb.Append("== ").Append(assembly.GetName().Name).AppendLine(" ==");
            foreach (var type in assembly.GetExportedTypes()
                         .Where(t => !string.Equals(t.Namespace, "XamlGeneratedNamespace", StringComparison.Ordinal))
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                sb.AppendLine(FormatTypeHeader(type));
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

                foreach (var ctor in type.GetConstructors(flags)
                             .Where(c => c.IsPublic || c.IsFamily || c.IsFamilyOrAssembly)
                             .OrderBy(c => FormatConstructor(c), StringComparer.Ordinal))
                {
                    sb.Append("  ").AppendLine(FormatConstructor(ctor));
                }

                foreach (var field in type.GetFields(flags)
                             .Where(f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly)
                             .Where(f => !f.IsSpecialName)
                             .OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    sb.Append("  ").AppendLine(FormatField(field));
                }

                foreach (var prop in type.GetProperties(flags)
                             .Where(IsAccessibleProperty)
                             .Where(p => !(IsRecordType(type) && p.Name == "EqualityContract"))
                             .OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    sb.Append("  ").AppendLine(FormatProperty(prop));
                }

                foreach (var ev in type.GetEvents(flags)
                             .Where(IsAccessibleEvent)
                             .OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    sb.Append("  event ").Append(FormatTypeName(ev.EventHandlerType!)).Append(' ').AppendLine(ev.Name);
                }

                foreach (var method in type.GetMethods(flags)
                             .Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)
                             .Where(m => !m.IsSpecialName)
                             .Where(m => !(IsRecordType(type) && m.Name is "<Clone>$" or "PrintMembers"))
                             .OrderBy(m => FormatMethod(m), StringComparer.Ordinal))
                {
                    sb.Append("  ").AppendLine(FormatMethod(method));
                }
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static bool IsRecordType(Type type) =>
        type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) != null;

    private static bool IsAccessibleProperty(PropertyInfo prop)
    {
        var getter = prop.GetGetMethod(nonPublic: true);
        var setter = prop.GetSetMethod(nonPublic: true);
        return (getter != null && (getter.IsPublic || getter.IsFamily || getter.IsFamilyOrAssembly)) ||
               (setter != null && (setter.IsPublic || setter.IsFamily || setter.IsFamilyOrAssembly));
    }

    private static bool IsAccessibleEvent(EventInfo ev)
    {
        var add = ev.GetAddMethod(nonPublic: true);
        return add != null && (add.IsPublic || add.IsFamily || add.IsFamilyOrAssembly);
    }

    private static string FormatTypeHeader(Type type)
    {
        var kind = type.IsInterface ? "interface"
            : type.IsEnum ? "enum"
            : type.IsValueType ? "struct"
            : type.IsAbstract && type.IsSealed ? "static class"
            : type.IsAbstract ? "abstract class"
            : type.IsSealed ? "sealed class"
            : "class";

        var suffix = string.Empty;
        if (!type.IsEnum && !type.IsValueType && type.BaseType != null && type.BaseType != typeof(object))
            suffix = $" : {FormatTypeName(type.BaseType)}";
        var interfaces = type.GetInterfaces().OrderBy(i => i.FullName, StringComparer.Ordinal).ToArray();
        if (interfaces.Length > 0 && !type.IsEnum)
        {
            var ifaceList = string.Join(", ", interfaces.Select(FormatTypeName));
            suffix = string.IsNullOrEmpty(suffix) ? $" : {ifaceList}" : $"{suffix}, {ifaceList}";
        }
        return $"{kind} {type.FullName}{suffix}";
    }

    private static string FormatConstructor(ConstructorInfo ctor) =>
        $"{(ctor.IsPublic ? "public" : "protected")} .ctor({FormatParameters(ctor.GetParameters())})";

    private static string FormatField(FieldInfo field)
    {
        if (field.DeclaringType?.IsEnum == true)
            return $"{field.Name} = {Convert.ToInt64(field.GetRawConstantValue())}";
        var access = field.IsPublic ? "public" : "protected";
        var modifiers = field.IsLiteral ? "const "
            : field.IsStatic && field.IsInitOnly ? "static readonly "
            : field.IsStatic ? "static "
            : field.IsInitOnly ? "readonly "
            : string.Empty;
        return $"{access} {modifiers}{FormatTypeName(field.FieldType)} {field.Name}";
    }

    private static string FormatProperty(PropertyInfo prop)
    {
        var getter = prop.GetGetMethod(nonPublic: true);
        var setter = prop.GetSetMethod(nonPublic: true);
        var isStatic = (getter ?? setter)?.IsStatic == true;
        var access = ((getter?.IsPublic == true) || (setter?.IsPublic == true)) ? "public" : "protected";
        var parts = new List<string>();
        if (getter != null && (getter.IsPublic || getter.IsFamily || getter.IsFamilyOrAssembly))
            parts.Add(getter.IsPublic ? "get;" : "protected get;");
        if (setter != null && (setter.IsPublic || setter.IsFamily || setter.IsFamilyOrAssembly))
            parts.Add(setter.IsPublic ? "set;" : "protected set;");
        return $"{access} {(isStatic ? "static " : string.Empty)}{FormatTypeName(prop.PropertyType)} {prop.Name} {{ {string.Join(" ", parts)} }}";
    }

    private static string FormatMethod(MethodInfo method)
    {
        var access = method.IsPublic ? "public" : "protected";
        var staticMod = method.IsStatic ? "static " : string.Empty;
        var genericArgs = method.IsGenericMethodDefinition
            ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>"
            : string.Empty;
        return $"{access} {staticMod}{FormatTypeName(method.ReturnType)} {method.Name}{genericArgs}({FormatParameters(method.GetParameters())})";
    }

    private static string FormatParameters(ParameterInfo[] parameters) =>
        string.Join(", ", parameters.Select(p =>
        {
            var prefix = p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : string.Empty;
            var typeName = FormatTypeName(p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType);
            return $"{prefix}{typeName} {p.Name}";
        }));

    private static string FormatTypeName(Type type)
    {
        if (type.IsGenericParameter)
            return type.Name;
        if (type.IsArray)
            return $"{FormatTypeName(type.GetElementType()!)}[]";
        if (type.IsGenericType)
        {
            var baseName = type.FullName ?? type.Name;
            var tick = baseName.IndexOf('`');
            if (tick >= 0)
                baseName = baseName[..tick];
            var args = string.Join(", ", type.GetGenericArguments().Select(FormatTypeName));
            return $"{baseName}<{args}>";
        }
        return type.FullName ?? type.Name;
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CADViewerControl.slnf")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing CADViewerControl.slnf.");
    }
}
