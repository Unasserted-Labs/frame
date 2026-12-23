namespace Frame.Tests;

public class Isolation
{
    [Fact]
    public void CoreDoesNotReferenceAWebHostOrBackend()
    {
        var core = System.Reflection.Assembly.Load("Frame");
        Assert.DoesNotContain(core.GetReferencedAssemblies(), a =>
            a.Name!.Contains("Photino") || a.Name.Contains("AspNetCore"));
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
