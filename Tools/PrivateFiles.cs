namespace Ghostbar.Tools;

/// <summary>Files that usually hold passwords or keys. Everything the AI reads goes to its provider, so these stay here.</summary>
public static class PrivateFiles
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".ssh", ".aws", ".netrc", "_netrc", ".npmrc", ".pypirc", ".git-credentials", ".pgpass",
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "credentials.json", "secrets.json",
    };

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".kdbx", ".ppk",
    };

    private static readonly string[] Templates = [".example", ".sample", ".template", ".dist"];

    /// <param name="name">Name of a file or folder, without its path.</param>
    public static bool IsPrivate(string name)
    {
        if (Names.Contains(name) || Extensions.Contains(Path.GetExtension(name))) return true;
        var isEnv = name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);
        return isEnv && !Templates.Any(t => name.EndsWith(t, StringComparison.OrdinalIgnoreCase));
    }
}
