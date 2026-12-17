using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nunute.Services;

public enum HashMatchState
{
    None,
    Match,
    Mismatch,
    OtherLength
}

public enum SignatureVerificationState
{
    Valid,
    NotSigned,
    InvalidDigest,
    Expired,
    Revoked,
    Untrusted,
    UnsupportedOrError
}

public sealed record HashProgressInfo(
    long ProcessedBytes,
    long TotalBytes,
    double Percent,
    double SpeedBytesPerSecond);

public sealed class HashResultItem : INotifyPropertyChanged
{
    private bool _uppercase;
    private HashMatchState _matchState = HashMatchState.None;

    public string Algorithm { get; init; } = string.Empty;
    public int BitLength { get; init; }
    public string RawHashUpper { get; init; } = string.Empty;

    public string BitLengthText => $"{BitLength} bits";

    public bool Uppercase
    {
        get => _uppercase;
        set
        {
            if (_uppercase == value) return;
            _uppercase = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayHash));
        }
    }

    public string DisplayHash => _uppercase ? RawHashUpper : RawHashUpper.ToLowerInvariant();

    public HashMatchState MatchState
    {
        get => _matchState;
        set
        {
            if (_matchState == value) return;
            _matchState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MatchBadgeText));
            OnPropertyChanged(nameof(MatchColorHex));
            OnPropertyChanged(nameof(RowBorderHex));
            OnPropertyChanged(nameof(BadgeVisibilityHex));
        }
    }

    public string MatchBadgeText => MatchState switch
    {
        HashMatchState.Match => "CORRESPOND",
        HashMatchState.Mismatch => "DIFFÉRENT",
        _ => string.Empty
    };

    public string MatchColorHex => MatchState switch
    {
        HashMatchState.Match => "#22C55E",
        HashMatchState.Mismatch => "#EF4444",
        _ => "#64748B"
    };

    public string RowBorderHex => MatchState switch
    {
        HashMatchState.Match => "#22C55E",
        HashMatchState.Mismatch => "#EF4444",
        _ => "Transparent"
    };

    public bool BadgeVisibilityHex => MatchState is HashMatchState.Match or HashMatchState.Mismatch;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed class AuthenticodeInfo
{
    public SignatureVerificationState State { get; init; }
    public int RawStatusCode { get; init; }
    public string StatusLabel { get; init; } = string.Empty;
    public string StatusColorHex { get; init; } = "#64748B";
    public string Details { get; init; } = string.Empty;

    public bool HasCertificateDetails { get; init; }
    public string PublisherName { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string Issuer { get; init; } = string.Empty;
    public string Thumbprint { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public DateTime? ValidFrom { get; init; }
    public DateTime? ValidTo { get; init; }
    public bool? IsCertificateDateValid { get; init; }
}

public sealed class ZoneIdentifierInfo
{
    public int ZoneId { get; init; }
    public string ZoneLabel { get; init; } = string.Empty;
    public string HostUrl { get; init; } = string.Empty;
    public string ReferrerUrl { get; init; } = string.Empty;

    public string SummaryLine
    {
        get
        {
            string line = $"Origine NTFS (Zone.Identifier) : {ZoneLabel} (ZoneId={ZoneId})";
            if (!string.IsNullOrWhiteSpace(HostUrl))
                line += $"  •  URL : {HostUrl}";
            else if (!string.IsNullOrWhiteSpace(ReferrerUrl))
                line += $"  •  Source : {ReferrerUrl}";
            return line;
        }
    }
}

public sealed class FileVerificationReport
{
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public long FileSizeBytes { get; init; }
    public DateTime LastModifiedLocal { get; init; }
    public TimeSpan HashDuration { get; init; }
    public List<HashResultItem> Hashes { get; init; } = new();
    public AuthenticodeInfo? Signature { get; init; }
    public ZoneIdentifierInfo? ZoneInfo { get; init; }
}

public sealed class HashVerifierService
{
    private const int BufferSize = 262144; // 256 Ko

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly Regex HexTokenRegex = new(
        @"\b[0-9A-Fa-f]{32,128}\b",
        RegexOptions.Compiled);

    private static readonly Regex BsdChecksumRegex = new(
        @"^(?:MD5|SHA1|SHA-?1|SHA256|SHA-?256|SHA512|SHA-?512)\s*\((.+?)\)\s*=\s*([0-9A-Fa-f]+)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex GnuChecksumRegex = new(
        @"^([0-9A-Fa-f]{32}|[0-9A-Fa-f]{40}|[0-9A-Fa-f]{64}|[0-9A-Fa-f]{128})\s+[* ]?(.+?)\s*$",
        RegexOptions.Compiled);

    public Task<FileVerificationReport> VerifyFileAsync(
        string rawFilePath,
        bool computeMd5,
        bool computeSha1,
        bool computeSha256,
        bool computeSha512,
        bool verifySignature,
        bool checkRevocationOnline,
        IProgress<HashProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            string fullPath = Path.GetFullPath(rawFilePath.Trim().Trim('"'));
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Fichier introuvable : {fullPath}");

            var fileInfo = new FileInfo(fullPath);
            long totalBytes = fileInfo.Length;
            var sw = Stopwatch.StartNew();

            var hashResults = ComputeHashesSinglePass(
                fullPath,
                totalBytes,
                computeMd5,
                computeSha1,
                computeSha256,
                computeSha512,
                progress,
                ct);

            sw.Stop();

            AuthenticodeInfo? sigInfo = verifySignature
                ? VerifyAuthenticode(fullPath, checkRevocationOnline)
                : null;

            ZoneIdentifierInfo? zoneInfo = ReadZoneIdentifier(fullPath);

            App.Logs.Info($"[Empreintes] {fileInfo.Name} ({OptimizationService.FormatBytes(totalBytes)}) analysé en {sw.Elapsed.TotalSeconds:F2} s.");

            return new FileVerificationReport
            {
                GeneratedAt = DateTime.Now,
                FilePath = fullPath,
                FileName = fileInfo.Name,
                FileSizeBytes = totalBytes,
                LastModifiedLocal = fileInfo.LastWriteTime,
                HashDuration = sw.Elapsed,
                Hashes = hashResults,
                Signature = sigInfo,
                ZoneInfo = zoneInfo
            };
        }, ct);
    }

    public static string NormalizeExpectedHash(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        string trimmed = rawInput.Trim();

        // Format BSD : SHA256 (fichier.iso) = abcd...
        Match bsd = BsdChecksumRegex.Match(trimmed);
        if (bsd.Success)
            return bsd.Groups[2].Value.ToUpperInvariant();

        // Format GNU : abcd... *fichier.iso
        Match gnu = GnuChecksumRegex.Match(trimmed);
        if (gnu.Success)
            return gnu.Groups[1].Value.ToUpperInvariant();

        // Nettoyage classique (espaces, tirets, deux-points, préfixe 0x ou algo:)
        string cleaned = Regex.Replace(trimmed, @"^(?:md5|sha-?1|sha-?256|sha-?512)\s*[:=]\s*", string.Empty, RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"^0x", string.Empty, RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"[\s\-:]+", string.Empty);

        if (Regex.IsMatch(cleaned, @"^[0-9A-Fa-f]+$"))
            return cleaned.ToUpperInvariant();

        // Dernier recours : extrait un jeton hexadécimal de longueur standard
       Match? token = HexTokenRegex.Matches(trimmed)
			.Cast<Match>()
			.FirstOrDefault(m => m.Value.Length is 32 or 40 or 64 or 128);

        return token is not null ? token.Value.ToUpperInvariant() : string.Empty;
    }

    public static (string? ExpectedHash, string? MatchedLineNote) LoadExpectedHashFromFile(string checksumFilePath, string targetFileName)
    {
        string content = File.ReadAllText(checksumFilePath);
        string[] lines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);

        var candidates = new List<(string Hash, string? Name)>();

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            Match bsd = BsdChecksumRegex.Match(line);
            if (bsd.Success)
            {
                candidates.Add((bsd.Groups[2].Value.ToUpperInvariant(), bsd.Groups[1].Value.Trim()));
                continue;
            }

            Match gnu = GnuChecksumRegex.Match(line);
            if (gnu.Success)
            {
                candidates.Add((gnu.Groups[1].Value.ToUpperInvariant(), gnu.Groups[2].Value.Trim()));
                continue;
            }

            string normalized = NormalizeExpectedHash(line);
            if (normalized.Length is 32 or 40 or 64 or 128)
                candidates.Add((normalized, null));
        }

        if (candidates.Count == 0)
            return (null, "Aucune empreinte MD5/SHA-1/SHA-256/SHA-512 valide trouvée dans ce fichier.");

        if (!string.IsNullOrWhiteSpace(targetFileName))
        {
            var exact = candidates.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Name) &&
                Path.GetFileName(c.Name).Equals(targetFileName, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(exact.Hash))
                return (exact.Hash, $"Empreinte extraite pour « {targetFileName} ».");
        }

        return (candidates[0].Hash,
            candidates.Count == 1
                ? "Empreinte chargée depuis le fichier."
                : $"Aucune ligne ne correspond exactement à « {targetFileName} » : première empreinte chargée.");
    }

    public static (string Summary, string ColorHex, bool HasAnyMatch) EvaluateComparison(
        IReadOnlyList<HashResultItem> hashes,
        string rawExpectedInput)
    {
        foreach (HashResultItem h in hashes)
            h.MatchState = HashMatchState.None;

        if (string.IsNullOrWhiteSpace(rawExpectedInput))
            return ("Aucune empreinte attendue saisie.", "#94A3B8", false);

        string expected = NormalizeExpectedHash(rawExpectedInput);
        if (string.IsNullOrEmpty(expected))
            return ("Format non reconnu : collez une chaîne hexadécimale (MD5, SHA-1, SHA-256 ou SHA-512).", "#F59E0B", false);

        if (hashes.Count == 0)
            return ($"Empreinte attendue détectée ({expected.Length * 4} bits) — analysez un fichier pour comparer.", "#94A3B8", false);

        HashResultItem? exactMatch = hashes.FirstOrDefault(h =>
            h.RawHashUpper.Equals(expected, StringComparison.OrdinalIgnoreCase));

        if (exactMatch is not null)
        {
            exactMatch.MatchState = HashMatchState.Match;
            return ($"✓ Correspondance exacte confirmée ({exactMatch.Algorithm}).", "#22C55E", true);
        }

        HashResultItem? sameLength = hashes.FirstOrDefault(h => h.RawHashUpper.Length == expected.Length);
        if (sameLength is not null)
        {
            sameLength.MatchState = HashMatchState.Mismatch;
            return ($"✕ Empreinte différente pour {sameLength.Algorithm} ! Fichier potentiellement modifié ou corrompu.", "#EF4444", false);
        }

        return ($"Longueur inattendue ({expected.Length} car. hex.) : aucun algorithme calculé ne correspond à cette taille.", "#F59E0B", false);
    }

    public Task ExportReportAsync(string filePath, FileVerificationReport report, string expectedHashRaw)
    {
        return Task.Run(() =>
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".sha256" || ext == ".sha512" || ext == ".sha1" || ext == ".md5")
            {
                string targetAlgo = ext switch
                {
                    ".sha512" => "SHA-512",
                    ".sha1" => "SHA-1",
                    ".md5" => "MD5",
                    _ => "SHA-256"
                };

                HashResultItem? match = report.Hashes.FirstOrDefault(h => h.Algorithm == targetAlgo)
                                        ?? report.Hashes.FirstOrDefault();

                if (match is null)
                    throw new InvalidOperationException("Aucune empreinte disponible à exporter.");

                string line = $"{match.RawHashUpper.ToLowerInvariant()} *{report.FileName}{Environment.NewLine}";
                File.WriteAllText(filePath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            else if (ext == ".json")
            {
                var payload = new
                {
                    report.GeneratedAt,
                    report.FileName,
                    report.FilePath,
                    report.FileSizeBytes,
                    report.LastModifiedLocal,
                    HashDurationSeconds = Math.Round(report.HashDuration.TotalSeconds, 3),
                    ExpectedHashInput = string.IsNullOrWhiteSpace(expectedHashRaw) ? null : expectedHashRaw.Trim(),
                    Hashes = report.Hashes.Select(h => new
                    {
                        h.Algorithm,
                        Hash = h.DisplayHash,
                        MatchState = h.MatchState.ToString()
                    }),
                    Signature = report.Signature is null
                        ? null
                        : new
                        {
                            report.Signature.StatusLabel,
                            StatusCodeHex = $"0x{unchecked((uint)report.Signature.RawStatusCode):X8}",
                            report.Signature.Details,
                            report.Signature.PublisherName,
                            report.Signature.Subject,
                            report.Signature.Issuer,
                            report.Signature.Thumbprint,
                            report.Signature.SerialNumber,
                            report.Signature.ValidFrom,
                            report.Signature.ValidTo
                        },
                    ZoneIdentifier = report.ZoneInfo?.SummaryLine
                };

                File.WriteAllText(filePath, JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8);
            }
            else
            {
                var sb = new StringBuilder();
                sb.AppendLine($"# Vérification d'intégrité — {report.FileName}");
                sb.AppendLine($"- **Chemin :** `{report.FilePath}`");
                sb.AppendLine($"- **Taille :** {OptimizationService.FormatBytes(report.FileSizeBytes)} ({report.FileSizeBytes:N0} octets)");
                sb.AppendLine($"- **Modifié le :** {report.LastModifiedLocal:dd/MM/yyyy HH:mm:ss}");
                sb.AppendLine($"- **Analysé le :** {report.GeneratedAt:dd/MM/yyyy HH:mm:ss} ({report.HashDuration.TotalSeconds:F2} s)");
                if (report.ZoneInfo is not null)
                    sb.AppendLine($"- **{report.ZoneInfo.SummaryLine}**");
                sb.AppendLine();
                sb.AppendLine("## Empreintes calculées");
                foreach (HashResultItem h in report.Hashes)
                {
                    string matchSuffix = h.MatchState switch
                    {
                        HashMatchState.Match => " **[CORRESPOND]**",
                        HashMatchState.Mismatch => " **[DIFFÉRENT]**",
                        _ => string.Empty
                    };
                    sb.AppendLine($"- **{h.Algorithm}** : `{h.DisplayHash}`{matchSuffix}");
                }

                if (report.Signature is not null)
                {
                    sb.AppendLine();
                    sb.AppendLine("## Signature numérique (Authenticode)");
                    sb.AppendLine($"- **Statut :** {report.Signature.StatusLabel}");
                    if (!string.IsNullOrWhiteSpace(report.Signature.Details))
                        sb.AppendLine($"- **Détails :** {report.Signature.Details}");
                    if (report.Signature.HasCertificateDetails)
                    {
                        sb.AppendLine($"- **Éditeur :** {report.Signature.PublisherName}");
                        sb.AppendLine($"- **Autorité :** {report.Signature.Issuer}");
                        sb.AppendLine($"- **Empreinte certificat :** `{report.Signature.Thumbprint}`");
                        sb.AppendLine($"- **Validité :** {report.Signature.ValidFrom:dd/MM/yyyy} → {report.Signature.ValidTo:dd/MM/yyyy}");
                    }
                }

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }

            App.Logs.Info($"[Empreintes] Rapport exporté : {filePath}");
        });
    }

    #region Calcul multi-hash en une passe

    private static List<HashResultItem> ComputeHashesSinglePass(
        string filePath,
        long totalBytes,
        bool md5,
        bool sha1,
        bool sha256,
        bool sha512,
        IProgress<HashProgressInfo>? progress,
        CancellationToken ct)
    {
        var hashers = new List<(string Name, int Bits, IncrementalHash Hash)>();
        try
        {
            if (md5) hashers.Add(("MD5", 128, IncrementalHash.CreateHash(HashAlgorithmName.MD5)));
            if (sha1) hashers.Add(("SHA-1", 160, IncrementalHash.CreateHash(HashAlgorithmName.SHA1)));
            if (sha256) hashers.Add(("SHA-256", 256, IncrementalHash.CreateHash(HashAlgorithmName.SHA256)));
            if (sha512) hashers.Add(("SHA-512", 512, IncrementalHash.CreateHash(HashAlgorithmName.SHA512)));

            if (hashers.Count == 0)
                return new List<HashResultItem>();

            byte[] buffer = new byte[BufferSize];
            long processed = 0;
            var sw = Stopwatch.StartNew();
            long lastReportMs = 0;

            using (var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                BufferSize,
                FileOptions.SequentialScan))
            {
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();

                    for (int i = 0; i < hashers.Count; i++)
                        hashers[i].Hash.AppendData(buffer, 0, read);

                    processed += read;

                    long elapsedMs = sw.ElapsedMilliseconds;
                    if (elapsedMs - lastReportMs >= 75 || processed == totalBytes)
                    {
                        lastReportMs = elapsedMs;
                        double pct = totalBytes > 0 ? Math.Clamp(processed * 100.0 / totalBytes, 0, 100) : 100;
                        double speed = sw.Elapsed.TotalSeconds > 0.01 ? processed / sw.Elapsed.TotalSeconds : 0;
                        progress?.Report(new HashProgressInfo(processed, totalBytes, pct, speed));
                    }
                }
            }

            if (totalBytes == 0)
                progress?.Report(new HashProgressInfo(0, 0, 100, 0));

            return hashers.Select(h => new HashResultItem
            {
                Algorithm = h.Name,
                BitLength = h.Bits,
                RawHashUpper = Convert.ToHexString(h.Hash.GetHashAndReset())
            }).ToList();
        }
        finally
        {
            foreach (var h in hashers)
                h.Hash.Dispose();
        }
    }

    #endregion

    #region Zone.Identifier (Mark of the Web)

    private static ZoneIdentifierInfo? ReadZoneIdentifier(string filePath)
    {
        try
        {
            string adsPath = filePath + ":Zone.Identifier";
            using var fs = new FileStream(adsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);

            int zoneId = -1;
            string hostUrl = string.Empty;
            string referrerUrl = string.Empty;

            while (sr.ReadLine() is string rawLine)
            {
                string line = rawLine.Trim();
                if (line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line[7..], out int parsed))
                {
                    zoneId = parsed;
                }
                else if (line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase))
                {
                    hostUrl = line[8..].Trim();
                }
                else if (line.StartsWith("ReferrerUrl=", StringComparison.OrdinalIgnoreCase))
                {
                    referrerUrl = line[12..].Trim();
                }
            }

            if (zoneId < 0)
                return null;

            string zoneLabel = zoneId switch
            {
                0 => "Poste local",
                1 => "Intranet local",
                2 => "Sites de confiance",
                3 => "Internet (téléchargé)",
                4 => "Sites sensibles",
                _ => $"Zone {zoneId}"
            };

            return new ZoneIdentifierInfo
            {
                ZoneId = zoneId,
                ZoneLabel = zoneLabel,
                HostUrl = hostUrl,
                ReferrerUrl = referrerUrl
            };
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region Authenticode (WinVerifyTrust P/Invoke)

    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdSaferFlag = 0x00000100;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    private const int TrustESubjectNotTrusted = unchecked((int)0x800B0004);
    private const int TrustEBadDigest = unchecked((int)0x80096010);
    private const int TrustEExplicitDistrust = unchecked((int)0x800B0111);
    private const int CertEExpired = unchecked((int)0x800B0101);
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    private const int CertERevoked = unchecked((int)0x800B010C);
    private const int CryptENoRevocationCheck = unchecked((int)0x80092012);
    private const int CryptERevocationOffline = unchecked((int)0x80092013);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, IntPtr pWVTData);

    private static AuthenticodeInfo VerifyAuthenticode(string filePath, bool checkRevocationOnline)
    {
        IntPtr filePathPtr = IntPtr.Zero;
        IntPtr fileInfoPtr = IntPtr.Zero;
        IntPtr trustDataPtr = IntPtr.Zero;
        IntPtr stateDataHandle = IntPtr.Zero;
        int verifyResult;

        try
        {
            filePathPtr = Marshal.StringToCoTaskMemUni(filePath);

            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePathPtr,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var trustData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = checkRevocationOnline ? WtdRevokeWholeChain : WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                hWVTStateData = IntPtr.Zero,
                dwProvFlags = checkRevocationOnline ? WtdSaferFlag : (WtdSaferFlag | WtdCacheOnlyUrlRetrieval),
                dwUIContext = 0,
                pSignatureSettings = IntPtr.Zero
            };

            trustDataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_DATA>());
            Marshal.StructureToPtr(trustData, trustDataPtr, fDeleteOld: false);

            Guid actionGuid = WinTrustActionGenericVerifyV2;
            verifyResult = WinVerifyTrust(IntPtr.Zero, ref actionGuid, trustDataPtr);

            WINTRUST_DATA afterVerify = Marshal.PtrToStructure<WINTRUST_DATA>(trustDataPtr);
            stateDataHandle = afterVerify.hWVTStateData;

            if (stateDataHandle != IntPtr.Zero)
            {
                afterVerify.dwStateAction = WtdStateActionClose;
                Marshal.StructureToPtr(afterVerify, trustDataPtr, fDeleteOld: false);
                WinVerifyTrust(IntPtr.Zero, ref actionGuid, trustDataPtr);
            }
        }
        catch (Exception ex)
        {
            return new AuthenticodeInfo
            {
                State = SignatureVerificationState.UnsupportedOrError,
                RawStatusCode = -1,
                StatusLabel = "Erreur de vérification",
                StatusColorHex = "#F59E0B",
                Details = ex.Message
            };
        }
        finally
        {
            if (trustDataPtr != IntPtr.Zero) Marshal.FreeHGlobal(trustDataPtr);
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeHGlobal(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }

        var (state, label, color, details) = MapWinTrustResult(verifyResult, checkRevocationOnline);

        // Extraction facultative du certificat embarqué (PE .exe/.dll/.sys…)
        bool hasCert = false;
        string publisher = string.Empty;
        string subject = string.Empty;
        string issuer = string.Empty;
        string thumbprint = string.Empty;
        string serial = string.Empty;
        DateTime? validFrom = null;
        DateTime? validTo = null;
        bool? dateValid = null;

        if (state != SignatureVerificationState.NotSigned)
        {
            try
            {
                using X509Certificate rawCert = X509Certificate.CreateFromSignedFile(filePath);
                using var cert = new X509Certificate2(rawCert);
                hasCert = true;
                publisher = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
                subject = cert.Subject;
                issuer = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
                thumbprint = cert.Thumbprint;
                serial = cert.SerialNumber;
                validFrom = cert.NotBefore;
                validTo = cert.NotAfter;
                DateTime now = DateTime.Now;
                dateValid = now >= cert.NotBefore && now <= cert.NotAfter;
            }
            catch
            {
                // Format sans certificat PE direct (ex. .msi, .ps1, .cab) : WinVerifyTrust reste valide
                if (state == SignatureVerificationState.Valid)
                    details += " (Détails du certificat non extraits pour ce format de fichier.)";
            }
        }

        return new AuthenticodeInfo
        {
            State = state,
            RawStatusCode = verifyResult,
            StatusLabel = label,
            StatusColorHex = color,
            Details = details,
            HasCertificateDetails = hasCert,
            PublisherName = publisher,
            Subject = subject,
            Issuer = issuer,
            Thumbprint = thumbprint,
            SerialNumber = serial,
            ValidFrom = validFrom,
            ValidTo = validTo,
            IsCertificateDateValid = dateValid
        };
    }

    private static (SignatureVerificationState State, string Label, string ColorHex, string Details) MapWinTrustResult(
        int code,
        bool checkRevocationOnline)
    {
        return code switch
        {
            0 => (
                SignatureVerificationState.Valid,
                "Signature valide",
                "#22C55E",
                checkRevocationOnline
                    ? "Signature Authenticode vérifiée (chaîne de confiance et révocation en ligne OK)."
                    : "Signature Authenticode vérifiée (chaîne de confiance OK, révocation vérifiée en cache local)."
            ),
            TrustENoSignature => (
                SignatureVerificationState.NotSigned,
                "Non signé",
                "#94A3B8",
                "Aucune signature numérique intégrée détectée (certains binaires Windows utilisent un catalogue système séparé)."
            ),
            TrustEBadDigest => (
                SignatureVerificationState.InvalidDigest,
                "Signature INVALIDE",
                "#EF4444",
                "L'empreinte ne correspond pas à la signature : le fichier a été modifié ou est corrompu."
            ),
            CertEExpired => (
                SignatureVerificationState.Expired,
                "Certificat expiré",
                "#F59E0B",
                "Le certificat de signature est expiré (sans horodatage valide couvrant la signature)."
            ),
            CertERevoked => (
                SignatureVerificationState.Revoked,
                "Certificat révoqué",
                "#EF4444",
                "Le certificat utilisé pour signer ce fichier a été révoqué par son autorité."
            ),
            CertEUntrustedRoot or TrustESubjectNotTrusted or TrustEExplicitDistrust => (
                SignatureVerificationState.Untrusted,
                "Non approuvé",
                "#F59E0B",
                $"La signature existe mais la chaîne de confiance n'est pas approuvée (0x{unchecked((uint)code):X8})."
            ),
            TrustESubjectFormUnknown => (
                SignatureVerificationState.UnsupportedOrError,
                "Format non supporté",
                "#64748B",
                "Ce type de fichier ne prend pas en charge la vérification Authenticode directe (ex. ISO, archive ZIP)."
            ),
            CryptERevocationOffline or CryptENoRevocationCheck => (
                SignatureVerificationState.Untrusted,
                "Révocation non vérifiée",
                "#F59E0B",
                "Impossible de contacter le serveur de révocation (CRL/OCSP). Décochez la révocation en ligne si vous êtes hors connexion."
            ),
            _ => (
                SignatureVerificationState.UnsupportedOrError,
                $"Code 0x{unchecked((uint)code):X8}",
                "#F59E0B",
                $"WinVerifyTrust a retourné le code HRESULT 0x{unchecked((uint)code):X8}."
            )
        };
    }

    #endregion
}