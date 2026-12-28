using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TranslationExtractor;

/// <summary>
/// Defs whose defName contains a dot: the game cuts a DefInjected key at its first dot, so no key can reach them.
/// XML Extensions menus are translated another way: out\&lt;mod&gt;\Patches\ gets a patch adding tKey / tKeyTip / tKeyMessage
/// to the elements (found by their English text), and the texts become Keyed entries (the menu shows the Keyed text of
/// the active language when there is one, else its own text: nothing changes in the other languages).
/// The texts of other dotted defs are left out and counted in report.txt.
/// </summary>
public static class DottedDefs
{
    const string MenuType = "XmlExtensions.SettingsMenuDef";
    const string KeyedFile = "DFP_XmlExtensionsMenu.xml";
    const string PatchFile = "DFP_XmlExtensionsMenu_tKeys.xml";

    public static void Convert(List<Entry> entries, List<KeyedEntry> keyed, LanguageWriter writer, string outDir, Report rep)
    {
        var patchPath = Path.Combine(outDir, "Patches", PatchFile);
        static bool IsMenuText(Entry e) => e.Folder == MenuType && (e.TKeyField != null || e.OwnTKey != null) && e.Items == null && e.Raw.Trim() != "";
        var dotted = entries.Where(e => LangXml.Unreachable(e.DefName)).ToList();
        // every XML Extensions menu (03/12/2026): a DefInjected key holds the list index of the setting, and options marked
        // MayRequire (or added by conditional patches) shift the index of the next ones depending on the player's mods.
        // A tKey is found by the English text instead: right for any combination of mods.
        var menuAll = entries.Where(e => !LangXml.Unreachable(e.DefName) && IsMenuText(e)).ToList();
        if (dotted.Count == 0 && menuAll.Count == 0) { Remove(patchPath); return; }
        entries.RemoveAll(e => LangXml.Unreachable(e.DefName));
        var moved = menuAll.ToHashSet();
        entries.RemoveAll(moved.Contains);

        var menu = dotted.Where(IsMenuText).Concat(menuAll).ToList();
        foreach (var g in dotted.Where(e => !IsMenuText(e)).GroupBy(e => e.Folder))
            rep.Notes.Add($"defName contenant un point, texte impossible à traduire par DefInjected, non extrait : {g.Count()} {g.Key} (ex. {g.First().Key})");
        if (menu.Count == 0) { Remove(patchPath); return; }

        // translations already typed: earlier DefInjected menu files (base and variants), found by their English text
        var carry = new Dictionary<string, string>();
        var langDir = writer.OutDir;
        var olds = new List<string>();
        var baseDir = Path.Combine(langDir, "DefInjected", MenuType);
        if (Directory.Exists(baseDir)) olds.AddRange(Directory.EnumerateFiles(baseDir, "*.xml"));
        var varRoot = Path.Combine(outDir, "Variantes");
        if (Directory.Exists(varRoot))
            foreach (var v in Directory.EnumerateDirectories(varRoot))
            {
                var d = Path.Combine(v, "Languages", Path.GetFileName(langDir), "DefInjected", MenuType);
                if (Directory.Exists(d)) olds.AddRange(Directory.EnumerateFiles(d, "*.xml"));
            }
        foreach (var f in olds)
            foreach (var kv in writer.ByEnglish(Path.GetRelativePath(langDir, f))) carry.TryAdd(kv.Key, kv.Value);

        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Patch>\n");
        sb.Append("  <!-- Généré par TranslationExtractTool (DottedDefs) : clés Keyed des menus XML Extensions dont le defName contient un point. -->\n");
        var ops = new HashSet<string>();
        var byKey = new Dictionary<string, KeyedEntry>();
        var shippedKeys = keyed.Select(k => k.Key).ToHashSet();
        int own = 0;
        foreach (var e in menu)
        {
            if (e.OwnTKey != null)
            {
                // key already set by the mod: a Keyed entry under it, no patch (the mod's own English Keyed wins if it has one)
                if (shippedKeys.Contains(e.OwnTKey)) continue;
                if (byKey.TryGetValue(e.OwnTKey, out var ok))
                {
                    if (ok.Value != e.Value) rep.Warn($"Menu XML Extensions {e.DefName} : tKey {e.OwnTKey} posé sur deux textes différents, le premier est gardé ({e.Path})");
                    continue;
                }
                ok = byKey[e.OwnTKey] = new KeyedEntry { File = KeyedFile, Key = e.OwnTKey, Value = e.Value, Note = $"menu XML Extensions {e.DefName} ({e.Leaf}, ex. {e.Path}), clé posée par le mod" };
                if (carry.TryGetValue(LanguageWriter.EnKey(e.Value), out var oc)) ok.Carry = oc;
                keyed.Add(ok); own++;
                continue;
            }
            var key = "DFP_XE_" + Hash(e.DefName, 6) + "_" + Hash(e.Value, 10);
            if (!byKey.TryGetValue(key, out var k))
            {
                k = byKey[key] = new KeyedEntry { File = KeyedFile, Key = key, Value = e.Value, Note = $"menu XML Extensions {e.DefName} ({e.Leaf}, ex. {e.Path})" };
                if (carry.TryGetValue(LanguageWriter.EnKey(e.Value), out var c)) k.Carry = c;
                keyed.Add(k);
            }
            if (!ops.Add(e.DefName + "\n" + e.TKeyField + "\n" + e.Leaf + "\n" + key)) continue;
            var xpath = $"Defs/{MenuType}[defName={Literal(e.DefName)}]/descendant-or-self::*[normalize-space({e.Leaf})={Literal(Regex.Replace(e.Raw.Trim(), @"[ \t\r\n]+", " "))}][not({e.TKeyField})]";
            sb.Append("  <Operation Class=\"PatchOperationAdd\">\n    <success>Always</success>\n    <xpath>").Append(SecurityElement.Escape(xpath))
              .Append("</xpath>\n    <value><").Append(e.TKeyField).Append('>').Append(key).Append("</").Append(e.TKeyField).Append("></value>\n  </Operation>\n");
        }
        sb.Append("</Patch>\n");
        if (ops.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
            File.WriteAllText(patchPath, sb.ToString(), new UTF8Encoding(true));
        }
        else Remove(patchPath);
        rep.Notes.Add($"Menus XML Extensions (clés Keyed, sans index de liste) : {menu.Count} textes en {byKey.Count} clés Keyed ({KeyedFile}), dont {own} sous la clé tKey déjà posée par le mod, et {ops.Count} opérations de patch (Patches\\{PatchFile})");
        Console.WriteLine($"Menus XML Extensions : {byKey.Count} clés Keyed ({own} posées par le mod), {ops.Count} opérations de patch.");
    }

    static void Remove(string path)
    {
        if (!File.Exists(path)) return;
        File.Delete(path);
        var d = Path.GetDirectoryName(path)!;
        if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
    }

    static string Hash(string s, int n) => System.Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..n].ToLowerInvariant();

    /// <summary>XPath 1.0 string literal (no escape exists: both quotes need concat). The game reads an xpath with
    /// ParseHelper.ParseString, which turns a backslash + n into a real line break, while the text of the def still holds the
    /// two characters: the pair is split between two concat arguments (28/12/2026).</summary>
    internal static string Literal(string s)
    {
        var parts = new List<string>();
        foreach (var p in Regex.Split(s, @"(?<=\\)(?=n)"))
        {
            if (!p.Contains('"')) parts.Add("\"" + p + "\"");
            else if (!p.Contains('\'')) parts.Add("'" + p + "'");
            else
                foreach (var q in Regex.Split(p, "(\")"))
                    if (q != "") parts.Add(q == "\"" ? "'\"'" : "\"" + q + "\"");
        }
        return parts.Count == 1 ? parts[0] : "concat(" + string.Join(", ", parts) + ")";
    }
}
