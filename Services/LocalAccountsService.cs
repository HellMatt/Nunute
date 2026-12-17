using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nunute.Services;

public enum ProfileOriginType
{
    Local,
    DomainAd,
    EntraId,
    System,
    OrphanAccount,
    UnregisteredFolder
}

public enum ProfileSizeState
{
    NotScanned,
    Scanning,
    Scanned,
    AccessDenied,
    Missing,
    Cancelled
}

public sealed class LocalUserAccountItem
{
    public string Name { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Sid { get; init; } = string.Empty;
    public bool IsEnabled { get; init; }
    public bool IsLockedOut { get; init; }
    public bool IsAdmin { get; init; }
    public bool IsCurrentUser { get; init; }
    public bool IsBuiltIn { get; init; }
    public bool PasswordRequired { get; init; }
    public bool PasswordChangeable { get; init; }
    public bool PasswordExpires { get; init; }
    public DateTime? LastLogon { get; init; }
    public uint? NumberOfLogons { get; init; }
    public string ProfilePath { get; init; } = string.Empty;
    public bool IsLastActiveAdmin { get; set; }

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(FullName) && !FullName.Equals(Name, StringComparison.OrdinalIgnoreCase)
            ? $"{Name} ({FullName})"
            : Name;

    public string StatusLabel
    {
        get
        {
            if (IsLockedOut) return "Verrouillé";
            return IsEnabled ? "Actif" : "Désactivé";
        }
    }

    public string StatusColorHex
    {
        get
        {
            if (IsLockedOut) return "#F59E0B";
            return IsEnabled ? "#22C55E" : "#94A3B8";
        }
    }

    public string BadgesText
    {
        get
        {
            var badges = new List<string>();
            if (IsCurrentUser) badges.Add("Session actuelle");
            if (IsAdmin) badges.Add("Administrateur");
            if (IsBuiltIn) badges.Add("Compte intégré");
            return string.Join("  •  ", badges);
        }
    }

    public string PasswordPolicyText
    {
        get
        {
            var parts = new List<string>
            {
                PasswordRequired ? "Mot de passe requis" : "Mot de passe non requis",
                PasswordExpires ? "Expire" : "N'expire pas"
            };
            if (!PasswordChangeable)
                parts.Add("Non modifiable par l'utilisateur");
            return string.Join("  •  ", parts);
        }
    }

    public string LastLogonText => LastLogon.HasValue
        ? $"Dernière connexion : {LastLogon.Value:dd/MM/yyyy HH:mm}" + (NumberOfLogons.HasValue ? $" ({NumberOfLogons.Value})" : string.Empty)
        : "Dernière connexion : —";
}

public sealed class UserProfileItem : INotifyPropertyChanged
{
    private ProfileSizeState _sizeState = ProfileSizeState.NotScanned;
    private long _sizeBytes;
    private long _fileCount;
    private int _inaccessibleDirs;

    public string Sid { get; init; } = string.Empty;
    public string FolderPath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public ProfileOriginType Origin { get; init; }
    public bool ExistsOnDisk { get; init; }
    public bool IsBakKey { get; init; }
    public bool IsTemporary { get; init; }
    public bool IsCurrentUser { get; init; }
    public bool IsSystemProfile { get; init; }
    public DateTime? LastLoadedAt { get; init; }
    public string DiagnosticNote { get; init; } = string.Empty;

    public bool IsAnomalous =>
        IsBakKey ||
        IsTemporary ||
        !ExistsOnDisk ||
        Origin is ProfileOriginType.OrphanAccount or ProfileOriginType.UnregisteredFolder;

    public string OriginBadgeText
    {
        get
        {
            if (IsBakKey) return "Clé .bak";
            if (IsTemporary) return "Temporaire";
            if (!ExistsOnDisk) return "Dossier absent";

            return Origin switch
            {
                ProfileOriginType.Local => "Local",
                ProfileOriginType.DomainAd => "Domaine AD",
                ProfileOriginType.EntraId => "Entra ID",
                ProfileOriginType.System => "Système",
                ProfileOriginType.OrphanAccount => "Orphelin",
                ProfileOriginType.UnregisteredFolder => "Hors registre",
                _ => "Inconnu"
            };
        }
    }

    public string BadgeColorHex
    {
        get
        {
            if (IsBakKey || IsTemporary || !ExistsOnDisk || Origin == ProfileOriginType.OrphanAccount)
                return "#EF4444";
            if (Origin == ProfileOriginType.UnregisteredFolder)
                return "#F59E0B";
            if (Origin == ProfileOriginType.System)
                return "#64748B";
            if (Origin is ProfileOriginType.DomainAd or ProfileOriginType.EntraId)
                return "#6366F1";
            return "#0284C7";
        }
    }

    public string LastLoadedText => LastLoadedAt.HasValue
        ? $"Chargé le {LastLoadedAt.Value:dd/MM/yyyy HH:mm}"
        : "Dernier chargement : —";

    public ProfileSizeState SizeState
    {
        get => _sizeState;
        set
        {
            if (_sizeState == value) return;
            _sizeState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeFormatted));
            OnPropertyChanged(nameof(SizeDetails));
        }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes == value) return;
            _sizeBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeFormatted));
        }
    }

    public long FileCount
    {
        get => _fileCount;
        set
        {
            if (_fileCount == value) return;
            _fileCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDetails));
        }
    }

    public int InaccessibleDirs
    {
        get => _inaccessibleDirs;
        set
        {
            if (_inaccessibleDirs == value) return;
            _inaccessibleDirs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDetails));
        }
    }

    public string SizeFormatted => SizeState switch
    {
        ProfileSizeState.NotScanned => "Non calculé",
        ProfileSizeState.Scanning => "Calcul...",
        ProfileSizeState.Missing => "Absent",
        ProfileSizeState.AccessDenied => "Accès refusé",
        ProfileSizeState.Cancelled => "Annulé",
        _ => OptimizationService.FormatBytes(SizeBytes)
    };

    public string SizeDetails => SizeState switch
    {
        ProfileSizeState.Scanned => InaccessibleDirs > 0
            ? $"{FileCount} fich. ({InaccessibleDirs} refus)"
            : $"{FileCount} fich.",
        ProfileSizeState.AccessDenied => "Droits Admin requis",
        _ => string.Empty
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed class LocalAccountsSnapshot
{
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public string MachineName { get; init; } = Environment.MachineName;
    public string UsersRootPath { get; init; } = @"C:\Users";
    public bool RanAsAdmin { get; init; }
    public List<LocalUserAccountItem> Accounts { get; init; } = new();
    public List<string> ExternalAdminMembers { get; init; } = new();
    public List<UserProfileItem> Profiles { get; init; } = new();

    public int ActiveAccountsCount => Accounts.Count(a => a.IsEnabled);
    public int AdminAccountsCount => Accounts.Count(a => a.IsAdmin);
    public int AnomalousProfilesCount => Profiles.Count(p => !p.IsSystemProfile && p.IsAnomalous);
}

public sealed class LocalAccountsService
{
    private const string AdministratorsGroupSid = "S-1-5-32-544";
    private const string ProfileListKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private const uint TempProfileStateFlag = 0x8000;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> StandardIgnoredUserDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Public", "Default", "Default User", "All Users"
    };

    private static readonly Regex GroupMemberRegex = new(
        @"Domain=""((?:\\.|[^""])*)""\s*,\s*Name=""((?:\\.|[^""])*)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static string GetCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public Task<LocalAccountsSnapshot> LoadSnapshotAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            bool isAdmin = IsAdministrator();
            string currentSid = GetCurrentUserSid();
            string usersRoot = ResolveUsersRootDirectory();

            ct.ThrowIfCancellationRequested();
            var (localAdminNames, externalAdmins) = ReadLocalAdministratorsGroup();

            ct.ThrowIfCancellationRequested();
            var loginStats = ReadNetworkLoginProfiles();

            ct.ThrowIfCancellationRequested();
            var accounts = ReadLocalAccounts(localAdminNames, loginStats, currentSid);

            string localSidPrefix = ExtractLocalSidPrefix(accounts);

            ct.ThrowIfCancellationRequested();
            var profiles = ReadProfilesAndOrphans(accounts, localSidPrefix, usersRoot, currentSid);

            // Associe le chemin de profil connu à chaque compte local
            var profilePathBySid = profiles
                .Where(p => !p.IsBakKey && !string.IsNullOrWhiteSpace(p.Sid))
                .GroupBy(p => p.Sid, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().FolderPath, StringComparer.OrdinalIgnoreCase);

            var enrichedAccounts = accounts.Select(a =>
            {
                profilePathBySid.TryGetValue(a.Sid, out string? pPath);
                return new LocalUserAccountItem
                {
                    Name = a.Name,
                    FullName = a.FullName,
                    Description = a.Description,
                    Sid = a.Sid,
                    IsEnabled = a.IsEnabled,
                    IsLockedOut = a.IsLockedOut,
                    IsAdmin = a.IsAdmin,
                    IsCurrentUser = a.IsCurrentUser,
                    IsBuiltIn = a.IsBuiltIn,
                    PasswordRequired = a.PasswordRequired,
                    PasswordChangeable = a.PasswordChangeable,
                    PasswordExpires = a.PasswordExpires,
                    LastLogon = a.LastLogon,
                    NumberOfLogons = a.NumberOfLogons,
                    ProfilePath = pPath ?? string.Empty
                };
            }).ToList();

            var enabledAdmins = enrichedAccounts.Where(a => a.IsAdmin && a.IsEnabled).ToList();
            if (enabledAdmins.Count == 1)
                enabledAdmins[0].IsLastActiveAdmin = true;

            App.Logs.Info($"[Comptes] {enrichedAccounts.Count} compte(s) local(aux), {profiles.Count} profil(s) analysé(s).");

            return new LocalAccountsSnapshot
            {
                GeneratedAt = DateTime.Now,
                MachineName = Environment.MachineName,
                UsersRootPath = usersRoot,
                RanAsAdmin = isAdmin,
                Accounts = enrichedAccounts,
                ExternalAdminMembers = externalAdmins,
                Profiles = profiles
            };
        }, ct);
    }

    public async Task<(bool Ok, string Message)> SetAccountEnabledAsync(LocalUserAccountItem account, bool enable)
    {
        if (!IsAdministrator())
            return (false, "Droits administrateur requis pour modifier un compte local.");

        if (!enable && account.IsCurrentUser)
            return (false, "Impossible de désactiver le compte de la session actuellement ouverte.");

        if (!enable && account.IsLastActiveAdmin)
            return (false, "Action bloquée : il s'agit du dernier compte Administrateur local actif.");

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "net.exe"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("user");
        psi.ArgumentList.Add(account.Name);
        psi.ArgumentList.Add(enable ? "/active:yes" : "/active:no");

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Impossible d'exécuter net.exe.");

            await proc.WaitForExitAsync();
            App.Logs.Info($"[Comptes] Compte '{account.Name}' -> {(enable ? "activé" : "désactivé")} (code {proc.ExitCode}).");

            return proc.ExitCode switch
            {
                0 => (true, enable ? $"Compte « {account.Name} » activé." : $"Compte « {account.Name} » désactivé."),
                5 => (false, "Accès refusé (code 5). Vérifiez l'élévation administrateur."),
                _ => (false, $"net.exe a retourné le code {proc.ExitCode}.")
            };
        }
        catch (Exception ex)
        {
            return (false, $"Erreur lors de la modification : {ex.Message}");
        }
    }

    public Task<(long SizeBytes, long FileCount, int InaccessibleDirs, ProfileSizeState State)> MeasureProfileSizeAsync(
        string folderPath,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return (0L, 0L, 0, ProfileSizeState.Missing);

            long totalBytes = 0;
            long fileCount = 0;
            int inaccessibleDirs = 0;
            bool rootAccessDenied = false;

            var stack = new Stack<string>();
            stack.Push(folderPath);

            try
            {
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string current = stack.Pop();

                    try
                    {
                        var fileOpts = new System.IO.EnumerationOptions
						{
							IgnoreInaccessible = false,
							RecurseSubdirectories = false,
							AttributesToSkip = FileAttributes.ReparsePoint
						};

                        foreach (string file in Directory.EnumerateFiles(current, "*", fileOpts))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var fi = new FileInfo(file);
                                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                totalBytes += fi.Length;
                                fileCount++;
                            }
                            catch
                            {
                                // Fichier verrouillé ou supprimé pendant la lecture
                            }
                        }

                        foreach (string subDir in Directory.EnumerateDirectories(current, "*", fileOpts))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var attrs = File.GetAttributes(subDir);
                                if ((attrs & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                stack.Push(subDir);
                            }
                            catch
                            {
                                inaccessibleDirs++;
                            }
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (string.Equals(current, folderPath, StringComparison.OrdinalIgnoreCase))
                        {
                            rootAccessDenied = true;
                            break;
                        }
                        inaccessibleDirs++;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        inaccessibleDirs++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return (totalBytes, fileCount, inaccessibleDirs, ProfileSizeState.Cancelled);
            }

            if (rootAccessDenied && fileCount == 0)
                return (0L, 0L, inaccessibleDirs, ProfileSizeState.AccessDenied);

            return (totalBytes, fileCount, inaccessibleDirs, ProfileSizeState.Scanned);
        }, ct);
    }

    public Task ExportSnapshotAsync(string filePath, LocalAccountsSnapshot snapshot)
    {
        return Task.Run(() =>
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".json")
            {
                var payload = new
                {
                    snapshot.GeneratedAt,
                    snapshot.MachineName,
                    snapshot.UsersRootPath,
                    snapshot.RanAsAdmin,
                    Accounts = snapshot.Accounts.Select(a => new
                    {
                        a.Name,
                        a.FullName,
                        a.Sid,
                        Status = a.StatusLabel,
                        a.IsAdmin,
                        a.IsCurrentUser,
                        a.IsBuiltIn,
                        a.PasswordRequired,
                        a.PasswordExpires,
                        a.LastLogon,
                        a.ProfilePath,
                        a.Description
                    }),
                    snapshot.ExternalAdminMembers,
                    Profiles = snapshot.Profiles.Select(p => new
                    {
                        p.DisplayName,
                        p.Sid,
                        p.FolderPath,
                        Type = p.OriginBadgeText,
                        p.ExistsOnDisk,
                        p.IsBakKey,
                        p.IsTemporary,
                        p.IsAnomalous,
                        p.LastLoadedAt,
                        Size = p.SizeFormatted,
                        SizeBytes = p.SizeState == ProfileSizeState.Scanned ? p.SizeBytes : (long?)null,
                        p.DiagnosticNote
                    })
                };

                File.WriteAllText(filePath, JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8);
            }
            else
            {
                var sb = new StringBuilder();
                sb.AppendLine("=== COMPTES LOCAUX ===");
                sb.AppendLine("Nom;NomComplet;Statut;Admin;Integre;MdpRequis;MdpExpire;DerniereConnexion;SID;Profil");
                foreach (LocalUserAccountItem a in snapshot.Accounts)
                {
                    sb.AppendLine(string.Join(';',
                        CsvEscape(a.Name),
                        CsvEscape(a.FullName),
                        CsvEscape(a.StatusLabel),
                        a.IsAdmin ? "Oui" : "Non",
                        a.IsBuiltIn ? "Oui" : "Non",
                        a.PasswordRequired ? "Oui" : "Non",
                        a.PasswordExpires ? "Oui" : "Non",
                        a.LastLogon?.ToString("dd/MM/yyyy HH:mm") ?? string.Empty,
                        CsvEscape(a.Sid),
                        CsvEscape(a.ProfilePath)));
                }

                if (snapshot.ExternalAdminMembers.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Membres externes du groupe Administrateurs;" + CsvEscape(string.Join(", ", snapshot.ExternalAdminMembers)));
                }

                sb.AppendLine();
                sb.AppendLine("=== PROFILS WINDOWS ===");
                sb.AppendLine("Nom;Type;Anomalie;Chemin;Existe;DernierChargement;Taille;SID;Note");
                foreach (UserProfileItem p in snapshot.Profiles)
                {
                    sb.AppendLine(string.Join(';',
                        CsvEscape(p.DisplayName),
                        CsvEscape(p.OriginBadgeText),
                        p.IsAnomalous ? "Oui" : "Non",
                        CsvEscape(p.FolderPath),
                        p.ExistsOnDisk ? "Oui" : "Non",
                        p.LastLoadedAt?.ToString("dd/MM/yyyy HH:mm") ?? string.Empty,
                        CsvEscape(p.SizeFormatted),
                        CsvEscape(p.Sid),
                        CsvEscape(p.DiagnosticNote)));
                }

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }

            App.Logs.Info($"[Comptes] Export enregistré : {filePath}");
        });
    }

    public void OpenProfileFolder(string folderPath)
    {
        if (Directory.Exists(folderPath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true });
    }

    public bool OpenUsersManagementConsole()
    {
        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            string edition = key?.GetValue("EditionID", string.Empty)?.ToString() ?? string.Empty;

            if (edition.Contains("Core", StringComparison.OrdinalIgnoreCase))
            {
                // lusrmgr.msc n'est pas pris en charge sur les éditions Famille (Home)
                Process.Start(new ProcessStartInfo("netplwiz.exe") { UseShellExecute = true });
                return false;
            }

            Process.Start(new ProcessStartInfo("lusrmgr.msc") { UseShellExecute = true });
            return true;
        }
        catch
        {
            Process.Start(new ProcessStartInfo("netplwiz.exe") { UseShellExecute = true });
            return false;
        }
    }

    public void OpenUserProfilesDialog()
    {
        try
        {
            Process.Start(new ProcessStartInfo("SystemPropertiesAdvanced.exe") { UseShellExecute = true });
        }
        catch { }
    }

    public void OpenOtherUsersSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:otherusers") { UseShellExecute = true });
        }
        catch { }
    }

    #region Collecte WMI & Registre

    private static (HashSet<string> LocalAdminNames, List<string> ExternalAdmins) ReadLocalAdministratorsGroup()
    {
        var localAdmins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var externalAdmins = new List<string>();

        try
        {
            using var grpSearcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                $"SELECT Domain, Name FROM Win32_Group WHERE LocalAccount = True AND SID = '{AdministratorsGroupSid}'");

            using ManagementObject? adminGroup = grpSearcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (adminGroup is null)
                return (localAdmins, externalAdmins);

            string groupDomain = EscapeWqlString(adminGroup["Domain"]?.ToString() ?? Environment.MachineName);
            string groupName = EscapeWqlString(adminGroup["Name"]?.ToString() ?? "Administrators");
            string machine = Environment.MachineName;

            string refQuery = $"REFERENCES OF {{Win32_Group.Domain=\"{groupDomain}\",Name=\"{groupName}\"}} WHERE ResultClass=Win32_GroupUser";
            using var memSearcher = new ManagementObjectSearcher(@"root\CIMV2", refQuery);

            foreach (ManagementObject rel in memSearcher.Get())
            {
                using (rel)
                {
                    string part = rel["PartComponent"]?.ToString() ?? string.Empty;
                    Match m = GroupMemberRegex.Match(part);
                    if (!m.Success)
                        continue;

                    string memberDomain = UnescapeWqlString(m.Groups[1].Value);
                    string memberName = UnescapeWqlString(m.Groups[2].Value);

                    if (memberDomain.Equals(machine, StringComparison.OrdinalIgnoreCase))
                        localAdmins.Add(memberName);
                    else
                        externalAdmins.Add($"{memberDomain}\\{memberName}");
                }
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Comptes] Lecture du groupe Administrateurs partielle : {ex.Message}");
        }

        return (localAdmins, externalAdmins);
    }

    private static Dictionary<string, (DateTime? LastLogon, uint? NumLogons)> ReadNetworkLoginProfiles()
    {
        var map = new Dictionary<string, (DateTime?, uint?)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, LastLogon, NumberOfLogons FROM Win32_NetworkLoginProfile");

            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string rawName = obj["Name"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(rawName))
                        continue;

                    string shortName = rawName.Contains('\\') ? rawName[(rawName.LastIndexOf('\\') + 1)..] : rawName;
                    DateTime? lastLogon = TryGetCimDate(obj, "LastLogon");
                    uint? numLogons = obj["NumberOfLogons"] is not null ? Convert.ToUInt32(obj["NumberOfLogons"]) : null;

                    if (!map.TryGetValue(shortName, out var existing) ||
                        (lastLogon.HasValue && (!existing.Item1.HasValue || lastLogon > existing.Item1)))
                    {
                        map[shortName] = (lastLogon, numLogons);
                    }
                }
            }
        }
        catch { }

        return map;
    }

    private static List<LocalUserAccountItem> ReadLocalAccounts(
        HashSet<string> localAdminNames,
        Dictionary<string, (DateTime? LastLogon, uint? NumLogons)> loginStats,
        string currentSid)
    {
        var list = new List<LocalUserAccountItem>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, FullName, Description, SID, Disabled, Lockout, PasswordRequired, PasswordChangeable, PasswordExpires FROM Win32_UserAccount WHERE LocalAccount = True");

            foreach (ManagementObject u in searcher.Get())
            {
                using (u)
                {
                    string name = u["Name"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    string sid = u["SID"]?.ToString() ?? string.Empty;
                    bool disabled = u["Disabled"] is true;
                    loginStats.TryGetValue(name, out var stats);

                    bool isBuiltIn = sid.EndsWith("-500", StringComparison.Ordinal) ||
                                     sid.EndsWith("-501", StringComparison.Ordinal) ||
                                     sid.EndsWith("-503", StringComparison.Ordinal) ||
                                     sid.EndsWith("-504", StringComparison.Ordinal);

                    list.Add(new LocalUserAccountItem
                    {
                        Name = name,
                        FullName = u["FullName"]?.ToString() ?? string.Empty,
                        Description = u["Description"]?.ToString() ?? string.Empty,
                        Sid = sid,
                        IsEnabled = !disabled,
                        IsLockedOut = u["Lockout"] is true,
                        IsAdmin = localAdminNames.Contains(name),
                        IsCurrentUser = !string.IsNullOrEmpty(currentSid) && sid.Equals(currentSid, StringComparison.OrdinalIgnoreCase),
                        IsBuiltIn = isBuiltIn,
                        PasswordRequired = u["PasswordRequired"] is true,
                        PasswordChangeable = u["PasswordChangeable"] is true,
                        PasswordExpires = u["PasswordExpires"] is true,
                        LastLogon = stats.LastLogon,
                        NumberOfLogons = stats.NumLogons
                    });
                }
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Comptes] Erreur lecture Win32_UserAccount : {ex.Message}");
        }

        return list
            .OrderByDescending(a => a.IsCurrentUser)
            .ThenByDescending(a => a.IsEnabled)
            .ThenByDescending(a => a.IsAdmin)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<UserProfileItem> ReadProfilesAndOrphans(
        List<LocalUserAccountItem> localAccounts,
        string localSidPrefix,
        string usersRoot,
        string currentSid)
    {
        var profiles = new List<UserProfileItem>();
        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localAccountBySid = localAccounts
            .Where(a => !string.IsNullOrEmpty(a.Sid))
            .ToDictionary(a => a.Sid, a => a, StringComparer.OrdinalIgnoreCase);

        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? profileList = hklm.OpenSubKey(ProfileListKeyPath, writable: false);
            if (profileList is not null)
            {
                foreach (string subKeyName in profileList.GetSubKeyNames())
                {
                    using RegistryKey? pk = profileList.OpenSubKey(subKeyName, writable: false);
                    if (pk is null)
                        continue;

                    string rawPath = pk.GetValue("ProfileImagePath", string.Empty)?.ToString() ?? string.Empty;
                    string expandedPath = string.IsNullOrWhiteSpace(rawPath)
                        ? string.Empty
                        : Environment.ExpandEnvironmentVariables(rawPath);
                    string normalizedPath = NormalizePath(expandedPath);

                    if (!string.IsNullOrEmpty(normalizedPath))
                        knownPaths.Add(normalizedPath);

                    bool isBak = subKeyName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase);
                    string cleanSid = isBak ? subKeyName[..^4] : subKeyName;
                    bool isSystem = cleanSid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20";
                    bool exists = !string.IsNullOrEmpty(normalizedPath) && Directory.Exists(normalizedPath);

                    uint state = TryReadDword(pk, "State");
                    string folderLeaf = string.IsNullOrEmpty(normalizedPath) ? string.Empty : Path.GetFileName(normalizedPath);
                    bool isTemp = (state & TempProfileStateFlag) != 0 ||
                                  folderLeaf.Equals("TEMP", StringComparison.OrdinalIgnoreCase) ||
                                  folderLeaf.StartsWith("TEMP.", StringComparison.OrdinalIgnoreCase);

                    DateTime? lastLoaded = ReadProfileLoadTime(pk);

                    ProfileOriginType origin;
                    string displayName = !string.IsNullOrEmpty(folderLeaf) ? folderLeaf : cleanSid;
                    var notes = new List<string>();

                    if (isSystem)
                    {
                        origin = ProfileOriginType.System;
                        displayName = cleanSid switch
                        {
                            "S-1-5-18" => "SYSTEM (S-1-5-18)",
                            "S-1-5-19" => "LOCAL SERVICE (S-1-5-19)",
                            "S-1-5-20" => "NETWORK SERVICE (S-1-5-20)",
                            _ => displayName
                        };
                    }
                    else if (localAccountBySid.TryGetValue(cleanSid, out LocalUserAccountItem? acc))
                    {
                        origin = ProfileOriginType.Local;
                        displayName = string.IsNullOrEmpty(folderLeaf) ? acc.Name : $"{folderLeaf} ({acc.Name})";
                    }
                    else if (cleanSid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase))
                    {
                        origin = ProfileOriginType.EntraId;
                        notes.Add("Compte cloud Microsoft Entra ID");
                    }
                    else if (cleanSid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(localSidPrefix) &&
                            cleanSid.StartsWith(localSidPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            origin = ProfileOriginType.OrphanAccount;
                            notes.Add("Compte local supprimé mais clé de profil encore présente");
                        }
                        else
                        {
                            origin = ProfileOriginType.DomainAd;
                            notes.Add("Compte de domaine Active Directory");
                        }
                    }
                    else
                    {
                        origin = ProfileOriginType.OrphanAccount;
                        notes.Add("SID non rattaché à un compte local actif");
                    }

                    if (isBak) notes.Add("Clé de sauvegarde .bak détectée (conflit de chargement de profil)");
                    if (isTemp) notes.Add("Profil temporaire Windows — risque de perte de données à la déconnexion");
                    if (!exists && !isSystem) notes.Add("Le dossier de profil n'existe plus sur le disque");

                    profiles.Add(new UserProfileItem
                    {
                        Sid = subKeyName,
                        FolderPath = normalizedPath,
                        DisplayName = displayName,
                        Origin = origin,
                        ExistsOnDisk = exists,
                        IsBakKey = isBak,
                        IsTemporary = isTemp,
                        IsCurrentUser = !isBak && !string.IsNullOrEmpty(currentSid) &&
                                        cleanSid.Equals(currentSid, StringComparison.OrdinalIgnoreCase),
                        IsSystemProfile = isSystem,
                        LastLoadedAt = lastLoaded,
                        DiagnosticNote = string.Join("  •  ", notes),
                        SizeState = exists ? ProfileSizeState.NotScanned : ProfileSizeState.Missing
                    });
                }
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Comptes] Erreur lecture ProfileList : {ex.Message}");
        }

        // Détecte les dossiers présents dans C:\Users mais absents de ProfileList
        if (Directory.Exists(usersRoot))
        {
            try
            {
                foreach (string dir in Directory.GetDirectories(usersRoot))
                {
                    string leaf = Path.GetFileName(dir);
                    if (StandardIgnoredUserDirs.Contains(leaf))
                        continue;

                    try
                    {
                        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                            continue;
                    }
                    catch { continue; }

                    string normalized = NormalizePath(dir);
                    if (knownPaths.Contains(normalized))
                        continue;

                    bool isTempDir = leaf.Equals("TEMP", StringComparison.OrdinalIgnoreCase) ||
                                     leaf.StartsWith("TEMP.", StringComparison.OrdinalIgnoreCase);

                    profiles.Add(new UserProfileItem
                    {
                        Sid = "Non référencé",
                        FolderPath = normalized,
                        DisplayName = leaf,
                        Origin = ProfileOriginType.UnregisteredFolder,
                        ExistsOnDisk = true,
                        IsTemporary = isTempDir,
                        DiagnosticNote = isTempDir
                            ? "Dossier temporaire résiduel absent du registre ProfileList"
                            : "Dossier présent dans Users mais non référencé dans ProfileList (reste d'un ancien profil)"
                    });
                }
            }
            catch (Exception ex)
            {
                App.Logs.Info($"[Comptes] Énumération {usersRoot} impossible : {ex.Message}");
            }
        }

        return profiles
            .OrderBy(p => p.IsSystemProfile)
            .ThenByDescending(p => p.IsAnomalous)
            .ThenByDescending(p => p.IsCurrentUser)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ResolveUsersRootDirectory()
    {
        try
        {
            string currentProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string? parent = Directory.GetParent(currentProfile)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                return parent;
        }
        catch { }

        string sysDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
        return Path.Combine(sysDrive + Path.DirectorySeparatorChar, "Users");
    }

    private static string ExtractLocalSidPrefix(List<LocalUserAccountItem> accounts)
    {
        string? sampleSid = accounts.Select(a => a.Sid).FirstOrDefault(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal));
        if (string.IsNullOrEmpty(sampleSid))
            return string.Empty;

        int lastDash = sampleSid.LastIndexOf('-');
        return lastDash > 0 ? sampleSid[..(lastDash + 1)] : string.Empty;
    }

    private static uint TryReadDword(RegistryKey key, string name)
    {
        try
        {
            object? raw = key.GetValue(name, null);
            if (raw is int i) return unchecked((uint)i);
            if (raw is not null) return Convert.ToUInt32(raw);
        }
        catch { }
        return 0;
    }

    private static DateTime? ReadProfileLoadTime(RegistryKey key)
    {
        try
        {
            object? lowObj = key.GetValue("LocalProfileLoadTimeLow", null);
            object? highObj = key.GetValue("LocalProfileLoadTimeHigh", null);
            if (lowObj is null || highObj is null)
                return null;

            uint low = lowObj is int il ? unchecked((uint)il) : Convert.ToUInt32(lowObj);
            uint high = highObj is int ih ? unchecked((uint)ih) : Convert.ToUInt32(highObj);
            long fileTime = ((long)high << 32) | low;
            return fileTime > 0 ? DateTime.FromFileTime(fileTime) : null;
        }
        catch
        {
            return null;
        }
    }

    private static DateTime? TryGetCimDate(ManagementObject obj, string name)
    {
        try
        {
            string? raw = obj[name]?.ToString();
            if (string.IsNullOrWhiteSpace(raw) || raw.Contains('*') || raw.StartsWith("0000", StringComparison.Ordinal))
                return null;

            return ManagementDateTimeConverter.ToDateTime(raw);
        }
        catch { return null; }
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static string EscapeWqlString(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string UnescapeWqlString(string value) =>
        value.Replace("\\\"", "\"").Replace("\\\\", "\\");

    private static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    #endregion
}