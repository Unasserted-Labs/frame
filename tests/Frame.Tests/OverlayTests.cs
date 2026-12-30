using Frame.Overlay;

namespace Frame.Tests;

public class OverlayTests
{
    private static readonly Uri Local = new("http://127.0.0.1:4000/");

    [Fact]
    public void Overlay_has_no_renderer_or_frontend_dependency()
    {
        var references = typeof(FrameOverlay).Assembly.GetReferencedAssemblies();
        Assert.All(references, name => Assert.True(name.Name is "Frame" or "Frame.Native" ||
            name.Name!.StartsWith("System.", StringComparison.Ordinal), name.FullName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("partial\0profile")]
    public void Reject_invalid_profile_names(string name) =>
        Assert.Throws<ArgumentException>(() => FrameOverlay.Create(name));

    [Theory]
    [InlineData(0, 0, 0, 100, 100)]
    [InlineData(1, -1, 0, 100, 100)]
    [InlineData(1, 0, -1, 100, 100)]
    [InlineData(1, 0, 0, 0, 100)]
    [InlineData(1, 0, 0, 100, -1)]
    public void Invalid_geometry_never_enters_native_code(int owner, int x, int y, int width, int height)
    {
        var app = FrameOverlay.Create("Tests");
        Assert.Throws<ArgumentOutOfRangeException>(() => app.Attach("test", owner, Local, width, height, x, y));
    }

    [Fact]
    public void Unsupported_provider_cannot_silently_create_a_regular_window()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(app =>
            Assert.Throws<PlatformNotSupportedException>(() => app.Attach("test", 1, Local, 100, 100)));
        Assert.Empty(backend.Windows);
    }
}
