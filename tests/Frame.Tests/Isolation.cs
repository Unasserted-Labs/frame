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
}
