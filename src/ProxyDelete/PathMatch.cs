namespace ProxyDelete;

public static class PathMatch
{
    public static string Normalize(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];

        path = Path.GetFullPath(path);
        var root = Path.GetPathRoot(path) ?? "";
        if (path.Length > root.Length)
            path = path.TrimEnd('\\');
        return path;
    }

    public static bool IsSameOrUnder(string candidate, string target)
    {
        var c = Normalize(candidate);
        var t = Normalize(target);
        if (string.Equals(c, t, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = t.EndsWith('\\') ? t : t + "\\";
        return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
