namespace Frame.Tests;

public class Isolation
{
    [Theory]
    [InlineData(typeof(FrameApp))]
    [InlineData(typeof(FrameTray))]
    [InlineData(typeof(NativeDispatcher), "Frame")]
    [InlineData(typeof(DesktopHosting), "Frame")]
    [InlineData(typeof(FrameDesktop), "Frame", "Frame.Tray", "Frame.Native")]
    public void PackagesOnlyDependOnTheirOwnLayer(Type entry, params string[] allowed)
    {
        var references = entry.Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();
        Assert.DoesNotContain(references, name => name.Contains("Photino", StringComparison.OrdinalIgnoreCase));
        if (entry != typeof(DesktopHosting))
            Assert.DoesNotContain(references, name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        foreach (var name in references.Where(name => name == "Frame" || name.StartsWith("Frame.", StringComparison.Ordinal)))
            Assert.Contains(name, allowed);
    }

    [Fact]
    public void FactoryUsesOnlyFrameworkTypes()
    {
        var create = typeof(FrameDesktop).GetMethod("Create")!;
        Assert.Equal(typeof(FrameApp), create.ReturnType);
        Assert.Equal([typeof(string), typeof(bool), typeof(bool)], create.GetParameters().Select(p => p.ParameterType));
        Assert.Throws<ArgumentException>(() => FrameDesktop.Create(" "));
        Assert.DoesNotContain(typeof(FrameDesktop).Assembly.ExportedTypes, t => t.Namespace != "Frame");
    }
}
