using System.IO;
using System.Windows;
using Nunute;

namespace Nunute.Services;

/// <summary>
/// i18n engine. Each lang/*.txt file holds one key=value per line (# = comment).
///
/// Swapping language rewrites the app-wide ResourceDictionary in place; because
/// the XAML binds via {DynamicResource key}, every label updates immediately —
/// no app restart needed.
/// </summary>
public class LanguageService
{
    private static string LangDir => Path.Combine(AppContext.BaseDirectory, "lang");

    public string CurrentLanguage { get; private set; } = "en";
    public string[] AvailableLanguages { get; }
    public event EventHandler? LanguageChanged;

    public LanguageService()
    {
        AvailableLanguages = Directory.Exists(LangDir)
            ? Directory.GetFiles(LangDir, "*.txt")
                .Select(f => Path.GetFileNameWithoutExtension(f)!)
                .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : new[] { "en" };

        SetLanguage("en");
    }

    public void SetLanguage(string code)
    {
        var merged = App.Current.Resources.MergedDictionaries;
if (merged.Count == 0)
    merged.Add(new ResourceDictionary());

var dict = merged[0];
dict.Clear();

        // English first as fallback layer, chosen language overrides.
        foreach (string lang in new[] { "en", code }.Distinct())
            foreach (KeyValuePair<string, string> pair in ReadFile(lang))
                dict[pair.Key] = pair.Value;

        CurrentLanguage = code;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IEnumerable<KeyValuePair<string, string>> ReadFile(string code)
    {
        string path = Path.Combine(LangDir, code + ".txt");
        if (!File.Exists(path)) yield break;

        foreach (string rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int idx = line.IndexOf('=');
            if (idx <= 0) continue; // no key, or empty key — skip

            yield return new KeyValuePair<string, string>(
                line[..idx].Trim(),
                line[(idx + 1)..].Trim());
        }
    }
}
