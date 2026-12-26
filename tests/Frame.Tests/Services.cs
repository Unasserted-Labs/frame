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
            Assert.Throws<NotSupportedException>(() => w.ChooseSaveFile());
            backend.Features |= Features.SaveFile;
            Assert.Null(w.ChooseSaveFile());
        });
    }

    [Fact]
    public void SaveAsSuggestsJustANameAndReturnsTheUsersDestination()
    {
        var backend = new Backend();
        backend.Features |= Features.SaveFile;
        new FrameApp(backend).Run(app =>
        {
            var window = app.Open("id", new("Demo", new("http://127.0.0.1")));
            var destination = Path.Combine(Path.GetTempPath(), "Chosen name.txt");
            backend.Windows.Single().OnSaveFile = name =>
            {
                Assert.Equal("Résumé 文書.txt", name);
                return destination;
            };
            Assert.Equal(destination, window.ChooseSaveFile("Résumé 文書.txt"));
            backend.Windows.Single().OnSaveFile = _ =>
            {
                window.Close();
                return destination;
            };
            Assert.Null(window.ChooseSaveFile());
            Assert.Throws<ObjectDisposedException>(() => window.ChooseSaveFile());
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("note.")]
    [InlineData("note ")]
    [InlineData("../notes.txt")]
    [InlineData(@"C:\notes.txt")]
    [InlineData("notes.txt:stream")]
    [InlineData("name\0other")]
    [InlineData("note\n.txt")]
    [InlineData("*.txt")]
    public void InvalidSaveNamesNeverReachThePicker(string name)
    {
        var backend = new Backend();
        backend.Features |= Features.SaveFile;
        new FrameApp(backend).Run(app =>
        {
            var window = app.Open("id", new("Demo", new("http://127.0.0.1")));
            backend.Windows.Single().OnSaveFile = _ => throw new InvalidOperationException();
            Assert.Throws<ArgumentException>(() => window.ChooseSaveFile(name));
        });
    }
}
