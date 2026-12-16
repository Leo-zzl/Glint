using System.IO;
using System.Threading;

namespace Glint.App;

public static class Program
{
    private const string InstanceMutexName = @"Local\Glint.Windows.SingleInstance";
    private const string ShowEventName = @"Local\Glint.Windows.ShowMainWindow";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--self-check"))
        {
            return SelfCheck();
        }

        using var mutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var created);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!created)
        {
            // Re-launching shows the main window of the running instance (like reopening the macOS app).
            showEvent.Set();
            return 0;
        }

        var app = new GlintApplication(startInBackground: args.Contains("--background"));
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne())
            {
                app.Dispatcher.BeginInvoke(app.ShowMainWindow);
            }
        })
        { IsBackground = true, Name = "Glint single-instance listener" };
        listener.Start();
        return app.Run();
    }

    /// <summary>Headless check used by CI and support: dictionaries load and translate a known word.</summary>
    private static int SelfCheck()
    {
        using var dictionaries = Glint.Dictionary.BundledDictionaries.Load(AppContext.BaseDirectory);
        var router = new Glint.Core.SmartRouter(dictionaries.Router, Glint.Core.UnavailableTranslationEngine.Instance, dictionaries.PartOfSpeech);
        var request = new Glint.Core.TranslationRequest(
            new Glint.Core.Candidate("你好", Glint.Core.CandidateKind.Phrase),
            Glint.Core.TranslationDirection.ChineseToEnglish);
        var result = router.RouteAsync(request).GetAwaiter().GetResult();
        var ok = string.Equals(result?.Text, "hello", StringComparison.OrdinalIgnoreCase);
        var output = $"self-check {(ok ? "passed" : "FAILED")}: 你好 => {result?.DisplayText ?? "(none)"}";
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "glint-self-check.txt"), output);
        Console.WriteLine(output);
        return ok ? 0 : 1;
    }
}
