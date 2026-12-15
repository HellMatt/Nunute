using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Nunute.Services;

public enum RenameItemKind
{
    File,
    Directory
}

public enum RenameCaseMode
{
    Unchanged,
    Lowercase,
    Uppercase,
    TitleCase,
    SentenceCase
}

public enum NumberingPosition
{
    None,
    Suffix,
    Prefix,
    ReplaceName
}

public enum RenameConflictStatus
{
    Unchanged,
    Ready,
    ConflictDuplicate,
    InvalidCharacters,
    AlreadyExistsOnDisk,
    Renamed,
    Error
}

public sealed class RenameRuleSet
{
    // 1. Rechercher & Remplacer
    public string FindText { get; set; } = string.Empty;
    public string ReplaceText { get; set; } = string.Empty;
    public bool CaseSensitive { get; set; }
    public bool UseRegex { get; set; }
    public bool IncludeExtension { get; set; }

    // 2. Préfixe / Suffixe / Suppression
    public string Prefix { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public int TrimStartChars { get; set; }
    public int TrimEndChars { get; set; }

    // 3. Numérotation
    public NumberingPosition NumberPosition { get; set; } = NumberingPosition.None;
    public int NumberStart { get; set; } = 1;
    public int NumberStep { get; set; } = 1;
    public int NumberPadding { get; set; } = 3;
    public string NumberSeparator { get; set; } = "_";

    // 4. Casse & Nettoyage
    public RenameCaseMode CaseMode { get; set; } = RenameCaseMode.Unchanged;
    public bool ReplaceSpacesWithUnderscore { get; set; }
    public bool RemoveAccents { get; set; }
    public bool CollapseMultipleSpaces { get; set; }
}

public sealed record RenameHistoryEntry(
    string OriginalFullPath,
    string NewFullPath,
    RenameItemKind Kind);

public sealed class RenamerItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _fullPath = string.Empty;
    private string _currentName = string.Empty;
    private string _extension = string.Empty;
    private string _directoryPath = string.Empty;
    private string _proposedName = string.Empty;
    private string _statusText = string.Empty;
    private RenameConflictStatus _status = RenameConflictStatus.Unchanged;

    public RenameItemKind Kind { get; init; }
    public DateTime LastModified { get; init; }

    public string KindGlyph => Kind == RenameItemKind.Directory ? "📁" : "📄";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }

    public string FullPath
    {
        get => _fullPath;
        set
        {
            if (_fullPath != value)
            {
                _fullPath = value;
                OnPropertyChanged(nameof(FullPath));
            }
        }
    }

    public string CurrentName
    {
        get => _currentName;
        set
        {
            if (_currentName != value)
            {
                _currentName = value;
                OnPropertyChanged(nameof(CurrentName));
            }
        }
    }

    public string Extension
    {
        get => _extension;
        set
        {
            if (_extension != value)
            {
                _extension = value;
                OnPropertyChanged(nameof(Extension));
            }
        }
    }

    public string DirectoryPath
    {
        get => _directoryPath;
        set
        {
            if (_directoryPath != value)
            {
                _directoryPath = value;
                OnPropertyChanged(nameof(DirectoryPath));
            }
        }
    }

    public string ProposedName
    {
        get => _proposedName;
        set
        {
            if (_proposedName != value)
            {
                _proposedName = value;
                OnPropertyChanged(nameof(ProposedName));
            }
        }
    }

    public RenameConflictStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(ProposedBrush));
                OnPropertyChanged(nameof(StatusBrush));
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText != value)
            {
                _statusText = value;
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public Brush ProposedBrush => Status switch
    {
        RenameConflictStatus.Ready => new SolidColorBrush(Color.FromRgb(56, 189, 248)),
        RenameConflictStatus.Renamed => new SolidColorBrush(Color.FromRgb(34, 197, 94)),
        RenameConflictStatus.ConflictDuplicate or
        RenameConflictStatus.InvalidCharacters or
        RenameConflictStatus.AlreadyExistsOnDisk or
        RenameConflictStatus.Error => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
        _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
    };

    public Brush StatusBrush => ProposedBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class BatchRenamerService
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public List<RenamerItem> CollectItemsFromPaths(
        IEnumerable<string> inputPaths,
        bool includeSubfolders,
        bool includeFiles,
        bool includeFolders,
        string extensionFilter)
    {
        var results = new List<RenamerItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        HashSet<string>? allowedExtensions = ParseExtensionFilter(extensionFilter);

        void TryAddFile(FileInfo fi)
        {
            if (!includeFiles || !fi.Exists)
                return;

            if (allowedExtensions is not null && allowedExtensions.Count > 0)
            {
                string ext = fi.Extension.TrimStart('.').ToLowerInvariant();
                if (!allowedExtensions.Contains(ext))
                    return;
            }

            if (!seenPaths.Add(fi.FullName))
                return;

            results.Add(new RenamerItem
            {
                Kind = RenameItemKind.File,
                FullPath = fi.FullName,
                CurrentName = fi.Name,
                Extension = fi.Extension,
                DirectoryPath = fi.DirectoryName ?? string.Empty,
                ProposedName = fi.Name,
                LastModified = fi.LastWriteTime
            });
        }

        void TryAddDirectory(DirectoryInfo di)
        {
            if (!includeFolders || !di.Exists)
                return;

            if (!seenPaths.Add(di.FullName))
                return;

            results.Add(new RenamerItem
            {
                Kind = RenameItemKind.Directory,
                FullPath = di.FullName,
                CurrentName = di.Name,
                Extension = string.Empty,
                DirectoryPath = di.Parent?.FullName ?? string.Empty,
                ProposedName = di.Name,
                LastModified = di.LastWriteTime
            });
        }

        void TraverseDirectory(DirectoryInfo dir, bool isDirectSelection)
        {
            if (!isDirectSelection)
                TryAddDirectory(dir);

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = dir.EnumerateFileSystemInfos();
            }
            catch
            {
                return;
            }

            foreach (FileSystemInfo entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (entry is FileInfo fi)
                {
                    TryAddFile(fi);
                }
                else if (entry is DirectoryInfo subDir)
                {
                    if (includeSubfolders)
                        TraverseDirectory(subDir, isDirectSelection: false);
                    else
                        TryAddDirectory(subDir);
                }
            }
        }

        foreach (string rawPath in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            if (File.Exists(rawPath))
            {
                TryAddFile(new FileInfo(rawPath));
            }
            else if (Directory.Exists(rawPath))
            {
                var dirInfo = new DirectoryInfo(rawPath);
                // Si l'utilisateur glisse directement un dossier dans la liste, l'ajouter si mode dossiers actif
                if (includeFolders && !includeFiles)
                    TryAddDirectory(dirInfo);

                TraverseDirectory(dirInfo, isDirectSelection: true);
            }
        }

        return results;
    }

    private static HashSet<string>? ParseExtensionFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || filter.Trim() == "*" || filter.Trim() == "*.*")
            return null;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] tokens = filter.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            string clean = token.Trim().TrimStart('*').TrimStart('.');
            if (!string.IsNullOrWhiteSpace(clean))
                set.Add(clean.ToLowerInvariant());
        }
        return set;
    }

    public int ComputePreview(IList<RenamerItem> items, RenameRuleSet rules, bool isFrench)
    {
        // Réserver les chemins des éléments non cochés pour détecter toute collision
        var reservedTargetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (RenamerItem item in items)
        {
            if (item.IsSelected)
                activeSourcePaths.Add(item.FullPath);
            else
                reservedTargetPaths.Add(item.FullPath);
        }

        int counter = rules.NumberStart;
        var proposedPathsCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (RenamerItem item in items)
        {
            if (!item.IsSelected)
            {
                item.ProposedName = item.CurrentName;
                item.Status = RenameConflictStatus.Unchanged;
                item.StatusText = isFrench ? "Ignoré" : "Skipped";
                continue;
            }

            string candidateName = TransformSingleName(item, rules, counter, out string? regexError);
            counter += rules.NumberStep;
            item.ProposedName = candidateName;

            if (regexError is not null)
            {
                item.Status = RenameConflictStatus.Error;
                item.StatusText = regexError;
                continue;
            }

            if (string.IsNullOrWhiteSpace(candidateName) ||
                candidateName.IndexOfAny(InvalidFileNameChars) >= 0 ||
                candidateName.EndsWith('.') ||
                candidateName.EndsWith(' '))
            {
                item.Status = RenameConflictStatus.InvalidCharacters;
                item.StatusText = isFrench ? "Nom invalide" : "Invalid name";
                continue;
            }

            if (string.Equals(candidateName, item.CurrentName, StringComparison.Ordinal))
            {
                item.Status = RenameConflictStatus.Unchanged;
                item.StatusText = isFrench ? "Inchangé" : "Unchanged";
                reservedTargetPaths.Add(item.FullPath);
                continue;
            }

            string targetFullPath = Path.Combine(item.DirectoryPath, candidateName);
            proposedPathsCount[targetFullPath] = proposedPathsCount.GetValueOrDefault(targetFullPath) + 1;
            item.Status = RenameConflictStatus.Ready;
            item.StatusText = isFrench ? "Prêt" : "Ready";
        }

        // Deuxième passe : vérifier les doublons internes et fichiers déjà présents sur le disque
        int readyCount = 0;
        foreach (RenamerItem item in items)
        {
            if (item.Status != RenameConflictStatus.Ready)
                continue;

            string targetFullPath = Path.Combine(item.DirectoryPath, item.ProposedName);

            if (proposedPathsCount.GetValueOrDefault(targetFullPath) > 1 ||
                reservedTargetPaths.Contains(targetFullPath))
            {
                item.Status = RenameConflictStatus.ConflictDuplicate;
                item.StatusText = isFrench ? "Conflit : nom en double" : "Conflict: duplicate name";
                continue;
            }

            bool existsExternally = !activeSourcePaths.Contains(targetFullPath) &&
                                    (File.Exists(targetFullPath) || Directory.Exists(targetFullPath));
            if (existsExternally)
            {
                item.Status = RenameConflictStatus.AlreadyExistsOnDisk;
                item.StatusText = isFrench ? "Existe déjà sur le disque" : "Already exists on disk";
                continue;
            }

            readyCount++;
        }

        return readyCount;
    }

    private static string TransformSingleName(
        RenamerItem item,
        RenameRuleSet rules,
        int sequenceNumber,
        out string? regexError)
    {
        regexError = null;

        bool splitExt = item.Kind == RenameItemKind.File && !rules.IncludeExtension;
        string stem = splitExt
            ? Path.GetFileNameWithoutExtension(item.CurrentName)
            : item.CurrentName;
        string ext = splitExt ? item.Extension : string.Empty;

        // 1. Rechercher / Remplacer
        if (!string.IsNullOrEmpty(rules.FindText))
        {
            string expandedReplace = ExpandTokens(rules.ReplaceText, item, sequenceNumber, rules.NumberPadding);
            if (rules.UseRegex)
            {
                try
                {
                    RegexOptions opts = rules.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                    stem = Regex.Replace(stem, rules.FindText, expandedReplace, opts);
                }
                catch (ArgumentException ex)
                {
                    regexError = $"Regex : {ex.Message}";
                    return item.CurrentName;
                }
            }
            else
            {
                StringComparison comp = rules.CaseSensitive
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;
                stem = stem.Replace(rules.FindText, expandedReplace, comp);
            }
        }

        // 2. Suppression de caractères au début / à la fin
        if (rules.TrimStartChars > 0)
            stem = rules.TrimStartChars >= stem.Length ? string.Empty : stem[rules.TrimStartChars..];

        if (rules.TrimEndChars > 0)
            stem = rules.TrimEndChars >= stem.Length ? string.Empty : stem[..^rules.TrimEndChars];

        // 3. Préfixe & Suffixe (avec support des variables {date}, {parent}, etc.)
        if (!string.IsNullOrEmpty(rules.Prefix))
            stem = ExpandTokens(rules.Prefix, item, sequenceNumber, rules.NumberPadding) + stem;

        if (!string.IsNullOrEmpty(rules.Suffix))
            stem += ExpandTokens(rules.Suffix, item, sequenceNumber, rules.NumberPadding);

        // 4. Numérotation automatique
        if (rules.NumberPosition != NumberingPosition.None)
        {
            int pad = Math.Clamp(rules.NumberPadding, 1, 8);
            string formattedNum = sequenceNumber.ToString($"D{pad}", CultureInfo.InvariantCulture);
            string sep = rules.NumberSeparator ?? string.Empty;

            stem = rules.NumberPosition switch
            {
                NumberingPosition.Suffix => string.IsNullOrEmpty(stem) ? formattedNum : $"{stem}{sep}{formattedNum}",
                NumberingPosition.Prefix => string.IsNullOrEmpty(stem) ? formattedNum : $"{formattedNum}{sep}{stem}",
                NumberingPosition.ReplaceName => formattedNum,
                _ => stem
            };
        }

        // 5. Nettoyage & Casse
        if (rules.RemoveAccents)
            stem = StripDiacritics(stem);

        if (rules.CollapseMultipleSpaces)
            stem = Regex.Replace(stem, @"\s{2,}", " ").Trim();

        if (rules.ReplaceSpacesWithUnderscore)
            stem = stem.Replace(' ', '_');

        stem = rules.CaseMode switch
        {
            RenameCaseMode.Lowercase => stem.ToLower(CultureInfo.CurrentCulture),
            RenameCaseMode.Uppercase => stem.ToUpper(CultureInfo.CurrentCulture),
            RenameCaseMode.TitleCase => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(stem.ToLower(CultureInfo.CurrentCulture)),
            RenameCaseMode.SentenceCase => stem.Length == 0
                ? string.Empty
                : char.ToUpper(stem[0], CultureInfo.CurrentCulture) + stem[1..].ToLower(CultureInfo.CurrentCulture),
            _ => stem
        };

        return stem + ext;
    }

    private static string ExpandTokens(string template, RenamerItem item, int seqNum, int padding)
    {
        if (string.IsNullOrEmpty(template) || !template.Contains('{'))
            return template;

        string parentName = string.IsNullOrWhiteSpace(item.DirectoryPath)
            ? string.Empty
            : Path.GetFileName(item.DirectoryPath.TrimEnd('\\'));
        string extClean = item.Extension.TrimStart('.');
        int pad = Math.Clamp(padding, 1, 8);

        return template
            .Replace("{date}", item.LastModified.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", item.LastModified.ToString("HH-mm-ss"), StringComparison.OrdinalIgnoreCase)
            .Replace("{year}", item.LastModified.ToString("yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace("{month}", item.LastModified.ToString("MM"), StringComparison.OrdinalIgnoreCase)
            .Replace("{day}", item.LastModified.ToString("dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{parent}", parentName, StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", extClean, StringComparison.OrdinalIgnoreCase)
            .Replace("{num}", seqNum.ToString($"D{pad}", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    private static string StripDiacritics(string text)
    {
        string normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // --- EXÉCUTION EN 2 PASSES (gère les changements de casse seuls et les permutations) ---
    public Task<(int SuccessCount, int ErrorCount, List<RenameHistoryEntry> History)> ApplyRenameAsync(
        IList<RenamerItem> items,
        bool isFrench)
    {
        return Task.Run(() =>
        {
            // Renommer les dossiers les plus profonds en premier pour éviter d'invalider les chemins enfants
            var candidates = items
                .Where(i => i.IsSelected && i.Status == RenameConflictStatus.Ready)
                .OrderByDescending(i => i.Kind == RenameItemKind.Directory ? i.FullPath.Length : 0)
                .ToList();

            var staged = new List<(RenamerItem Item, string OriginalPath, string TempPath, string TargetPath)>();
            int errors = 0;

            // Passe 1 : déplacement vers un nom temporaire unique
            foreach (RenamerItem item in candidates)
            {
                string tempName = $".nunute_ren_{Guid.NewGuid():N}.tmp";
                string tempPath = Path.Combine(item.DirectoryPath, tempName);
                string targetPath = Path.Combine(item.DirectoryPath, item.ProposedName);

                try
                {
                    if (item.Kind == RenameItemKind.File)
                        File.Move(item.FullPath, tempPath);
                    else
                        Directory.Move(item.FullPath, tempPath);

                    staged.Add((item, item.FullPath, tempPath, targetPath));
                }
                catch (Exception ex)
                {
                    item.Status = RenameConflictStatus.Error;
                    item.StatusText = ex.Message;
                    errors++;
                }
            }

            // Passe 2 : déplacement vers le nom final
            var history = new List<RenameHistoryEntry>();
            int success = 0;

            foreach ((RenamerItem item, string originalPath, string tempPath, string targetPath) in staged)
            {
                try
                {
                    if (item.Kind == RenameItemKind.File)
                        File.Move(tempPath, targetPath);
                    else
                        Directory.Move(tempPath, targetPath);

                    history.Add(new RenameHistoryEntry(originalPath, targetPath, item.Kind));
                    item.FullPath = targetPath;
                    item.CurrentName = item.ProposedName;
                    item.Extension = item.Kind == RenameItemKind.File ? Path.GetExtension(targetPath) : string.Empty;
                    item.Status = RenameConflictStatus.Renamed;
                    item.StatusText = isFrench ? "Renommé" : "Renamed";
                    success++;
                }
                catch (Exception ex)
                {
                    // Restauration de secours vers le nom d'origine
                    try
                    {
                        if (item.Kind == RenameItemKind.File)
                            File.Move(tempPath, originalPath);
                        else
                            Directory.Move(tempPath, originalPath);
                    }
                    catch
                    {
                        // Ignoré
                    }

                    item.Status = RenameConflictStatus.Error;
                    item.StatusText = ex.Message;
                    errors++;
                }
            }

            return (success, errors, history);
        });
    }

    public Task<(int RestoredCount, int ErrorCount)> UndoRenameAsync(
        IReadOnlyList<RenameHistoryEntry> history,
        bool isFrench)
    {
        return Task.Run(() =>
        {
            var staged = new List<(RenameHistoryEntry Entry, string TempPath)>();
            int errors = 0;

            foreach (RenameHistoryEntry entry in history.Reverse())
            {
                string dir = Path.GetDirectoryName(entry.NewFullPath) ?? string.Empty;
                string tempPath = Path.Combine(dir, $".nunute_undo_{Guid.NewGuid():N}.tmp");

                try
                {
                    if (entry.Kind == RenameItemKind.File && File.Exists(entry.NewFullPath))
                    {
                        File.Move(entry.NewFullPath, tempPath);
                        staged.Add((entry, tempPath));
                    }
                    else if (entry.Kind == RenameItemKind.Directory && Directory.Exists(entry.NewFullPath))
                    {
                        Directory.Move(entry.NewFullPath, tempPath);
                        staged.Add((entry, tempPath));
                    }
                }
                catch
                {
                    errors++;
                }
            }

            int restored = 0;
            foreach ((RenameHistoryEntry entry, string tempPath) in staged)
            {
                try
                {
                    if (entry.Kind == RenameItemKind.File)
                        File.Move(tempPath, entry.OriginalFullPath);
                    else
                        Directory.Move(tempPath, entry.OriginalFullPath);
                    restored++;
                }
                catch
                {
                    errors++;
                }
            }

            return (restored, errors);
        });
    }
}