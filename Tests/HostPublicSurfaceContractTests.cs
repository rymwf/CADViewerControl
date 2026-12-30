// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using CadViewer3D;
using OpenTK.Wpf;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class HostPublicSurfaceContractTests
{
    private static readonly string[] ForbiddenInternalTypeNames =
    [
        "CadViewer3D.Mathematics.Vec2",
        "CadViewer3D.Mathematics.Vec3",
        "CadViewer3D.Mathematics.Mat4",
        "CadViewer3D.Scene.GeometryPrimitive",
    ];

    [Fact]
    public void ViewerControlInheritsWpfControlAndNotGlWpfControl()
    {
        var viewerType = typeof(ViewerControl);
        Assert.Equal(typeof(Control), viewerType.BaseType);
        Assert.False(typeof(GLWpfControl).IsAssignableFrom(viewerType));
        Assert.True(typeof(IDisposable).IsAssignableFrom(viewerType));
    }

    [Fact]
    public void ExportedTypesDoNotLeakOpenTkOrInternalMathAndPrimitiveTypes()
    {
        var assembly = typeof(ViewerControl).Assembly;
        var exportedTypes = assembly.GetExportedTypes();

        foreach (var type in exportedTypes)
        {
            Assert.DoesNotContain(type.FullName ?? string.Empty, ForbiddenInternalTypeNames);
            AssertTypeIsClean(type.BaseType, $"{type.FullName}.BaseType");
            foreach (var iface in type.GetInterfaces())
                AssertTypeIsClean(iface, $"{type.FullName} : {iface.FullName}");

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var field in type.GetFields(flags))
                AssertTypeIsClean(field.FieldType, $"{type.FullName}.{field.Name}");
            foreach (var prop in type.GetProperties(flags))
                AssertTypeIsClean(prop.PropertyType, $"{type.FullName}.{prop.Name}");
            foreach (var ev in type.GetEvents(flags))
                AssertTypeIsClean(ev.EventHandlerType, $"{type.FullName}.{ev.Name}");
            foreach (var ctor in type.GetConstructors(flags))
            {
                foreach (var param in ctor.GetParameters())
                    AssertTypeIsClean(param.ParameterType, $"{type.FullName}..ctor({param.Name})");
            }
            foreach (var method in type.GetMethods(flags))
            {
                AssertTypeIsClean(method.ReturnType, $"{type.FullName}.{method.Name}:return");
                foreach (var param in method.GetParameters())
                    AssertTypeIsClean(param.ParameterType, $"{type.FullName}.{method.Name}({param.Name})");
            }
        }
    }

    [Fact]
    public void DefaultTemplateHostsAndDisposesComposedGlControlOnSta()
    {
        RunOnSta(() =>
        {
            var themeInfo = typeof(ViewerControl).Assembly.GetCustomAttribute<ThemeInfoAttribute>();
            Assert.NotNull(themeInfo);
            Assert.Equal(ResourceDictionaryLocation.SourceAssembly, themeInfo!.GenericDictionaryLocation);

            // Register the pack:// URI scheme in headless xUnit processes without an Application instance.
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;

            var viewer = new ViewerControl();
            var defaultStyleKeyProperty = (DependencyProperty)typeof(FrameworkElement)
                .GetField("DefaultStyleKeyProperty", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null)!;
            Assert.Equal(typeof(ViewerControl), viewer.GetValue(defaultStyleKeyProperty));
            var genericDictionary = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/CADViewerControl;component/Themes/Generic.xaml", UriKind.Absolute)
            };
            var defaultStyle = Assert.IsType<Style>(genericDictionary[typeof(ViewerControl)]);
            viewer.Style = defaultStyle;
            Assert.True(viewer.ApplyTemplate());

            var hostField = typeof(ViewerControl).GetField("viewportHost", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var glField = typeof(ViewerControl).GetField("glControl", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var ensureGl = typeof(ViewerControl).GetMethod("EnsureGlControl", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var host = Assert.IsType<Border>(hostField.GetValue(viewer));
            Assert.Null(host.Child);

            var gl = Assert.IsType<GLWpfControl>(ensureGl.Invoke(viewer, null));
            Assert.Same(gl, host.Child);

            viewer.Dispose();
            Assert.Null(host.Child);
            Assert.Null(glField.GetValue(viewer));
        });
    }

    private static void AssertTypeIsClean(Type? type, string member)
    {
        if (type == null)
            return;
        if (type.IsByRef || type.IsPointer || type.IsArray)
        {
            AssertTypeIsClean(type.GetElementType(), member);
            return;
        }
        Assert.False(
            type.Namespace != null && (type.Namespace == "OpenTK" || type.Namespace.StartsWith("OpenTK.", StringComparison.Ordinal)),
            $"Public member '{member}' leaks OpenTK type '{type.FullName}'.");
        Assert.False(
            type.Namespace != null && (type.Namespace == "PDFtoImage" || type.Namespace.StartsWith("PDFtoImage.", StringComparison.Ordinal) ||
                                       type.Namespace == "SkiaSharp" || type.Namespace.StartsWith("SkiaSharp.", StringComparison.Ordinal)),
            $"Public member '{member}' leaks optional PDF backend type '{type.FullName}'.");
        Assert.False(
            ForbiddenInternalTypeNames.Contains(type.FullName),
            $"Public member '{member}' leaks internal type '{type.FullName}'.");
        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
                AssertTypeIsClean(arg, member);
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { exception = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
