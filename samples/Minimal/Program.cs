using Frame;

var app = new FrameApp(new SystemWebView("FrameDemo"));
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var loaded = false;
var code = app.Run(ui => ui.Open("main", new("FRAME", page), window =>
{
    window.Ready += () =>
    {
        loaded = true;
        Console.WriteLine("Local asset ready");
        if (args.Contains("--smoke")) ui.Post(window.Close);
    };
}));
return loaded ? code : 1;
