namespace CaptionStudio.App.Services.Discovery;

/// <summary>
/// Reads the sandbox box names out of the text of a Sandboxie.ini file. This
/// is pure text processing: no file is opened here.
/// </summary>
public static class SandboxieIniParser
{
    private const char Bom = '\uFEFF';

    /// <summary>
    /// Returns the sandbox box names (the section headers of the file) in
    /// file order, without duplicates. Internal sections (<c>GlobalSettings</c>,
    /// <c>UserSettings_*</c> and the template sections), comments, a leading
    /// byte order mark and malformed headers are left out.
    /// </summary>
    /// <param name="iniText">The whole text of a Sandboxie.ini file.</param>
    public static IReadOnlyList<string> GetBoxNames(string iniText)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(iniText))
        {
            return names;
        }

        if (iniText[0] == Bom)
        {
            iniText = iniText[1..];
        }

        foreach (string line in iniText.Split(['\r', '\n']))
        {
            string? name = TryParseSectionHeader(line);
            if (name is null || IsInternalSection(name))
            {
                continue;
            }

            if (seen.Add(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// Reads a section header line (<c>[Name]</c> at line start, surrounding
    /// whitespace allowed) and returns the trimmed name. Returns null for
    /// anything that is not a well-formed header, so comments, keys and
    /// malformed lines are ignored.
    /// </summary>
    private static string? TryParseSectionHeader(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '[')
        {
            return null;
        }

        int closingBracket = trimmed.IndexOf(']', 1);
        if (closingBracket < 0)
        {
            // Malformed: no closing bracket.
            return null;
        }

        string name = trimmed[1..closingBracket].Trim();
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// True for the sections that hold settings or templates instead of a
    /// sandbox box: <c>GlobalSettings</c>, anything starting with
    /// <c>UserSettings_</c>, and <c>Template</c>, <c>Template_...</c>,
    /// <c>TemplateSettings</c> and <c>DefaultTemplates</c>. The comparison
    /// ignores case.
    /// </summary>
    private static bool IsInternalSection(string name) =>
        name.Equals("GlobalSettings", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("UserSettings_", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Template", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Template_", StringComparison.OrdinalIgnoreCase)
        || name.Equals("TemplateSettings", StringComparison.OrdinalIgnoreCase)
        || name.Equals("DefaultTemplates", StringComparison.OrdinalIgnoreCase);
}