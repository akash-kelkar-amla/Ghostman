using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Ghostman.Core.Models;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Architecture & Package Isolation verification (ADR 0027, ADR 0032, ADR 0058):
/// Asserts that Ghostman.Core and Ghostman.Presentation maintain ZERO references
/// to Avalonia, WPF, or third-party UI packages in their project files and compiled assemblies.
/// </summary>
public class PackageIsolationTests
{
    static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Ghostman.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new InvalidOperationException("Could not locate Ghostman.slnx root from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Ghostman_Core_csproj_has_zero_ui_package_or_project_references()
    {
        var repoRoot = FindRepoRoot();
        var coreCsproj = Path.Combine(repoRoot, "src", "Ghostman.Core", "Ghostman.Core.csproj");
        Assert.True(File.Exists(coreCsproj), $"Expected {coreCsproj} to exist");

        var doc = XDocument.Load(coreCsproj);

        // Package references: exactly Jint (ADR 0035), the gRPC packages (ADR 0080) and the GraphQL parser (ADR 0094)
        var packageRefs = doc.Descendants("PackageReference")
            .Select(x => x.Attribute("Include")?.Value ?? "")
            .ToList();
        Assert.Equal(new[] { "Google.Protobuf", "GraphQL-Parser", "Grpc.Net.Client", "Grpc.Reflection", "Jint" }, packageRefs.Order());

        Assert.All(packageRefs, pkg =>
        {
            Assert.DoesNotContain("Avalonia", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Presentation", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("WPF", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("WindowsBase", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("System.Windows", pkg, StringComparison.OrdinalIgnoreCase);
        });

        // Project references: Core must have ZERO project references
        var projRefs = doc.Descendants("ProjectReference")
            .Select(x => x.Attribute("Include")?.Value ?? "")
            .ToList();
        Assert.Empty(projRefs);
    }

    [Fact]
    public void Ghostman_Presentation_csproj_has_zero_ui_package_or_project_references()
    {
        var repoRoot = FindRepoRoot();
        var presCsproj = Path.Combine(repoRoot, "src", "Ghostman.Presentation", "Ghostman.Presentation.csproj");
        Assert.True(File.Exists(presCsproj), $"Expected {presCsproj} to exist");

        var doc = XDocument.Load(presCsproj);

        // Package references: only CommunityToolkit.Mvvm allowed per ADR 0032
        var packageRefs = doc.Descendants("PackageReference")
            .Select(x => x.Attribute("Include")?.Value ?? "")
            .ToList();

        Assert.All(packageRefs, pkg =>
        {
            Assert.DoesNotContain("Avalonia", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PresentationFramework", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PresentationCore", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("WPF", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("WindowsBase", pkg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("System.Windows", pkg, StringComparison.OrdinalIgnoreCase);
        });

        // Project references: Presentation must only reference Ghostman.Core
        var projRefs = doc.Descendants("ProjectReference")
            .Select(x => x.Attribute("Include")?.Value ?? "")
            .ToList();

        Assert.Single(projRefs);
        Assert.Contains("Ghostman.Core.csproj", projRefs[0]);
    }

    [Fact]
    public void Ghostman_Core_assembly_has_zero_references_to_ui_assemblies()
    {
        var coreAssembly = typeof(AppData).Assembly;
        var referencedAssemblies = coreAssembly.GetReferencedAssemblies();

        var forbiddenTokens = new[]
        {
            "Avalonia",
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Windows.Forms",
            "System.Windows.Controls"
        };

        foreach (var refName in referencedAssemblies)
        {
            foreach (var forbidden in forbiddenTokens)
            {
                Assert.False(
                    refName.Name?.Contains(forbidden, StringComparison.OrdinalIgnoreCase) ?? false,
                    $"Ghostman.Core must not reference {refName.Name} (violates isolation of {forbidden})");
            }
        }
    }

    [Fact]
    public void Ghostman_Presentation_assembly_has_zero_references_to_ui_assemblies()
    {
        var presAssembly = typeof(MainViewModel).Assembly;
        var referencedAssemblies = presAssembly.GetReferencedAssemblies();

        var forbiddenTokens = new[]
        {
            "Avalonia",
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Windows.Forms",
            "System.Windows.Controls"
        };

        foreach (var refName in referencedAssemblies)
        {
            foreach (var forbidden in forbiddenTokens)
            {
                Assert.False(
                    refName.Name?.Contains(forbidden, StringComparison.OrdinalIgnoreCase) ?? false,
                    $"Ghostman.Presentation must not reference {refName.Name} (violates isolation of {forbidden})");
            }
        }
    }

    [Fact]
    public void Ghostman_Core_and_Presentation_types_do_not_depend_on_ui_types()
    {
        var coreAssembly = typeof(AppData).Assembly;
        var presAssembly = typeof(MainViewModel).Assembly;

        foreach (var type in coreAssembly.GetTypes().Concat(presAssembly.GetTypes()))
        {
            var baseType = type.BaseType;
            while (baseType != null)
            {
                var ns = baseType.Namespace ?? "";
                Assert.False(ns.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase),
                    $"{type.FullName} inherits from Avalonia type {baseType.FullName}");
                Assert.False(ns.StartsWith("System.Windows", StringComparison.OrdinalIgnoreCase),
                    $"{type.FullName} inherits from WPF type {baseType.FullName}");
                baseType = baseType.BaseType;
            }
        }
    }
}
