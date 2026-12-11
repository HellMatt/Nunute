using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Nunute.Services;

public sealed class DiskDriveOption
{
    public string RootPath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public bool IsCustomFolder { get; init; }

    public override string ToString() => DisplayName;
}

public sealed class DiskNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;

    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public bool IsAggregatedFilesNode { get; init; }
    public long Size { get; set; }
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public DateTime LastModified { get; set; }
    public double PercentOfParent { get; set; }
    public Color AccentColor { get; set; } = Color.FromRgb(2, 132, 199);

    public DiskNode? Parent { get; set; }
    public ObservableCollection<DiskNode> Children { get; } = new();

    public string IconGlyph => IsDirectory ? "📁" : (IsAggregatedFilesNode ? "📄" : "▪");
    public string SizeFormatted => SystemInventoryService.FormatBytes(Size);
    public string PercentFormatted => $"{PercentOfParent:0.0} %";
    public string FileCountFormatted => IsDirectory || IsAggregatedFilesNode ? FileCount.ToString("N0") : "—";
    public string FolderCountFormatted => IsDirectory ? FolderCount.ToString("N0") : "—";
    public string ModifiedFormatted => LastModified == DateTime.MinValue ? string.Empty : LastModified.ToString("dd/MM/yyyy HH:mm");
    public Brush AccentBrush => new SolidColorBrush(AccentColor);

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

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class ExtensionStat
{
    public string Extension { get; init; } = string.Empty;
    public string DisplayExtension { get; init; } = string.Empty;
    public long TotalSize { get; init; }
    public int FileCount { get; init; }
    public double Percent { get; init; }
    public Color Color { get; init; }

    public Brush ColorBrush => new SolidColorBrush(Color);
    public string SizeFormatted => SystemInventoryService.FormatBytes(TotalSize);
    public string PercentFormatted => $"{Percent:0.0} %";
    public string FileCountFormatted => FileCount.ToString("N0");
}

public sealed class DiskScanResult
{
    public string TargetPath { get; init; } = string.Empty;
    public DiskNode RootNode { get; init; } = new();
    public IReadOnlyList<ExtensionStat> Extensions { get; init; } = Array.Empty<ExtensionStat>();
    public long VolumeTotalBytes { get; init; }
    public long VolumeFreeBytes { get; init; }
    public long ScannedBytes { get; init; }
    public int TotalFiles { get; init; }
    public int TotalFolders { get; init; }
    public TimeSpan Elapsed { get; init; }
}

public sealed record DiskScanProgress(
    string CurrentFolder,
    int FilesScanned,
    int FoldersScanned,
    long BytesScanned);

public class DiskAnalyzerService
{
    private const int MaxDirectFilesPerFolder = 150;

    private sealed class MutableExtAccumulator
    {
        public long TotalSize;
        public int FileCount;
    }

    public List<DiskDriveOption> GetAvailableTargets(bool isFrench)
    {
        var list = new List<DiskDriveOption>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                    continue;
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network))
                    continue;

                string letter = drive.Name.TrimEnd('\\');
                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                    ? (isFrench ? "Disque local" : "Local Disk")
                    : drive.VolumeLabel;

                string sizeInfo = $"{SystemInventoryService.FormatBytes(drive.TotalSize - drive.AvailableFreeSpace)} / {SystemInventoryService.FormatBytes(drive.TotalSize)}";
                list.Add(new DiskDriveOption
                {
                    RootPath = drive.Name,
                    DisplayName = $"[{letter}] {label} ({sizeInfo})",
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace
                });
            }
            catch
            {
                // Ignorer lecteur inaccessible
            }
        }
        return list;
    }

    public Task<DiskScanResult> ScanAsync(
        string rootPath,
        bool isFrench,
        IProgress<DiskScanProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() => ScanInternal(rootPath, isFrench, progress, ct), ct);
    }

    private static DiskScanResult ScanInternal(
        string rootPath,
        bool isFrench,
        IProgress<DiskScanProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var extMap = new Dictionary<string, MutableExtAccumulator>(StringComparer.OrdinalIgnoreCase);

        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        int totalFiles = 0;
        int totalFolders = 0;
        long totalBytes = 0;
        long lastProgressTick = 0;

        DiskNode ScanDirectory(DirectoryInfo dirInfo, bool isRoot)
        {
            ct.ThrowIfCancellationRequested();

            var node = new DiskNode
            {
                Name = isRoot ? FormatRootLabel(dirInfo, isFrench) : dirInfo.Name,
                FullPath = dirInfo.FullName,
                IsDirectory = true,
                LastModified = SafeGetLastWriteTime(dirInfo),
                IsExpanded = isRoot
            };

            var subDirNodes = new List<DiskNode>();
            var fileNodes = new List<DiskNode>();

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = dirInfo.EnumerateFileSystemInfos("*", enumOptions);
            }
            catch
            {
                return node;
            }

            foreach (FileSystemInfo entry in entries)
            {
                ct.ThrowIfCancellationRequested();

                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (entry is DirectoryInfo subDir)
                {
                    totalFolders++;
                    DiskNode childDir = ScanDirectory(subDir, isRoot: false);
                    childDir.Parent = node;
                    subDirNodes.Add(childDir);

                    node.Size += childDir.Size;
                    node.FileCount += childDir.FileCount;
                    node.FolderCount += 1 + childDir.FolderCount;
                }
                else if (entry is FileInfo file)
                {
                    long len = SafeGetFileLength(file);
                    string ext = string.IsNullOrWhiteSpace(file.Extension)
                        ? string.Empty
                        : file.Extension.ToLowerInvariant();

                    totalFiles++;
                    totalBytes += len;
                    node.Size += len;
                    node.FileCount++;

                    if (!extMap.TryGetValue(ext, out MutableExtAccumulator? acc))
                    {
                        acc = new MutableExtAccumulator();
                        extMap[ext] = acc;
                    }
                    acc.TotalSize += len;
                    acc.FileCount++;

                    fileNodes.Add(new DiskNode
                    {
                        Name = file.Name,
                        FullPath = file.FullName,
                        Extension = ext,
                        IsDirectory = false,
                        Size = len,
                        FileCount = 1,
                        LastModified = SafeGetLastWriteTime(file),
                        AccentColor = GetExtensionColor(ext),
                        Parent = node
                    });
                }

                if (sw.ElapsedMilliseconds - lastProgressTick >= 120)
                {
                    lastProgressTick = sw.ElapsedMilliseconds;
                    progress?.Report(new DiskScanProgress(dirInfo.FullName, totalFiles, totalFolders, totalBytes));
                }
            }

            // Conserver tous les sous-dossiers + les plus gros fichiers directs (les plus petits sont regroupés comme dans WizTree)
            var combined = new List<DiskNode>(subDirNodes.Count + Math.Min(fileNodes.Count, MaxDirectFilesPerFolder) + 1);
            combined.AddRange(subDirNodes);

            if (fileNodes.Count <= MaxDirectFilesPerFolder)
            {
                combined.AddRange(fileNodes);
            }
            else
            {
                fileNodes.Sort((a, b) => b.Size.CompareTo(a.Size));
                combined.AddRange(fileNodes.Take(MaxDirectFilesPerFolder));

                int remainingCount = fileNodes.Count - MaxDirectFilesPerFolder;
                long remainingBytes = 0;
                for (int i = MaxDirectFilesPerFolder; i < fileNodes.Count; i++)
                    remainingBytes += fileNodes[i].Size;

                string groupName = isFrench
                    ? $"[{remainingCount:N0} autres fichiers dans {dirInfo.Name}]"
                    : $"[{remainingCount:N0} more files in {dirInfo.Name}]";

                combined.Add(new DiskNode
                {
                    Name = groupName,
                    FullPath = dirInfo.FullName,
                    IsDirectory = false,
                    IsAggregatedFilesNode = true,
                    Size = remainingBytes,
                    FileCount = remainingCount,
                    AccentColor = Color.FromRgb(100, 116, 139),
                    Parent = node
                });
            }

            combined.Sort((a, b) => b.Size.CompareTo(a.Size));

            foreach (DiskNode child in combined)
            {
                child.PercentOfParent = node.Size > 0 ? (child.Size * 100.0 / node.Size) : 0;
                if (child.IsDirectory)
                    child.AccentColor = GetFolderColor(child.Name);
                node.Children.Add(child);
            }

            return node;
        }

        var rootDir = new DirectoryInfo(rootPath);
        DiskNode rootNode = ScanDirectory(rootDir, isRoot: true);
        rootNode.PercentOfParent = 100.0;

        // Statistiques par extensions triées par taille décroissante
        string noExtLabel = isFrench ? "(Aucune extension)" : "(No extension)";
        List<ExtensionStat> extensions = extMap
            .OrderByDescending(kv => kv.Value.TotalSize)
            .Select(kv => new ExtensionStat
            {
                Extension = kv.Key,
                DisplayExtension = string.IsNullOrEmpty(kv.Key) ? noExtLabel : kv.Key,
                TotalSize = kv.Value.TotalSize,
                FileCount = kv.Value.FileCount,
                Percent = totalBytes > 0 ? (kv.Value.TotalSize * 100.0 / totalBytes) : 0,
                Color = GetExtensionColor(kv.Key)
            })
            .ToList();

        long volTotal = 0;
        long volFree = 0;
        try
        {
            string? driveRoot = Path.GetPathRoot(rootDir.FullName);
            if (!string.IsNullOrWhiteSpace(driveRoot))
            {
                var di = new DriveInfo(driveRoot);
                if (di.IsReady)
                {
                    volTotal = di.TotalSize;
                    volFree = di.AvailableFreeSpace;
                }
            }
        }
        catch
        {
            // Ignoré
        }

        sw.Stop();
        progress?.Report(new DiskScanProgress(rootDir.FullName, totalFiles, totalFolders, totalBytes));

        return new DiskScanResult
        {
            TargetPath = rootDir.FullName,
            RootNode = rootNode,
            Extensions = extensions,
            VolumeTotalBytes = volTotal,
            VolumeFreeBytes = volFree,
            ScannedBytes = totalBytes,
            TotalFiles = totalFiles,
            TotalFolders = totalFolders,
            Elapsed = sw.Elapsed
        };
    }

    private static string FormatRootLabel(DirectoryInfo dirInfo, bool isFrench)
    {
        try
        {
            if (dirInfo.Parent is null)
            {
                var di = new DriveInfo(dirInfo.FullName);
                string letter = dirInfo.FullName.TrimEnd('\\');
                string label = di.IsReady && !string.IsNullOrWhiteSpace(di.VolumeLabel)
                    ? di.VolumeLabel
                    : (isFrench ? "Disque local" : "Local Disk");
                return $"[{letter}] {label}";
            }
        }
        catch
        {
            // Ignoré
        }
        return dirInfo.FullName;
    }

    private static long SafeGetFileLength(FileInfo fi)
    {
        try { return fi.Length; }
        catch { return 0; }
    }

    private static DateTime SafeGetLastWriteTime(FileSystemInfo fsi)
    {
        try { return fsi.LastWriteTime; }
        catch { return DateTime.MinValue; }
    }

    public static Color GetExtensionColor(string ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
            return Color.FromRgb(132, 204, 22);

        return ext.ToLowerInvariant() switch
        {
            ".exe" or ".msi" or ".msix" or ".msixbundle" or ".com" or ".bat" or ".cmd" or ".ps1" => Color.FromRgb(14, 165, 233),
            ".dll" or ".sys" or ".drv" or ".ocx" => Color.FromRgb(37, 99, 235),
            ".zip" or ".7z" or ".rar" or ".iso" or ".cab" or ".tar" or ".gz" or ".wim" or ".esd" => Color.FromRgb(234, 88, 12),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" or ".wmv" or ".flv" => Color.FromRgb(168, 85, 247),
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".aac" or ".m4a" => Color.FromRgb(217, 70, 239),
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".psd" or ".svg" or ".ico" => Color.FromRgb(16, 185, 129),
            ".vhdx" or ".vhd" or ".vmdk" or ".vdi" or ".img" or ".bin" or ".pak" or ".ucas" or ".utoc" => Color.FromRgb(225, 29, 72),
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".ost" or ".pst" => Color.FromRgb(245, 158, 11),
            ".txt" or ".log" or ".json" or ".xml" or ".csv" or ".cs" or ".js" or ".ts" or ".py" => Color.FromRgb(99, 102, 241),
            _ => ColorFromHash(ext.ToLowerInvariant())
        };
    }

    private static Color GetFolderColor(string folderName) =>
        ColorFromHash("dir:" + folderName.ToLowerInvariant());

    private static Color ColorFromHash(string key)
    {
        uint hash = 2166136261;
        foreach (char c in key)
        {
            hash ^= c;
            hash *= 16777619;
        }

        double hue = hash % 360;
        return HslToRgb(hue, 0.68, 0.46);
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2.0;

        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        return Color.FromRgb(
            (byte)Math.Clamp((r1 + m) * 255, 0, 255),
            (byte)Math.Clamp((g1 + m) * 255, 0, 255),
            (byte)Math.Clamp((b1 + m) * 255, 0, 255));
    }

    // --- Suppression sécurisée vers la Corbeille Windows ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    public static bool MoveToRecycleBin(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
            return false;

        var op = new SHFILEOPSTRUCT
        {
            wFunc = 0x0003, // FO_DELETE
            pFrom = path + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x0400 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI
        };

        int result = SHFileOperation(ref op);
        return result == 0 && !op.fAnyOperationsAborted;
    }
}