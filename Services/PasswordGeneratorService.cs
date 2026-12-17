using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nunute.Services;

public sealed record PasswordOptions(
    int Length,
    bool IncludeUppercase,
    bool IncludeLowercase,
    bool IncludeDigits,
    bool IncludeSymbols,
    bool ExcludeAmbiguous,
    bool RequireEachSelected);

public sealed record PassphraseOptions(
    int WordCount,
    string Separator,
    bool CapitalizeWords,
    bool AppendNumber,
    bool AppendSymbol);

public sealed record EntropyEstimate(
    double Bits,
    string StrengthLabel,
    string ColorHex,
    double MeterPercent,
    string PoolSummary,
    string CrackTimeEstimate);

public sealed class GeneratedSecretItem : INotifyPropertyChanged
{
    private bool _isMasked;

    public int Index { get; init; }
    public string ClearValue { get; init; } = string.Empty;
    public int CharLength => ClearValue.Length;

    public bool IsMasked
    {
        get => _isMasked;
        set
        {
            if (_isMasked == value) return;
            _isMasked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayValue));
        }
    }

    public string DisplayValue => _isMasked
        ? new string('•', Math.Clamp(ClearValue.Length, 8, 36))
        : ClearValue;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed class PasswordGeneratorService
{
    private const string UppercaseChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string LowercaseChars = "abcdefghijklmnopqrstuvwxyz";
    private const string DigitChars = "0123456789";
    private const string SymbolChars = "!@#$%&*-_=+?";
    private const string PassphraseSymbols = "!@#$%&*+=?";
    private const string AmbiguousChars = "0O1lI";
    private const int MinExternalWordlistSize = 64;

    private static readonly Regex DicewareLineRegex = new(
        @"^[1-6]{4,6}\s+(.+)$",
        RegexOptions.Compiled);

    private string[] _activeWordList = BuiltInFrenchWords;
    public string ActiveWordListName { get; private set; } = "Liste française intégrée";
    public int ActiveWordListCount => _activeWordList.Length;
    public bool IsUsingCustomWordList { get; private set; }

    #region Génération aléatoire (caractères)

    public List<string> GeneratePasswords(PasswordOptions options, int count)
    {
        List<string> groups = BuildCharacterGroups(options);
        if (groups.Count == 0)
            throw new InvalidOperationException("Sélectionnez au moins un type de caractère.");

        string fullPool = string.Concat(groups);
        int effectiveLength = Math.Max(options.Length, options.RequireEachSelected ? groups.Count : 1);
        int safeCount = Math.Clamp(count, 1, 50);

        var results = new List<string>(safeCount);
        for (int n = 0; n < safeCount; n++)
            results.Add(GenerateSinglePassword(groups, fullPool, effectiveLength, options.RequireEachSelected));

        return results;
    }

    public EntropyEstimate EstimatePasswordEntropy(PasswordOptions options)
    {
        List<string> groups = BuildCharacterGroups(options);
        if (groups.Count == 0)
        {
            return new EntropyEstimate(0, "Aucun jeu", "#64748B", 0, "0 caractère possible", "—");
        }

        int poolSize = groups.Sum(g => g.Length);
        int effectiveLength = Math.Max(options.Length, options.RequireEachSelected ? groups.Count : 1);
        double bits = effectiveLength * Math.Log2(poolSize);

        string summary = $"Alphabet : {poolSize} car.  •  Longueur : {effectiveLength}";
        return BuildEstimate(bits, summary);
    }

    private static List<string> BuildCharacterGroups(PasswordOptions options)
    {
        string Filter(string source)
        {
            if (!options.ExcludeAmbiguous)
                return source;

            var sb = new StringBuilder(source.Length);
            foreach (char c in source)
            {
                if (!AmbiguousChars.Contains(c))
                    sb.Append(c);
            }
            return sb.ToString();
        }

        var groups = new List<string>(4);
        if (options.IncludeUppercase) groups.Add(Filter(UppercaseChars));
        if (options.IncludeLowercase) groups.Add(Filter(LowercaseChars));
        if (options.IncludeDigits) groups.Add(Filter(DigitChars));
        if (options.IncludeSymbols) groups.Add(SymbolChars);

        return groups.Where(g => g.Length > 0).ToList();
    }

    private static string GenerateSinglePassword(
        List<string> groups,
        string fullPool,
        int length,
        bool requireEachSelected)
    {
        char[] buffer = new char[length];
        int index = 0;

        if (requireEachSelected)
        {
            foreach (string group in groups)
            {
                buffer[index++] = group[RandomNumberGenerator.GetInt32(group.Length)];
            }
        }

        while (index < length)
        {
            buffer[index++] = fullPool[RandomNumberGenerator.GetInt32(fullPool.Length)];
        }

        // Mélange de Fisher-Yates cryptographique pour répartir uniformément les caractères garantis
        for (int i = buffer.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (buffer[i], buffer[j]) = (buffer[j], buffer[i]);
        }

        return new string(buffer);
    }

    #endregion

    #region Génération par phrase secrète (Diceware)

    public List<string> GeneratePassphrases(PassphraseOptions options, int count)
    {
        int wordCount = Math.Clamp(options.WordCount, 4, 16);
        int safeCount = Math.Clamp(count, 1, 50);
        string[] list = _activeWordList;

        var results = new List<string>(safeCount);
        for (int n = 0; n < safeCount; n++)
        {
            var parts = new string[wordCount];
            for (int w = 0; w < wordCount; w++)
            {
                string word = list[RandomNumberGenerator.GetInt32(list.Length)];
                parts[w] = options.CapitalizeWords ? Capitalize(word) : word;
            }

            var sb = new StringBuilder(string.Join(options.Separator, parts));
            if (options.AppendNumber)
            {
                sb.Append(options.Separator);
                sb.Append(RandomNumberGenerator.GetInt32(100).ToString("D2"));
            }

            if (options.AppendSymbol)
            {
                sb.Append(PassphraseSymbols[RandomNumberGenerator.GetInt32(PassphraseSymbols.Length)]);
            }

            results.Add(sb.ToString());
        }

        return results;
    }

    public EntropyEstimate EstimatePassphraseEntropy(PassphraseOptions options)
    {
        int wordCount = Math.Clamp(options.WordCount, 4, 16);
        double bitsPerWord = Math.Log2(_activeWordList.Length);
        double bits = wordCount * bitsPerWord;

        if (options.AppendNumber)
            bits += Math.Log2(100);
        if (options.AppendSymbol)
            bits += Math.Log2(PassphraseSymbols.Length);

        string summary = $"Dictionnaire : {_activeWordList.Length} mots ({bitsPerWord:F1} bits/mot)  •  {wordCount} mot(s)";
        return BuildEstimate(bits, summary);
    }

    public (bool Ok, string Message) LoadCustomWordList(string filePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
                return (false, "Fichier dictionnaire introuvable.");

            var uniqueWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawLine in File.ReadLines(fullPath, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                    continue;

                string candidate = line;
                Match dice = DicewareLineRegex.Match(line);
                if (dice.Success)
                    candidate = dice.Groups[1].Value.Trim();

                if (candidate.Length >= 2 && !candidate.Any(char.IsWhiteSpace))
                    uniqueWords.Add(candidate.ToLowerInvariant());
            }

            if (uniqueWords.Count < MinExternalWordlistSize)
                return (false, $"Dictionnaire trop petit ({uniqueWords.Count} mots valides). Minimum requis : {MinExternalWordlistSize}.");

            _activeWordList = uniqueWords.ToArray();
            ActiveWordListName = Path.GetFileName(fullPath);
            IsUsingCustomWordList = true;

            App.Logs.Info($"[Mots de passe] Dictionnaire externe chargé : {ActiveWordListName} ({_activeWordList.Length} mots).");
            return (true, $"Dictionnaire « {ActiveWordListName} » chargé ({_activeWordList.Length} mots uniques).");
        }
        catch (Exception ex)
        {
            return (false, $"Impossible de lire le dictionnaire : {ex.Message}");
        }
    }

    public void ResetToBuiltInWordList()
    {
        _activeWordList = BuiltInFrenchWords;
        ActiveWordListName = "Liste française intégrée";
        IsUsingCustomWordList = false;
    }

    private static string Capitalize(string word)
    {
        if (string.IsNullOrEmpty(word))
            return word;

        return word.Length == 1
            ? word.ToUpperInvariant()
            : char.ToUpperInvariant(word[0]) + word[1..];
    }

    #endregion

    #region Estimation d'entropie & temps de cassage

    private static EntropyEstimate BuildEstimate(double bits, string poolSummary)
    {
        var (label, color) = bits switch
        {
            < 40 => ("Très faible", "#EF4444"),
            < 60 => ("Faible", "#F97316"),
            < 80 => ("Correct", "#F59E0B"),
            < 120 => ("Fort", "#22C55E"),
            _ => ("Très fort", "#10B981")
        };

        double meter = Math.Clamp(bits / 128.0 * 100.0, 2, 100);
        string crackTime = FormatCrackTime(bits);
        return new EntropyEstimate(bits, label, color, meter, poolSummary, crackTime);
    }

    private static string FormatCrackTime(double entropyBits)
    {
        // Hypothèse prudente : attaque hors ligne rapide (~10 milliards d'essais/s), moyenne = 2^(H-1)
        const double log2GuessesPerSec = 33.2192809489; // log2(10^10)
        double log2Seconds = Math.Max(0, entropyBits - 1.0) - log2GuessesPerSec;

        if (log2Seconds < 0)
            return "instantané";

        if (log2Seconds > 60)
            return "> 1 milliard d'années";

        double seconds = Math.Pow(2, log2Seconds);
        if (seconds < 60) return $"{Math.Max(1, Math.Round(seconds)):F0} s";

        double minutes = seconds / 60.0;
        if (minutes < 60) return $"{Math.Round(minutes):F0} min";

        double hours = minutes / 60.0;
        if (hours < 24) return $"{Math.Round(hours):F0} h";

        double days = hours / 24.0;
        if (days < 365.25) return $"{Math.Round(days):F0} jour(s)";

        double years = days / 365.25;
        if (years < 1_000) return $"~{Math.Round(years):F0} an(s)";
        if (years < 1_000_000) return $"~{years / 1_000.0:F0} mille ans";
        if (years < 1_000_000_000) return $"~{years / 1_000_000.0:F0} million(s) d'ans";

        return "> 1 milliard d'années";
    }

    #endregion

    // 512 mots français sans accents, distincts et simples à saisir sur AZERTY comme QWERTY (~9 bits/mot)
    private static readonly string[] BuiltInFrenchWords =
    [
        "abri", "accord", "acier", "acteur", "agile", "aigle", "alarme", "album",
        "algue", "amande", "ambre", "ancre", "angle", "anneau", "antenne", "arbre",
        "arcade", "arche", "ardoise", "argent", "argile", "armure", "asperge", "atelier",
        "atome", "atout", "avance", "avenue", "avion", "aviron", "azur", "badge",
        "bague", "balai", "balcon", "baleine", "ballon", "bambou", "banane", "banque",
        "barque", "bassin", "bateau", "baume", "beige", "berger", "beurre", "biche",
        "bidon", "bille", "billet", "bison", "blanc", "blouse", "bocal", "bois",
        "bonnet", "bordure", "bosse", "botte", "boucle", "bougie", "boule", "bourse",
        "bouton", "braise", "branche", "brique", "broche", "bronze", "brosse", "brume",
        "bulle", "bureau", "cabane", "cactus", "cadre", "cahier", "cairn", "calme",
        "camion", "canal", "canard", "canon", "canyon", "capot", "capteur", "carafe",
        "carnet", "carotte", "carpe", "carte", "carton", "casier", "casque", "castor",
        "caverne", "cendre", "centre", "cercle", "cerise", "chalet", "champ", "chant",
        "chapeau", "charbon", "chasse", "chaton", "chemin", "cheval", "chiffon", "chou",
        "ciel", "cigale", "ciseau", "ciment", "cirque", "citron", "clair", "cloche",
        "clou", "clown", "cocon", "coffre", "collier", "colline", "colombe", "colonne",
        "compas", "confit", "corail", "corde", "corne", "cosmos", "coton", "coucou",
        "coude", "couleur", "coupe", "courbe", "cours", "coussin", "couvert", "crabe",
        "craie", "crayon", "crique", "cristal", "croix", "cuisine", "cuivre", "cymbale",
        "dalle", "danse", "dauphin", "demain", "dessin", "devin", "diamant", "dinde",
        "disque", "doigt", "domino", "donjon", "douane", "douche", "dragon", "drapeau",
        "dune", "effort", "encre", "endive", "engin", "enfant", "envers", "espace",
        "essaim", "estime", "extrait", "fable", "fagot", "falaise", "farine", "faucon",
        "ferme", "feuille", "ficelle", "figue", "filtre", "flacon", "flamme", "flaque",
        "fleur", "fleuve", "flotte", "foire", "forage", "forme", "fossile", "foudre",
        "fourmi", "fraise", "frange", "frein", "frite", "fromage", "front", "fruit",
        "galet", "galop", "gant", "garage", "garde", "gazon", "genou", "gibier",
        "girafe", "glace", "gland", "globe", "gomme", "gorge", "gourde", "goutte",
        "graine", "grange", "grappe", "gravier", "grelot", "grenier", "griffe", "grille",
        "grotte", "groupe", "guitare", "hamac", "hangar", "haricot", "harpe", "herbe",
        "hibou", "hiver", "horizon", "humour", "image", "indice", "insecte", "ivoire",
        "jambon", "jardin", "jasmin", "jeton", "jonque", "jouet", "journal", "jungle",
        "kayak", "kiosque", "koala", "lacune", "laine", "laitue", "lame", "lampe",
        "lance", "langue", "lapin", "laurier", "lavabo", "lavande", "lettre", "levier",
        "liane", "lien", "ligne", "lilas", "limace", "linge", "lion", "liquide",
        "lisse", "livre", "logique", "loisir", "long", "lotus", "louche", "loup",
        "loupe", "lueur", "luge", "lune", "lunette", "luth", "lutin", "lynx",
        "lyre", "machine", "magasin", "magie", "maille", "maison", "malice", "manche",
        "mandat", "mangue", "manteau", "marbre", "marche", "mardi", "marge", "marin",
        "marmite", "marque", "marteau", "masque", "matelas", "matin", "meuble", "miel",
        "milan", "mine", "miroir", "mobile", "module", "moineau", "mollet", "moment",
        "monde", "monnaie", "montagne", "montre", "morceau", "moteur", "moufle", "moulin",
        "mousse", "mouton", "muguet", "muret", "musique", "nappe", "narcisse", "nature",
        "navet", "navire", "nectar", "neige", "neveu", "niche", "niveau", "nocturne",
        "noisette", "nomade", "nombre", "nord", "note", "nougat", "noyau", "nuage",
        "nuance", "nuque", "nylon", "oasis", "objet", "octave", "oiseau", "olive",
        "ombre", "onde", "ongle", "opale", "orange", "orbite", "orgue", "orme",
        "ortie", "osier", "outil", "ouvert", "ovale", "ozone", "pacte", "pagode",
        "paille", "palais", "palmier", "panier", "panneau", "papillon", "paquet", "parade",
        "parc", "parfum", "parole", "passage", "pastel", "patin", "patte", "pause",
        "peigne", "pelote", "pelouse", "pendule", "penseur", "pente", "perle", "persil",
        "phare", "photo", "phrase", "piano", "pichet", "pierre", "pigeon", "pile",
        "pilote", "piment", "pince", "pinceau", "pirate", "piscine", "piste", "pivert",
        "pivot", "plage", "plaine", "plaisir", "planche", "plante", "plaque", "plateau",
        "plume", "poche", "poire", "poisson", "poivre", "pollen", "pomme", "pompe",
        "ponton", "porche", "portail", "poste", "potage", "poterie", "pouce", "poule",
        "prairie", "prince", "prisme", "profil", "projet", "prune", "puce", "pulpe",
        "quartz", "quatre", "quille", "quinoa", "racine", "radeau", "radis", "rafale",
        "raisin", "rampe", "rapide", "raquette", "rayon", "regard", "reine", "renard",
        "requin", "ressort", "retour", "rhino", "rideau", "rigole", "rivage", "rocher",
        "roman", "ronce", "rond", "roseau", "roue", "rouge", "route", "ruban",
        "ruche", "ruisseau", "sable", "sablier", "sabot", "safran", "salade", "samedi",
        "sandale", "saphir", "sapin", "sardine", "sauce", "saule", "savon", "sceau",
        "secret", "semaine", "sentier", "serpent", "sifflet", "signal", "silence", "soleil"
    ];
}