namespace ItemPrices.Core;

/// <summary>
/// Resolves runtime data files consistently. Reads prefer the current working directory
/// (where a user running `dotnet run` keeps their stats/data files and edits appsettings),
/// then fall back to the app base directory (where the build copies content). This avoids the
/// previous split where stats files were read from CWD but Data/*.json from the base directory.
/// </summary>
public static class AppPaths
{
    /// <summary>
    /// Return the first existing path for <paramref name="relativePath"/> (CWD first, then base dir),
    /// or null if it exists in neither.
    /// </summary>
    public static string? FindExisting(string relativePath)
    {
        var cwd = Path.Combine(Directory.GetCurrentDirectory(), relativePath);
        if (File.Exists(cwd)) return cwd;

        var baseDir = Path.Combine(AppContext.BaseDirectory, relativePath);
        if (File.Exists(baseDir)) return baseDir;

        return null;
    }

    /// <summary>
    /// Return the first existing directory for <paramref name="relativePath"/> (CWD first, then base dir),
    /// or null if it exists in neither.
    /// </summary>
    public static string? FindExistingDirectory(string relativePath)
    {
        var cwd = Path.Combine(Directory.GetCurrentDirectory(), relativePath);
        if (Directory.Exists(cwd)) return cwd;

        var baseDir = Path.Combine(AppContext.BaseDirectory, relativePath);
        if (Directory.Exists(baseDir)) return baseDir;

        return null;
    }

    /// <summary>
    /// Path to write a runtime file to (current working directory), matching read precedence.
    /// </summary>
    public static string ForWrite(string fileName) =>
        Path.Combine(Directory.GetCurrentDirectory(), fileName);
}
