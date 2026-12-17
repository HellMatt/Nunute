using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nunute.Services;

public enum SecurityCheckLevel
{
    Ok,
    Warning,
    Critical,
    Info,
    AdminRequired
}

public sealed class SecurityCheckItem
{
    public string Category { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public SecurityCheckLevel Level { get; init; }

    public string BadgeText => Level switch
    {
        SecurityCheckLevel.Ok => "OK",
        SecurityCheckLevel.Warning => "Attention",
        SecurityCheckLevel.Critical => "Critique",
        SecurityCheckLevel.AdminRequired => "Admin requis",
        _ => "Info"
    };

    public string ColorHex => Level switch
    {
        SecurityCheckLevel.Ok => "#22C55E",
        SecurityCheckLevel.Warning => "#F59E0B",
        SecurityCheckLevel.Critical => "#EF4444",
        SecurityCheckLevel.AdminRequired => "#64748B",
        _ => "#0284C7"
    };
}

public sealed class BitLockerRecoveryKey
{
    public string ProtectorId { get; init; } = string.Empty;
    public string ClearKey { get; init; } = string.Empty;

    public string MaskedKey
    {
        get
        {
            if (string.IsNullOrEmpty(ClearKey))
                return "—";

            string[] groups = ClearKey.Split('-');
            if (groups.Length <= 2)
                return new string('•', Math.Min(ClearKey.Length, 12));

            return string.Join('-', groups.Select((g, idx) =>
                idx == groups.Length - 1 ? g : new string('•', g.Length)));
        }
    }
}

public sealed class BitLockerVolumeInfo
{
    public string DriveLetter { get; init; } = string.Empty;
    public string VolumeTypeLabel { get; init; } = string.Empty;
    public string ConversionLabel { get; init; } = string.Empty;
    public string ProtectionLabel { get; init; } = string.Empty;
    public string ProtectionColorHex { get; init; } = "#64748B";
    public string EncryptionMethodLabel { get; init; } = "—";
    public uint? EncryptionPercentage { get; init; }
    public List<string> ProtectorTypes { get; init; } = new();
    public List<BitLockerRecoveryKey> RecoveryKeys { get; init; } = new();

    public string HeaderTitle => string.IsNullOrWhiteSpace(VolumeTypeLabel)
        ? DriveLetter
        : $"{DriveLetter} ({VolumeTypeLabel})";

    public string SummaryLine
    {
        get
        {
            var parts = new List<string> { ConversionLabel };
            if (EncryptionPercentage.HasValue)
                parts.Add($"{EncryptionPercentage.Value} %");
            if (!string.IsNullOrWhiteSpace(EncryptionMethodLabel) && EncryptionMethodLabel != "Aucun")
                parts.Add(EncryptionMethodLabel);
            return string.Join("  •  ", parts);
        }
    }

    public string ProtectorsLine => ProtectorTypes.Count > 0
        ? $"Protecteurs : {string.Join(", ", ProtectorTypes)}"
        : "Protecteurs : aucun";
}

public sealed class SecurityAuditReport
{
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public string MachineName { get; init; } = Environment.MachineName;
    public bool RanAsAdmin { get; init; }
    public List<SecurityCheckItem> Checks { get; init; } = new();
    public List<BitLockerVolumeInfo> BitLockerVolumes { get; init; } = new();
    public string BitLockerNote { get; init; } = string.Empty;

    public int OkCount => Checks.Count(c => c.Level == SecurityCheckLevel.Ok);
    public int WarningCount => Checks.Count(c => c.Level == SecurityCheckLevel.Warning);
    public int CriticalCount => Checks.Count(c => c.Level == SecurityCheckLevel.Critical);
    public int AdminSkippedCount => Checks.Count(c => c.Level == SecurityCheckLevel.AdminRequired);
}

public sealed class SecurityAuditService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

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

    public Task<SecurityAuditReport> RunAuditAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            bool isAdmin = IsAdministrator();
            var checks = new List<SecurityCheckItem>();

            ct.ThrowIfCancellationRequested();
            checks.AddRange(ReadDefenderChecks());

            ct.ThrowIfCancellationRequested();
            checks.AddRange(ReadSecurityCenterAvChecks());

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadFirewallCheck());

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadUacCheck());

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadSmartScreenCheck());

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadSecureBootCheck());

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadTpmCheck(isAdmin));

            ct.ThrowIfCancellationRequested();
            checks.Add(ReadLatestHotFixCheck());

            ct.ThrowIfCancellationRequested();
            var (volumes, blNote) = ReadBitLockerVolumes(isAdmin);

            App.Logs.Info($"[Audit Sécurité] Terminé : {checks.Count} contrôles, {volumes.Count} volume(s) BitLocker lus (Admin={isAdmin}).");

            return new SecurityAuditReport
            {
                GeneratedAt = DateTime.Now,
                MachineName = Environment.MachineName,
                RanAsAdmin = isAdmin,
                Checks = checks,
                BitLockerVolumes = volumes,
                BitLockerNote = blNote
            };
        }, ct);
    }

    public Task ExportReportAsync(string filePath, SecurityAuditReport report, bool includeRecoveryKeys)
    {
        return Task.Run(() =>
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".json")
            {
                var payload = new
                {
                    report.GeneratedAt,
                    report.MachineName,
                    report.RanAsAdmin,
                    Summary = new
                    {
                        report.OkCount,
                        report.WarningCount,
                        report.CriticalCount,
                        report.AdminSkippedCount
                    },
                    Checks = report.Checks.Select(c => new
                    {
                        c.Category,
                        c.Title,
                        Status = c.BadgeText,
                        c.Value,
                        c.Details
                    }),
                    report.BitLockerNote,
                    BitLockerVolumes = report.BitLockerVolumes.Select(v => new
                    {
                        v.DriveLetter,
                        v.VolumeTypeLabel,
                        v.ProtectionLabel,
                        v.ConversionLabel,
                        v.EncryptionPercentage,
                        v.EncryptionMethodLabel,
                        v.ProtectorTypes,
                        RecoveryKeys = includeRecoveryKeys
                            ? v.RecoveryKeys.Select(k => new { k.ProtectorId, RecoveryPassword = k.ClearKey }).ToList()
                            : null
                    })
                };

                File.WriteAllText(filePath, JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8);
            }
            else
            {
                bool isMd = ext == ".md";
                var sb = new StringBuilder();
                sb.AppendLine(isMd
                    ? $"# Audit sécurité & BitLocker — {report.MachineName}"
                    : $"AUDIT SÉCURITÉ & BITLOCKER — {report.MachineName}");
                sb.AppendLine($"Généré le : {report.GeneratedAt:dd/MM/yyyy HH:mm:ss}");
                sb.AppendLine($"Exécution : {(report.RanAsAdmin ? "Administrateur" : "Utilisateur standard")}");
                sb.AppendLine($"Résumé : {report.OkCount} OK | {report.WarningCount} Attention | {report.CriticalCount} Critique | {report.AdminSkippedCount} Admin requis");
                sb.AppendLine();

                sb.AppendLine(isMd ? "## Contrôles de sécurité" : "=== CONTRÔLES DE SÉCURITÉ ===");
                foreach (SecurityCheckItem c in report.Checks)
                {
                    string prefix = isMd ? "- " : "• ";
                    sb.AppendLine($"{prefix}[{c.BadgeText}] {c.Title} : {c.Value}");
                    if (!string.IsNullOrWhiteSpace(c.Details))
                        sb.AppendLine($"  {c.Details}");
                }

                sb.AppendLine();
                sb.AppendLine(isMd ? "## Chiffrement BitLocker" : "=== CHIFFREMENT BITLOCKER ===");
                if (!string.IsNullOrWhiteSpace(report.BitLockerNote))
                    sb.AppendLine(report.BitLockerNote);

                foreach (BitLockerVolumeInfo v in report.BitLockerVolumes)
                {
                    string prefix = isMd ? "- " : "• ";
                    sb.AppendLine($"{prefix}{v.HeaderTitle} : {v.ProtectionLabel} | {v.SummaryLine}");
                    sb.AppendLine($"  {v.ProtectorsLine}");

                    if (includeRecoveryKeys && v.RecoveryKeys.Count > 0)
                    {
                        foreach (BitLockerRecoveryKey k in v.RecoveryKeys)
                            sb.AppendLine($"  Clé de récupération ({k.ProtectorId}) : {k.ClearKey}");
                    }
                }

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }

            App.Logs.Info($"[Audit Sécurité] Rapport exporté ({(includeRecoveryKeys ? "avec" : "sans")} clés BitLocker) : {filePath}");
        });
    }

    public void OpenWindowsSecurity() => TryStartShell("windowsdefender:");
    public void OpenFirewallPanel() => TryStartShell("firewall.cpl");
    public void OpenTpmConsole() => TryStartShell("tpm.msc");

    public void OpenBitLockerPanel()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "control.exe"),
                Arguments = "/name Microsoft.BitLockerDriveEncryption",
                UseShellExecute = true
            });
        }
        catch { }
    }

    #region Contrôles sécurité

    private static List<SecurityCheckItem> ReadDefenderChecks()
    {
        var list = new List<SecurityCheckItem>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_MpComputerStatus"));
            ManagementObject? status = searcher.Get().Cast<ManagementObject>().FirstOrDefault();

            if (status is null)
            {
                list.Add(new SecurityCheckItem
                {
                    Category = "Antivirus",
                    Title = "Microsoft Defender",
                    Value = "Statut indisponible",
                    Details = "Aucune instance MSFT_MpComputerStatus retournée.",
                    Level = SecurityCheckLevel.Info
                });
                return list;
            }

            using (status)
            {
                bool avEnabled = TryGetBool(status, "AntivirusEnabled") == true;
                bool rtpEnabled = TryGetBool(status, "RealTimeProtectionEnabled") == true;
                bool behaviorEnabled = TryGetBool(status, "BehaviorMonitorEnabled") == true;
                bool? tamperProtected = TryGetBool(status, "IsTamperProtected");
                string sigVersion = TryGetString(status, "AntivirusSignatureVersion") ?? "—";
                DateTime? sigUpdated = TryGetCimDate(status, "AntivirusSignatureLastUpdated");
                DateTime? lastQuickScan = TryGetCimDate(status, "QuickScanEndTime");
                uint? sigAge = TryGetUInt(status, "AntivirusSignatureAge");

                SecurityCheckLevel mainLevel = avEnabled && rtpEnabled
                    ? (sigAge.HasValue && sigAge.Value > 7 ? SecurityCheckLevel.Warning : SecurityCheckLevel.Ok)
                    : SecurityCheckLevel.Warning;

                string mainVal = !avEnabled
                    ? "Désactivé (ou antivirus tiers actif)"
                    : rtpEnabled ? "Actif — Protection temps réel OK" : "Actif — Temps réel désactivé";

                var details = new List<string>
                {
                    $"Signatures : {sigVersion}" + (sigUpdated.HasValue ? $" ({sigUpdated.Value:dd/MM/yyyy HH:mm})" : string.Empty)
                };
                if (sigAge.HasValue && sigAge.Value > 0 && sigAge.Value < 1000)
                    details.Add($"Âge : {sigAge.Value} j.");
                details.Add($"Analyse comportementale : {(behaviorEnabled ? "Oui" : "Non")}");
                if (tamperProtected.HasValue)
                    details.Add($"Protection falsifications : {(tamperProtected.Value ? "Oui" : "Non")}");
                if (lastQuickScan.HasValue && lastQuickScan.Value.Year > 2000)
                    details.Add($"Dernière analyse rapide : {lastQuickScan.Value:dd/MM/yyyy}");

                list.Add(new SecurityCheckItem
                {
                    Category = "Antivirus",
                    Title = "Microsoft Defender",
                    Value = mainVal,
                    Details = string.Join("  •  ", details),
                    Level = mainLevel
                });
            }
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            list.Add(new SecurityCheckItem
            {
                Category = "Antivirus",
                Title = "Microsoft Defender",
                Value = "Accès restreint",
                Details = "Relancez Nunute en administrateur pour interroger Defender.",
                Level = SecurityCheckLevel.AdminRequired
            });
        }
        catch (Exception ex)
        {
            list.Add(new SecurityCheckItem
            {
                Category = "Antivirus",
                Title = "Microsoft Defender",
                Value = "Indisponible",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            });
        }

        return list;
    }

    private static List<SecurityCheckItem> ReadSecurityCenterAvChecks()
    {
        var list = new List<SecurityCheckItem>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\SecurityCenter2");
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT displayName, productState FROM AntiVirusProduct"));
            var products = new List<(string Name, bool Enabled, bool UpToDate)>();

            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string name = TryGetString(obj, "displayName") ?? "Antivirus inconnu";
                    uint state = TryGetUInt(obj, "productState") ?? 0;

                    uint enabledNibble = (state >> 12) & 0xF;
                    uint sigNibble = (state >> 4) & 0xF;
                    bool isEnabled = enabledNibble == 1;
                    bool isUpToDate = sigNibble == 0;
                    products.Add((name, isEnabled, isUpToDate));
                }
            }

            if (products.Count > 0)
            {
                bool anyEnabled = products.Any(p => p.Enabled);
                string summary = string.Join("  •  ", products.Select(p =>
                    $"{p.Name} ({(p.Enabled ? "Actif" : "Inactif")}, {(p.UpToDate ? "à jour" : "obsolète")})"));

                list.Add(new SecurityCheckItem
                {
                    Category = "Antivirus",
                    Title = "Produits antivirus enregistrés (SecurityCenter2)",
                    Value = $"{products.Count} produit(s) détecté(s)",
                    Details = summary,
                    Level = anyEnabled ? SecurityCheckLevel.Ok : SecurityCheckLevel.Critical
                });
            }
        }
        catch
        {
            // Espace de noms absent sur Windows Server ou accès restreint
        }

        return list;
    }

    private static SecurityCheckItem ReadFirewallCheck()
    {
        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            bool? domain = ReadDwordBool(hklm, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile", "EnableFirewall");
            bool? priv = ReadDwordBool(hklm, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall");
            bool? pub = ReadDwordBool(hklm, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile", "EnableFirewall");

            int onCount = new[] { domain, priv, pub }.Count(x => x == true);
            SecurityCheckLevel level = onCount == 3
                ? SecurityCheckLevel.Ok
                : onCount == 0 ? SecurityCheckLevel.Critical : SecurityCheckLevel.Warning;

            string Fmt(bool? b) => b.HasValue ? (b.Value ? "Actif" : "Désactivé") : "—";

            return new SecurityCheckItem
            {
                Category = "Réseau",
                Title = "Pare-feu Windows Defender",
                Value = onCount == 3 ? "Actif sur les 3 profils" : $"{onCount}/3 profils actifs",
                Details = $"Domaine : {Fmt(domain)}  •  Privé : {Fmt(priv)}  •  Public : {Fmt(pub)}",
                Level = level
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Réseau",
                Title = "Pare-feu Windows Defender",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    private static SecurityCheckItem ReadUacCheck()
    {
        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", writable: false);
            if (key is null)
            {
                return new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Contrôle de compte utilisateur (UAC)",
                    Value = "Clé introuvable",
                    Level = SecurityCheckLevel.Info
                };
            }

            int enableLua = Convert.ToInt32(key.GetValue("EnableLUA", 0));
            int promptAdmin = Convert.ToInt32(key.GetValue("ConsentPromptBehaviorAdmin", 5));
            int secureDesktop = Convert.ToInt32(key.GetValue("PromptOnSecureDesktop", 1));

            if (enableLua == 0)
            {
                return new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Contrôle de compte utilisateur (UAC)",
                    Value = "Désactivé",
                    Details = "EnableLUA = 0 : élévations de privilèges non filtrées.",
                    Level = SecurityCheckLevel.Critical
                };
            }

            string promptDesc = promptAdmin switch
            {
                0 => "Aucune invite (élévation silencieuse)",
                1 => "Mot de passe requis sur bureau sécurisé",
                2 => "Toujours notifier (niveau maximal)",
                3 => "Mot de passe requis",
                4 => "Confirmation requise",
                5 => "Défaut Windows (applications non-Windows)",
                _ => $"Code {promptAdmin}"
            };

            return new SecurityCheckItem
            {
                Category = "Système",
                Title = "Contrôle de compte utilisateur (UAC)",
                Value = promptAdmin == 0 ? "Actif (sans invite)" : "Actif",
                Details = $"{promptDesc}  •  Bureau sécurisé : {(secureDesktop == 1 ? "Oui" : "Non")}",
                Level = promptAdmin == 0 ? SecurityCheckLevel.Warning : SecurityCheckLevel.Ok
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Système",
                Title = "Contrôle de compte utilisateur (UAC)",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    private static SecurityCheckItem ReadSmartScreenCheck()
    {
        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? policyKey = hklm.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System", writable: false);
            object? policyVal = policyKey?.GetValue("EnableSmartScreen", null);
            if (policyVal is not null && Convert.ToInt32(policyVal) == 0)
            {
                return new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Microsoft Defender SmartScreen",
                    Value = "Désactivé (stratégie)",
                    Details = "Désactivé via HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\System (EnableSmartScreen = 0).",
                    Level = SecurityCheckLevel.Warning
                };
            }

            using RegistryKey? expKey = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", writable: false);
            string mode = expKey?.GetValue("SmartScreenEnabled", string.Empty)?.ToString() ?? string.Empty;

            return mode.ToLowerInvariant() switch
            {
                "off" => new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Microsoft Defender SmartScreen",
                    Value = "Désactivé",
                    Details = "SmartScreenEnabled = Off.",
                    Level = SecurityCheckLevel.Warning
                },
                "block" or "requireadmin" => new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Microsoft Defender SmartScreen",
                    Value = $"Actif ({mode})",
                    Details = "Bloque les applications et fichiers non reconnus.",
                    Level = SecurityCheckLevel.Ok
                },
                "warn" => new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Microsoft Defender SmartScreen",
                    Value = "Actif (Avertissement)",
                    Details = "Alerte avant l'exécution d'applications non reconnues.",
                    Level = SecurityCheckLevel.Ok
                },
                _ => new SecurityCheckItem
                {
                    Category = "Système",
                    Title = "Microsoft Defender SmartScreen",
                    Value = "Configuré par défaut",
                    Details = string.IsNullOrEmpty(mode) ? "Valeur par défaut Windows (non forcée)." : $"Valeur : {mode}",
                    Level = SecurityCheckLevel.Info
                }
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Système",
                Title = "Microsoft Defender SmartScreen",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    private static SecurityCheckItem ReadSecureBootCheck()
    {
        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", writable: false);
            if (key is null)
            {
                return new SecurityCheckItem
                {
                    Category = "Plateforme",
                    Title = "Démarrage sécurisé (Secure Boot)",
                    Value = "Non supporté / BIOS Legacy",
                    Details = "La clé SecureBoot\\State n'existe pas sur cette machine.",
                    Level = SecurityCheckLevel.Warning
                };
            }

            object? raw = key.GetValue("UEFISecureBootEnabled", null);
            bool enabled = raw is not null && Convert.ToInt32(raw) == 1;

            return new SecurityCheckItem
            {
                Category = "Plateforme",
                Title = "Démarrage sécurisé (Secure Boot)",
                Value = enabled ? "Activé" : "Désactivé",
                Details = enabled ? "Signature de démarrage UEFI vérifiée." : "UEFISecureBootEnabled = 0 dans le firmware UEFI.",
                Level = enabled ? SecurityCheckLevel.Ok : SecurityCheckLevel.Warning
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Plateforme",
                Title = "Démarrage sécurisé (Secure Boot)",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    private static SecurityCheckItem ReadTpmCheck(bool isAdmin)
    {
        if (!isAdmin)
        {
            return new SecurityCheckItem
            {
                Category = "Plateforme",
                Title = "Module TPM (Trusted Platform Module)",
                Value = "Droits administrateur requis",
                Details = "L'interrogation de Win32_Tpm nécessite une session élevée.",
                Level = SecurityCheckLevel.AdminRequired
            };
        }

        try
        {
            var scope = new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftTpm");
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_Tpm"));
            ManagementObject? tpm = searcher.Get().Cast<ManagementObject>().FirstOrDefault();

            if (tpm is null)
            {
                return new SecurityCheckItem
                {
                    Category = "Plateforme",
                    Title = "Module TPM (Trusted Platform Module)",
                    Value = "Absent ou désactivé dans le BIOS",
                    Details = "Aucune puce TPM détectée via Win32_Tpm.",
                    Level = SecurityCheckLevel.Warning
                };
            }

            using (tpm)
            {
                bool enabled = TryGetBool(tpm, "IsEnabled_InitialValue") == true;
                bool activated = TryGetBool(tpm, "IsActivated_InitialValue") == true;
                bool owned = TryGetBool(tpm, "IsOwned_InitialValue") == true;
                string spec = TryGetString(tpm, "SpecVersion") ?? "Inconnue";
                string shortSpec = spec.Split(',')[0].Trim();

                bool ready = enabled && activated;
                SecurityCheckLevel level = ready
                    ? (shortSpec.StartsWith("2.") ? SecurityCheckLevel.Ok : SecurityCheckLevel.Warning)
                    : SecurityCheckLevel.Warning;

                return new SecurityCheckItem
                {
                    Category = "Plateforme",
                    Title = "Module TPM (Trusted Platform Module)",
                    Value = ready ? $"TPM {shortSpec} — Prêt" : $"TPM {shortSpec} — Inactif",
                    Details = $"Activé : {(enabled ? "Oui" : "Non")}  •  Actif : {(activated ? "Oui" : "Non")}  •  Possédé : {(owned ? "Oui" : "Non")}  •  Spec : {spec}",
                    Level = level
                };
            }
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace)
        {
            return new SecurityCheckItem
            {
                Category = "Plateforme",
                Title = "Module TPM (Trusted Platform Module)",
                Value = "Non supporté",
                Details = "Espace de noms MicrosoftTpm absent.",
                Level = SecurityCheckLevel.Warning
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Plateforme",
                Title = "Module TPM (Trusted Platform Module)",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    private static SecurityCheckItem ReadLatestHotFixCheck()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering");

            string? bestKb = null;
            string? bestDesc = null;
            DateTime bestDate = DateTime.MinValue;
            int total = 0;

            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    total++;
                    string kb = TryGetString(obj, "HotFixID") ?? string.Empty;
                    string desc = TryGetString(obj, "Description") ?? string.Empty;
                    string rawDate = TryGetString(obj, "InstalledOn") ?? string.Empty;

                    DateTime parsed = DateTime.MinValue;
                    if (!string.IsNullOrWhiteSpace(rawDate))
                    {
                        if (!DateTime.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                            DateTime.TryParse(rawDate, CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed);
                    }

                    if (parsed > bestDate)
                    {
                        bestDate = parsed;
                        bestKb = kb;
                        bestDesc = desc;
                    }
                }
            }

            if (bestKb is null)
            {
                return new SecurityCheckItem
                {
                    Category = "Mises à jour",
                    Title = "Dernier correctif Windows (HotFix)",
                    Value = total > 0 ? $"{total} correctif(s) sans date" : "Aucun correctif détecté",
                    Level = SecurityCheckLevel.Info
                };
            }

            int daysAgo = Math.Max(0, (DateTime.Now.Date - bestDate.Date).Days);
            SecurityCheckLevel level = daysAgo <= 45
                ? SecurityCheckLevel.Ok
                : daysAgo <= 90 ? SecurityCheckLevel.Warning : SecurityCheckLevel.Critical;

            return new SecurityCheckItem
            {
                Category = "Mises à jour",
                Title = "Dernier correctif Windows (HotFix)",
                Value = $"{bestKb} — {bestDate:dd/MM/yyyy}",
                Details = $"{bestDesc}  •  Installé il y a {daysAgo} jour(s)  •  Total : {total} correctif(s)",
                Level = level
            };
        }
        catch (Exception ex)
        {
            return new SecurityCheckItem
            {
                Category = "Mises à jour",
                Title = "Dernier correctif Windows (HotFix)",
                Value = "Erreur de lecture",
                Details = ex.Message,
                Level = SecurityCheckLevel.Info
            };
        }
    }

    #endregion

    #region Chiffrement BitLocker

    private static (List<BitLockerVolumeInfo> Volumes, string Note) ReadBitLockerVolumes(bool isAdmin)
    {
        if (!isAdmin)
        {
            return (
                new List<BitLockerVolumeInfo>(),
                "Droits administrateur requis pour lire l'état BitLocker et les clés de récupération."
            );
        }

        var volumes = new List<BitLockerVolumeInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption");
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_EncryptableVolume"));
            foreach (ManagementObject vol in searcher.Get())
            {
                using (vol)
                {
                    string drive = TryGetString(vol, "DriveLetter") ?? TryGetString(vol, "DeviceID") ?? "Volume";
                    uint volType = TryGetUInt(vol, "VolumeType") ?? 99;
                    uint convStatus = TryGetUInt(vol, "ConversionStatus") ?? 0;
                    uint protStatus = TryGetUInt(vol, "ProtectionStatus") ?? 2;
                    uint encMethod = TryGetUInt(vol, "EncryptionMethod") ?? 0;
                    uint? encPct = TryGetUInt(vol, "EncryptionPercentage");

                    var (protLabel, protHex) = protStatus switch
                    {
                        1 => ("Protégé", "#22C55E"),
                        0 => (convStatus == 1 ? "Chiffré (suspendu)" : "Non protégé", convStatus == 1 ? "#F59E0B" : "#94A3B8"),
                        _ => ("Inconnu", "#64748B")
                    };

                    var protectorTypes = new List<string>();
                    var recoveryKeys = new List<BitLockerRecoveryKey>();
                    ReadVolumeProtectorsAndKeys(vol, protectorTypes, recoveryKeys);

                    volumes.Add(new BitLockerVolumeInfo
                    {
                        DriveLetter = drive,
                        VolumeTypeLabel = volType switch
                        {
                            0 => "Système",
                            1 => "Données",
                            2 => "Amovible",
                            _ => string.Empty
                        },
                        ConversionLabel = convStatus switch
                        {
                            0 => "Déchiffré",
                            1 => "Entièrement chiffré",
                            2 => "Chiffrement en cours",
                            3 => "Déchiffrement en cours",
                            4 => "Chiffrement en pause",
                            5 => "Déchiffrement en pause",
                            _ => $"État {convStatus}"
                        },
                        ProtectionLabel = protLabel,
                        ProtectionColorHex = protHex,
                        EncryptionMethodLabel = encMethod switch
                        {
                            0 => "Aucun",
                            1 => "AES-128 (Diffuser)",
                            2 => "AES-256 (Diffuser)",
                            3 => "AES-128",
                            4 => "AES-256",
                            5 => "Matériel (eDrive)",
                            6 => "XTS-AES-128",
                            7 => "XTS-AES-256",
                            _ => $"Méthode {encMethod}"
                        },
                        EncryptionPercentage = encPct,
                        ProtectorTypes = protectorTypes,
                        RecoveryKeys = recoveryKeys
                    });
                }
            }

            volumes = volumes
                .OrderBy(v => v.VolumeTypeLabel == "Système" ? 0 : 1)
                .ThenBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string note = volumes.Count == 0
                ? "Aucun volume géré par BitLocker détecté."
                : $"{volumes.Count} volume(s) analysé(s). Les clés de récupération restent masquées par défaut.";

            return (volumes, note);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace)
        {
            return (
                new List<BitLockerVolumeInfo>(),
                "BitLocker n'est pas disponible sur cette édition ou ce poste (espace de noms MicrosoftVolumeEncryption absent)."
            );
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            return (
                new List<BitLockerVolumeInfo>(),
                "Accès refusé à l'API BitLocker. Relancez Nunute en administrateur."
            );
        }
        catch (Exception ex)
        {
            return (new List<BitLockerVolumeInfo>(), $"Erreur de lecture BitLocker : {ex.Message}");
        }
    }

    private static void ReadVolumeProtectorsAndKeys(
        ManagementObject vol,
        List<string> protectorTypes,
        List<BitLockerRecoveryKey> recoveryKeys)
    {
        try
        {
            using ManagementBaseObject? allIn = vol.GetMethodParameters("GetKeyProtectors");
            if (allIn is null)
                return;

            allIn["KeyProtectorType"] = 0u;
            using ManagementBaseObject? allOut = vol.InvokeMethod("GetKeyProtectors", allIn, null);
            if (allOut is null || Convert.ToUInt32(allOut["ReturnValue"]) != 0)
                return;

            if (allOut["VolumeKeyProtectorID"] is not string[] ids || ids.Length == 0)
                return;

            var seenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string id in ids)
            {
                try
                {
                    using ManagementBaseObject? typeIn = vol.GetMethodParameters("GetKeyProtectorType");
                    if (typeIn is null) continue;
                    typeIn["VolumeKeyProtectorID"] = id;

                    using ManagementBaseObject? typeOut = vol.InvokeMethod("GetKeyProtectorType", typeIn, null);
                    if (typeOut is null || Convert.ToUInt32(typeOut["ReturnValue"]) != 0) continue;

                    uint kpType = Convert.ToUInt32(typeOut["KeyProtectorType"]);
                    string typeLabel = kpType switch
                    {
                        1 => "TPM",
                        2 => "Clé externe",
                        3 => "Mot de passe de récupération",
                        4 => "TPM + PIN",
                        5 => "TPM + Clé démarrage",
                        6 => "TPM + PIN + Clé",
                        7 => "Clé publique",
                        8 => "Phrase secrète",
                        9 => "Certificat TPM",
                        10 => "SID / AD",
                        _ => $"Type {kpType}"
                    };

                    if (seenTypes.Add(typeLabel))
                        protectorTypes.Add(typeLabel);

                    if (kpType == 3)
                    {
                        using ManagementBaseObject? pwIn = vol.GetMethodParameters("GetKeyProtectorNumericalPassword");
                        if (pwIn is null) continue;
                        pwIn["VolumeKeyProtectorID"] = id;

                        using ManagementBaseObject? pwOut = vol.InvokeMethod("GetKeyProtectorNumericalPassword", pwIn, null);
                        if (pwOut is not null && Convert.ToUInt32(pwOut["ReturnValue"]) == 0)
                        {
                            string? password = pwOut["NumericalPassword"]?.ToString();
                            if (!string.IsNullOrWhiteSpace(password))
                            {
                                recoveryKeys.Add(new BitLockerRecoveryKey
                                {
                                    ProtectorId = id,
                                    ClearKey = password
                                });
                            }
                        }
                    }
                }
                catch
                {
                    // Protecteur individuel inaccessible
                }
            }
        }
        catch
        {
            // Lecture des protecteurs non supportée sur ce volume
        }
    }

    #endregion

    #region Helpers

    private static bool? ReadDwordBool(RegistryKey baseKey, string subKey, string valueName)
    {
        using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
        object? raw = key?.GetValue(valueName, null);
        return raw is not null ? Convert.ToInt32(raw) != 0 : null;
    }

    private static bool? TryGetBool(ManagementObject obj, string name)
    {
        try
        {
            object? val = obj[name];
            return val is null ? null : Convert.ToBoolean(val);
        }
        catch { return null; }
    }

    private static uint? TryGetUInt(ManagementObject obj, string name)
    {
        try
        {
            object? val = obj[name];
            return val is null ? null : Convert.ToUInt32(val);
        }
        catch { return null; }
    }

    private static string? TryGetString(ManagementObject obj, string name)
    {
        try { return obj[name]?.ToString(); }
        catch { return null; }
    }

    private static DateTime? TryGetCimDate(ManagementObject obj, string name)
    {
        try
        {
            string? raw = obj[name]?.ToString();
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("0000", StringComparison.Ordinal))
                return null;
            return ManagementDateTimeConverter.ToDateTime(raw);
        }
        catch { return null; }
    }

    private static void TryStartShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { }
    }

    #endregion
}