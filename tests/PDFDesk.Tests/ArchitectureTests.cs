using PDFDesk.Core.Commands;

namespace PDFDesk.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void CoreAssembly_ShouldNotReferenceUiOrNativeEngineAssemblies()
    {
        var coreAssembly = typeof(CommandHistory).Assembly;
        var referencedNames = coreAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("SkiaSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("PDFium", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.Equals("PDFDesk.Engines", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.Equals("PDFDesk.Desktop", StringComparison.OrdinalIgnoreCase));
    }
}
