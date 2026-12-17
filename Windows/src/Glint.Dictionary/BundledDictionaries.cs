using Glint.Core;

namespace Glint.Dictionary;

/// <summary>
/// Composes the bundled CC-CEDICT (authoritative) and ECDICT (fallback) routes,
/// mirroring DictionaryPluginLoader on macOS. Installed copies under
/// %APPDATA%\Glint\plugins take precedence over the copies shipped next to the exe.
/// </summary>
public sealed class BundledDictionaries : IDisposable
{
    private readonly List<IDisposable> _owned = [];

    private BundledDictionaries(IDictionaryEngine router, IPartOfSpeechProvider? partOfSpeech)
    {
        Router = router;
        PartOfSpeech = partOfSpeech;
    }

    public IDictionaryEngine Router { get; }
    public IPartOfSpeechProvider? PartOfSpeech { get; }

    public static IEnumerable<string> SearchRoots(string appDirectory)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            yield return Path.Combine(appData, "Glint", "plugins");
        }
        yield return Path.Combine(appDirectory, "Plugins");
        // Development layout: Windows/src/Glint.App/bin/... → repo Resources/Plugins
        var dir = new DirectoryInfo(appDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Resources", "Plugins");
            if (Directory.Exists(candidate))
            {
                yield return candidate;
                break;
            }
            dir = dir.Parent;
        }
    }

    public static string? Locate(IEnumerable<string> roots, string pluginId, string fileName) =>
        roots.Select(root => Path.Combine(root, pluginId, fileName)).FirstOrDefault(File.Exists);

    public static BundledDictionaries Load(string appDirectory)
    {
        var roots = SearchRoots(appDirectory).ToList();
        return Load(
            Locate(roots, "dict-cedict", "cedict.sqlite3"),
            Locate(roots, "dict-ecdict", "ecdict_rank.sqlite3"));
    }

    public static BundledDictionaries Load(string? cedictPath, string? ecdictPath)
    {
        var routes = new List<DictionaryRoute>();
        var owned = new List<IDisposable>();
        EcdictRanker? ranker = null;
        if (ecdictPath is not null)
        {
            try
            {
                ranker = new EcdictRanker(ecdictPath);
                owned.Add(ranker);
            }
            catch (Exception)
            {
                ranker = null;
            }
        }
        if (cedictPath is not null)
        {
            try
            {
                var cedict = new CedictDictionary(cedictPath, ranker);
                owned.Add(cedict);
                routes.Add(new DictionaryRoute("dict-cedict", 0, DictionaryRouteRole.Authoritative, cedict));
            }
            catch (Exception)
            {
                // Missing or corrupt dictionary: keep running with what is available.
            }
        }
        if (ranker is not null)
        {
            routes.Add(new DictionaryRoute("dict-ecdict", 1, DictionaryRouteRole.Fallback, new EcdictDictionary(ranker)));
        }
        var result = new BundledDictionaries(new DictionaryRouter(routes), ranker);
        result._owned.AddRange(owned);
        return result;
    }

    public void Dispose()
    {
        foreach (var item in _owned)
        {
            item.Dispose();
        }
        _owned.Clear();
    }
}
