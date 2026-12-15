using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Security.Cryptography;

namespace Nunute.Services;

public sealed class DuplicateFileEntry : INotifyPropertyChanged
{
    private bool _isSelectedForDeletion;

    public string FullPath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string DirectoryPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime LastModified { get; init; }
    public bool IsOriginalKept { get; init; }

    public string SizeFormatted => SystemInventoryService.FormatBytes(SizeBytes);
    public string ModifiedFormatted => LastModified.ToString("dd/MM/yyyy HH:mm");

    public bool IsSelectedForDeletion
    {
        get => _isSelectedForDeletion;
        set
        {
            if (_isSelectedForDeletion != value)
            {
                _isSelectedForDeletion = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectedForDeletion)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class DuplicateFileGroup
{
    public int GroupIndex { get; init; }
    public long FileSizeBytes { get; init; }
    public string HashPreview { get; init; } = string.Empty;
    public ObservableCollection<DuplicateFileEntry> Files { get; } = new();

    public string GroupHeader =>
        $"Groupe #{GroupIndex} — {Files.Count} fichiers identiques ({SystemInventoryService.FormatBytes(FileSizeBytes)} chacun)";
}

public enum EmptyFolderNodeKind
{
    Root,
    NonEmptyParent,
    Empty,
    EmptyHidden,
    Protected,
    Deleted,
    Failed
}

public sealed class EmptyFolderTreeNode : INotifyPropertyChanged
{
    private bool _isChecked;
    private bool _isExpanded = true;
    private EmptyFolderNodeKind _kind;

    public string FullPath { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTime LastModified { get; init; }
    public bool IsHidden { get; init; }
    public EmptyFolderTreeNode? Parent { get; set; }
    public ObservableCollection<EmptyFolderTreeNode> Children { get; } = new();

    public EmptyFolderNodeKind Kind
    {
        get => _kind;
        set
        {
            if (_kind != value)
            {
                _kind = value;
                OnPropertyChanged(nameof(Kind));
                OnPropertyChanged(nameof(IconGlyph));
                OnPropertyChanged(nameof(ForegroundBrush));
                OnPropertyChanged(nameof(CheckBoxVisibility));
                OnPropertyChanged(nameof(NodeOpacity));
            }
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged(nameof(IsChecked));
                OnPropertyChanged(nameof(ForegroundBrush));
            }
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
            }
        }
    }

    public bool IsEmptyCandidate =>
        Kind is EmptyFolderNodeKind.Empty or EmptyFolderNodeKind.EmptyHidden;

    public Visibility CheckBoxVisibility =>
        IsEmptyCandidate ? Visibility.Visible : Visibility.Collapsed;

    public double NodeOpacity =>
        Kind == EmptyFolderNodeKind.EmptyHidden ? 0.72 : 1.0;

    public string ModifiedFormatted =>
        Kind is EmptyFolderNodeKind.Root or EmptyFolderNodeKind.NonEmptyParent or EmptyFolderNodeKind.Protected
            ? string.Empty
            : LastModified.ToString("dd/MM/yyyy HH:mm");

    public string EmptyCountBadge
    {
        get
        {
            int count = CountEmptyDescendants();
            return count > 0 && Kind is EmptyFolderNodeKind.Root or EmptyFolderNodeKind.NonEmptyParent
                ? $"({count})"
                : string.Empty;
        }
    }

    public string IconGlyph => Kind switch
    {
        EmptyFolderNodeKind.Root => "🏠",
        EmptyFolderNodeKind.NonEmptyParent => "📁",
        EmptyFolderNodeKind.Empty => "📂",
        EmptyFolderNodeKind.EmptyHidden => "📂",
        EmptyFolderNodeKind.Protected => "🔒",
        EmptyFolderNodeKind.Deleted => "✅",
        EmptyFolderNodeKind.Failed => "⚠️",
        _ => "📁"
    };

    public System.Windows.Media.Brush ForegroundBrush => Kind switch
    {
        EmptyFolderNodeKind.Protected => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
        EmptyFolderNodeKind.Deleted => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94)),
        EmptyFolderNodeKind.Failed => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11)),
        EmptyFolderNodeKind.Empty or EmptyFolderNodeKind.EmptyHidden when IsChecked =>
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68)),
        _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184))
    };

    public int CountEmptyDescendants()
    {
        int total = IsEmptyCandidate ? 1 : 0;
        foreach (EmptyFolderTreeNode child in Children)
            total += child.CountEmptyDescendants();
        return total;
    }

    public void RefreshBadge() => OnPropertyChanged(nameof(EmptyCountBadge));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class DiskCleanupToolsService
{
    private static readonly HashSet<string> ExcludedRootFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "$Recycle.Bin",
        "System Volume Information",
        "Recovery",
        "PerfLogs",
        "MSOCache",
        "Config.Msi"
    };

    private static readonly HashSet<string> ExcludedAnywhereFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData",
        ".git",
        "node_modules",
        "WinSxS"
    };

    private static bool IsProtectedSystemPath(DirectoryInfo dir)
    {
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            return true;

        if (ExcludedAnywhereFolderNames.Contains(dir.Name))
            return true;

        // Vérifier si le dossier est directement à la racine d'un lecteur (ex: C:\Windows)
        if (dir.Parent is { Parent: null } && ExcludedRootFolderNames.Contains(dir.Name))
            return true;

        return false;
    }

    // --- 1. DÉTECTION DES FICHIERS EN DOUBLON (TAILLE -> PARTIAL HASH -> SHA-256 COMPLET) ---
    public Task<List<DuplicateFileGroup>> FindDuplicatesAsync(
        IReadOnlyList<string> rootPaths,
        long minFileSizeBytes,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        return Task.Run(() => FindDuplicatesInternal(rootPaths, minFileSizeBytes, statusProgress, ct), ct);
    }

    private static List<DuplicateFileGroup> FindDuplicatesInternal(
        IReadOnlyList<string> rootPaths,
        long minFileSizeBytes,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FileInfo>>();
        int scannedFiles = 0;

        void CollectFiles(DirectoryInfo dir)
        {
            ct.ThrowIfCancellationRequested();
            if (IsProtectedSystemPath(dir))
                return;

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
                ct.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (entry is DirectoryInfo subDir)
                {
                    CollectFiles(subDir);
                }
                else if (entry is FileInfo fi)
                {
                    long len;
                    try { len = fi.Length; }
                    catch { continue; }

                    if (len < minFileSizeBytes)
                        continue;

                    scannedFiles++;
                    if (scannedFiles % 500 == 0)
                        statusProgress?.Report($"Indexation : {scannedFiles:N0} fichiers analysés...");

                    if (!bySize.TryGetValue(len, out List<FileInfo>? list))
                    {
                        list = new List<FileInfo>();
                        bySize[len] = list;
                    }
                    list.Add(fi);
                }
            }
        }

        foreach (string root in rootPaths)
        {
            if (Directory.Exists(root))
                CollectFiles(new DirectoryInfo(root));
        }

        // Étape 2 : Empreinte rapide (début + fin du fichier) uniquement sur les tailles identiques
        var byPartialHash = new Dictionary<string, List<FileInfo>>(StringComparer.Ordinal);
        foreach (KeyValuePair<long, List<FileInfo>> kv in bySize)
        {
            ct.ThrowIfCancellationRequested();
            if (kv.Value.Count < 2)
                continue;

            foreach (FileInfo fi in kv.Value)
            {
                string? pHash = ComputePartialHash(fi);
                if (pHash is null)
                    continue;

                string key = $"{kv.Key}:{pHash}";
                if (!byPartialHash.TryGetValue(key, out List<FileInfo>? pList))
                {
                    pList = new List<FileInfo>();
                    byPartialHash[key] = pList;
                }
                pList.Add(fi);
            }
        }

        // Étape 3 : SHA-256 complet uniquement sur les candidats restants
        var byFullHash = new Dictionary<string, List<FileInfo>>(StringComparer.Ordinal);
        int hashedCount = 0;
        foreach (List<FileInfo> candidates in byPartialHash.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (candidates.Count < 2)
                continue;

            foreach (FileInfo fi in candidates)
            {
                hashedCount++;
                if (hashedCount % 25 == 0)
                    statusProgress?.Report($"Vérification SHA-256 : {hashedCount:N0} fichiers candidats...");

                string? fullHash = ComputeFullSha256(fi);
                if (fullHash is null)
                    continue;

                if (!byFullHash.TryGetValue(fullHash, out List<FileInfo>? fList))
                {
                    fList = new List<FileInfo>();
                    byFullHash[fullHash] = fList;
                }
                fList.Add(fi);
            }
        }

        var groups = new List<DuplicateFileGroup>();
        int grpIdx = 1;

        foreach (KeyValuePair<string, List<FileInfo>> kv in byFullHash
            .Where(x => x.Value.Count >= 2)
            .OrderByDescending(x => x.Value[0].Length * (x.Value.Count - 1)))
        {
            // Conserver le fichier le plus ancien (ou chemin le plus court) comme original
            List<FileInfo> ordered = kv.Value
                .OrderBy(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.FullName.Length)
                .ToList();

            var group = new DuplicateFileGroup
            {
                GroupIndex = grpIdx++,
                FileSizeBytes = ordered[0].Length,
                HashPreview = kv.Key[..12]
            };

            for (int i = 0; i < ordered.Count; i++)
            {
                FileInfo f = ordered[i];
                group.Files.Add(new DuplicateFileEntry
                {
                    FullPath = f.FullName,
                    FileName = f.Name,
                    DirectoryPath = f.DirectoryName ?? string.Empty,
                    SizeBytes = f.Length,
                    LastModified = f.LastWriteTime,
                    IsOriginalKept = i == 0,
                    IsSelectedForDeletion = i > 0
                });
            }

            groups.Add(group);
        }

        return groups;
    }

    private static string? ComputePartialHash(FileInfo fi)
    {
        const int sampleSize = 16 * 1024;
        try
        {
            using FileStream fs = new(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = SHA256.Create();
            byte[] buffer = new byte[sampleSize];

            int readStart = fs.Read(buffer, 0, sampleSize);
            sha.TransformBlock(buffer, 0, readStart, null, 0);

            if (fs.Length > sampleSize)
            {
                fs.Seek(-sampleSize, SeekOrigin.End);
                int readEnd = fs.Read(buffer, 0, sampleSize);
                sha.TransformFinalBlock(buffer, 0, readEnd);
            }
            else
            {
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            }

            return Convert.ToHexString(sha.Hash!);
        }
        catch
        {
            return null;
        }
    }

    private static string? ComputeFullSha256(FileInfo fi)
    {
        try
        {
            using FileStream fs = new(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash);
        }
        catch
        {
            return null;
        }
    }

    // --- 2. CONSTRUCTION DE L'ARBORESCENCE DES DOSSIERS VIDES ---
    public Task<List<EmptyFolderTreeNode>> BuildEmptyFolderTreeAsync(
        IReadOnlyList<string> rootPaths,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        return Task.Run(() => BuildEmptyFolderTreeInternal(rootPaths, statusProgress, ct), ct);
    }

    private static List<EmptyFolderTreeNode> BuildEmptyFolderTreeInternal(
        IReadOnlyList<string> rootPaths,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        var roots = new List<EmptyFolderTreeNode>();
        int dirsVisited = 0;
        int emptyFound = 0;

        (bool IsCompletelyEmpty, EmptyFolderTreeNode? Node) ScanDirectory(DirectoryInfo dir, bool isRoot)
        {
            ct.ThrowIfCancellationRequested();

            bool isHidden = (dir.Attributes & FileAttributes.Hidden) != 0;

            if (!isRoot && IsProtectedSystemPath(dir))
            {
                // Afficher les dossiers système protégés directement situés sous la racine (avec cadenas bleu)
                if (dir.Parent is not null && rootPaths.Any(r =>
                    string.Equals(r.TrimEnd('\\'), dir.Parent.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                {
                    var protectedNode = new EmptyFolderTreeNode
                    {
                        FullPath = dir.FullName,
                        Name = dir.Name,
                        LastModified = dir.LastWriteTime,
                        IsHidden = isHidden,
                        Kind = EmptyFolderNodeKind.Protected,
                        IsChecked = false,
                        IsExpanded = false
                    };
                    return (false, protectedNode);
                }
                return (false, null);
            }

            dirsVisited++;
            if (dirsVisited % 250 == 0)
                statusProgress?.Report($"Analyse : {dirsVisited:N0} dossiers parcourus — {emptyFound} dossier(s) vide(s)...");

            FileSystemInfo[] entries;
            try
            {
                entries = dir.GetFileSystemInfos();
            }
            catch
            {
                return (false, null);
            }

            var childNodes = new List<EmptyFolderTreeNode>();
            bool allChildrenEmpty = true;

            foreach (FileSystemInfo entry in entries)
            {
                ct.ThrowIfCancellationRequested();

                if (entry is DirectoryInfo subDir)
                {
                    (bool childIsEmpty, EmptyFolderTreeNode? childNode) = ScanDirectory(subDir, isRoot: false);
                    if (!childIsEmpty)
                        allChildrenEmpty = false;
                    if (childNode is not null)
                        childNodes.Add(childNode);
                }
                else
                {
                    // Contient au moins un fichier : ce dossier n'est pas vide
                    allChildrenEmpty = false;
                }
            }

            // Si ce dossier n'est ni la racine, ni vide, et ne contient aucun sous-dossier vide : ne pas l'afficher
            if (!isRoot && !allChildrenEmpty && !childNodes.Any(c => c.Kind != EmptyFolderNodeKind.Protected))
                return (false, null);

            EmptyFolderNodeKind nodeKind;
            if (isRoot)
            {
                nodeKind = EmptyFolderNodeKind.Root;
            }
            else if (allChildrenEmpty)
            {
                nodeKind = isHidden ? EmptyFolderNodeKind.EmptyHidden : EmptyFolderNodeKind.Empty;
                emptyFound++;
            }
            else
            {
                nodeKind = EmptyFolderNodeKind.NonEmptyParent;
            }

            var node = new EmptyFolderTreeNode
            {
                FullPath = dir.FullName,
                Name = isRoot ? dir.FullName : dir.Name,
                LastModified = dir.LastWriteTime,
                IsHidden = isHidden,
                Kind = nodeKind,
                IsChecked = nodeKind is EmptyFolderNodeKind.Empty or EmptyFolderNodeKind.EmptyHidden,
                IsExpanded = true
            };

            foreach (EmptyFolderTreeNode child in childNodes
                .OrderBy(c => c.Kind == EmptyFolderNodeKind.Protected ? 0 : 1)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                child.Parent = node;
                node.Children.Add(child);
            }

            node.RefreshBadge();
            return (allChildrenEmpty, node);
        }

        foreach (string root in rootPaths)
        {
            if (!Directory.Exists(root))
                continue;

            (_, EmptyFolderTreeNode? rootNode) = ScanDirectory(new DirectoryInfo(root), isRoot: true);
            if (rootNode is not null)
                roots.Add(rootNode);
        }

        return roots;
    }
}