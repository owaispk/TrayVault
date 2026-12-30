using System.Text;

namespace TrayVault;

/// <summary>
/// Imports passwords from a CSV/text file. Two formats:
///  * no header:  name,username,password[,category[,pin]]   (one per line, # = comment)
///  * a header row containing a "password" column (e.g. browser exports: name,url,username,password)
/// </summary>
static class Importer
{
    public static (List<Entry> entries, int skipped) Parse(IEnumerable<string> lines)
    {
        var result = new List<Entry>();
        int skipped = 0;
        int nameCol = 0, userCol = 1, passCol = 2, catCol = 3, pinCol = 4, notesCol = -1;
        bool first = true;

        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#')) continue;
            var f = SplitCsv(raw);

            if (first)
            {
                first = false;
                var lower = f.Select(x => x.Trim().ToLowerInvariant()).ToList();
                if (lower.Contains("password"))
                {
                    passCol = lower.IndexOf("password");
                    nameCol = FirstIndex(lower, "name", "title", "url", "website", "site");
                    userCol = FirstIndex(lower, "username", "user", "login", "email");
                    catCol = FirstIndex(lower, "category", "group", "folder");
                    pinCol = FirstIndex(lower, "pin", "pin code", "pincode");
                    notesCol = FirstIndex(lower, "notes", "note", "comment", "comments");
                    continue;
                }
            }

            string Get(int i) => i >= 0 && i < f.Count ? f[i].Trim() : "";
            var entry = new Entry
            {
                Name = Get(nameCol),
                Username = Get(userCol),
                Password = Get(passCol),
                Pin = Get(pinCol),
                Notes = Get(notesCol),
            };
            var cat = Get(catCol);
            if (cat.Length > 0) entry.Category = cat;

            if (entry.Name.Length == 0 || entry.Password.Length == 0) { skipped++; continue; }
            result.Add(entry);
        }
        return (result, skipped);
    }

    static int FirstIndex(List<string> cols, params string[] names)
    {
        foreach (var n in names)
        {
            int i = cols.IndexOf(n);
            if (i >= 0) return i;
        }
        return -1;
    }

    /// <summary>Minimal CSV field splitter that understands "quoted, fields" and "" escapes.</summary>
    static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
