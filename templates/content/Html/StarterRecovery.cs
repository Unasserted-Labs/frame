using Frame;

// A policy for this single-window app. Keep the native prompt usable even if
// the web runtime is absent or the page cannot run any JavaScript.
internal sealed class StarterRecovery(string title, bool smoke)
{
    private bool mounted, failed, retried;
    internal bool Failed => failed || smoke && !mounted;

    internal void Configure(FrameApp ui, FrameWindow view)
    {
        view.Bind("mounted", () =>
        {
            view.MarkFrontendReady();
            mounted = true;
            failed = false;
            if (smoke) ui.Post(view.Close);
            return "ok";
        });

        void ShowExit(string message)
        {
            ui.Open("error", WindowOptions.ForPanel(title, new(message, "Exit", ui.Exit)));
            view.Close();
        }

        view.Failed += failure =>
        {
            failed = true;
            Console.Error.WriteLine($"Window failed ({failure.Kind}).");
            if (failure.TerminationReason is { } reason)
                Console.Error.WriteLine($"Renderer termination reason: {reason}.");
            if (smoke) { view.Close(); return; }

            if (failure.Kind is WindowFailureKind.RuntimeMissing or WindowFailureKind.RuntimeIncompatible)
            {
                ShowExit("Install or update Microsoft Edge WebView2 Runtime and restart the app.");
                return;
            }
            var message = failure.Kind switch
            {
                WindowFailureKind.RendererExited => "The page stopped unexpectedly.",
                WindowFailureKind.FrontendTimeout => "The page loaded but did not start.",
                _ => "The app could not open its page."
            };
            if (retried) { ShowExit(message + " Please restart the app."); return; }

            view.Hide();
            FrameWindow? prompt = null;
            void Retry()
            {
                if (retried || prompt is not { IsClosed: false }) return;
                retried = true;
                prompt.Close();
                if (view.IsClosed) return;
                try { view.Retry(); }
                catch (InvalidOperationException) { ShowExit("Unable to reopen the page. Please restart the app."); }
            }
            var options = WindowOptions.ForPanel(title, new(
                message + " Retry or close this window to exit.", "Retry", Retry));
            ui.Open("retry", options, panel =>
            {
                prompt = panel;
                panel.Closed += () => { if (!retried && !view.IsClosed) view.Close(); };
            });
        };
    }
}
