namespace Frame.Tests;

public class DesktopNameTests
{
    [Fact]
    public void EmbeddedNullCannotTruncateTheNativeName() =>
        Assert.Throws<ArgumentException>("name", () => FrameDesktop.Create("Editor\0Backup"));

    [Theory]
    [InlineData("Editor: Preview")]
    [InlineData("A/B")]
    [InlineData("Editor\tPreview")]
    [InlineData("A\\B")]
    [InlineData("Editor.")]
    [InlineData("Editor ")]
    public void WindowsProfileErrorsSurfaceBeforeStartingTheLoop(string name)
    {
        if (OperatingSystem.IsWindows())
            Assert.Throws<ArgumentException>("name", () => FrameDesktop.Create(name));
        else
            Assert.NotNull(FrameDesktop.Create(name));
    }

    [Fact]
    public void DisplayNamesMayContainSpacesAndUnicode() =>
        Assert.NotNull(FrameDesktop.Create("Éditeur 1.0"));
}
