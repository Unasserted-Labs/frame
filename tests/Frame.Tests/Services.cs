namespace Frame.Tests;

public class Services
{
    [Theory]
    [InlineData("file:///tmp/file")]
    [InlineData("https://user@invalid.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://invalid.example")]
    public void InvalidOrRejectedLinksAreNeverLaunched(string raw) =>
        Assert.False(SystemBrowser.TryOpen(new(raw), _ => false));

    [Fact]
    public void CancelAndUnsupportedAreDistinct()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(app =>
        {
            var w = app.Open("id", new("Demo", new("http://127.0.0.1")));
            Assert.Throws<NotSupportedException>(() => app.Notify("Test", "Text"));
            Assert.Throws<NotSupportedException>(() => w.Choose(Picker.File));
            backend.Features |= Features.Dialogs;
            Assert.Null(w.Choose(Picker.File));
            Assert.Null(w.Choose(Picker.Folder));
        });
    }
}
