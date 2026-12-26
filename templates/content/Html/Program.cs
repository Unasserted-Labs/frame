using Frame;

var title = typeof(Program).Assembly.GetName().Name!;
var app = FrameDesktop.Create(title);
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var smoke = args.Contains("--smoke");
return app.Run(ui => ui.Open("main", new(title, page, 760, 480), view =>
{
    view.Bind("greet", () => $"Hello from {title} on .NET {Environment.Version}");
    view.Bind("mounted", () =>
    {
        if (smoke) ui.Post(view.Close);
        return null;
    });
}));
