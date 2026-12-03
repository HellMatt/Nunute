using System.IO;

namespace Nunute.Services;

public static class PortablePaths
{
    public const string DataFolderName = "Nunute";

    public static string RootDir => AppContext.BaseDirectory;

    public static string DataDir => Path.Combine(RootDir, DataFolderName);

    static PortablePaths() => EnsureInitialized();

    public static string GetDataPath(params string[] relativeParts)
    {
        string[] all = new string[relativeParts.Length + 1];
        all[0] = DataDir;
        Array.Copy(relativeParts, 0, all, 1, relativeParts.Length);
        return Path.Combine(all);
    }

    public static void EnsureInitialized()
    {
        Directory.CreateDirectory(DataDir);
        MigrateLegacyItems();
    }

    private static void MigrateLegacyItems()
    {
        string[] legacyDirs = { "icons-cache", "lang", "logs" };
        foreach (string dirName in legacyDirs)
        {
            string oldDir = Path.Combine(RootDir, dirName);
            string newDir = Path.Combine(DataDir, dirName);

            if (!Directory.Exists(oldDir))
                continue;

            try
            {
                if (!Directory.Exists(newDir))
                {
                    Directory.Move(oldDir, newDir);
                }
                else
                {
                    MergeDirectory(oldDir, newDir);
                    Directory.Delete(oldDir, recursive: true);
                }
            }
            catch
            {
                // Ignoré si un fichier est verrouillé
            }
        }

        string[] legacyFiles =
        {
            "apps.json",
            "presets.json",
            "config.json",
            "settings.json",
            "history.log",
            "session.log",
            "nunute.log"
        };

        foreach (string fileName in legacyFiles)
        {
            string oldFile = Path.Combine(RootDir, fileName);
            string newFile = Path.Combine(DataDir, fileName);

            if (!File.Exists(oldFile))
                continue;

            try
            {
                if (!File.Exists(newFile))
                    File.Move(oldFile, newFile);
                else
                    File.Delete(oldFile);
            }
            catch
            {
                // Ignoré si le fichier est en cours d'utilisation
            }
        }
    }

    private static void MergeDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(targetDir, Path.GetFileName(file));
            if (!File.Exists(destFile))
                File.Move(file, destFile);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSubDir = Path.Combine(targetDir, Path.GetFileName(subDir));
            MergeDirectory(subDir, destSubDir);
        }
    }
}