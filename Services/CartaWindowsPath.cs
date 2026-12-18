namespace TRG2._0_VNET.Services;


internal static class CartaWindowsPath
{
    private static bool ValidPart(string part) =>
        part.Length is > 0 and <= 255 && part == part.Trim() && !part.EndsWith('.')
        && !part.Any(c => char.IsControl(c) || "<>:\"/\\|?*%".Contains(c)
            || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');

    public static string Folder(string value)
    {
        var path = value.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.Length > 1024)
            throw new ArgumentException(@"Pega la ruta UNC de Windows, por ejemplo \\servidor\recurso\carpeta.");
        var parts = path[2..].TrimEnd('\\').Split('\\');
        if (parts.Length < 2 || parts.Any(part => !ValidPart(part)) ||
            parts[0].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new ArgumentException("Revisa el servidor, el recurso compartido y el nombre de la carpeta.");
        return @"\\" + string.Join('\\', parts);
    }


    public static string Pdf(string folder, string name)
    {
        if (!ValidPart(name) || name.Length < 5 || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *\.",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new ArgumentException("Selecciona un PDF con un nombre válido para Windows, sin rutas ni subcarpetas.");
        return Folder(folder) + "\\" + name;
    }
}
