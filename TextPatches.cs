using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TranslationExtractor;

/// <summary>
/// List elements found only by index while that index depends on the player's mods: added by a patch to another mod's
/// def (comps of GravshipLaunch, StatPart of a vanilla stat, lines of customEffectDescriptions…), or placed after a
/// MayRequire element of the same list (Brewery, EPOE tips). The index depends on every other mod adding to the same
/// list, on the load order and on the mods that are absent. A DefInjected key would land on another element for most players.
/// These texts are translated by an XML patch instead, which finds the element by its English text and replaces it:
/// the texts become Keyed entries (DFP_TextPatch.xml, translated with the usual tools, never read by the game) and
/// out\&lt;mod&gt;\Patches\DFP_TextPatch.xml holds the operations with a {{key}} mark, replaced by the translation when
/// Sync-Translations.ps1 copies it (operations still at TODO are left out).
/// Unlike the tKey of the XML Extensions menus, the text of the def itself changes: also in another language while the
/// pack is active (choice of the user, 03/12/2026).
/// </summary>
public static class TextPatches
{
    public const string KeyedFile = "DFP_TextPatch.xml";
    const string PatchFile = "DFP_TextPatch.xml";

    public static bool Is(Entry e) => e.PatchSel != null && e.Items == null && e.Raw.Trim() != "";

    public static void Convert(List<Entry> entries, List<KeyedEntry> keyed, LanguageWriter writer, string outDir, Report rep)
    {
        var patchPath = Path.Combine(outDir, "Patches", PatchFile);
        var nested = entries.Where(e => e.PatchNested).ToList();
        if (nested.Count > 0)
            rep.Notes.Add($"Éléments de liste sans handle ajoutés par patch, textes plus profonds non convertis (index instable) : {nested.Count} (ex. {nested[0].Key})");
        var conv = entries.Where(Is).ToList();
        if (conv.Count == 0) { Remove(patchPath); return; }
        var moved = conv.ToHashSet();
        entries.RemoveAll(moved.Contains);

        // translations already typed under the index keys, found by their English text in the same files
        var carry = new Dictionary<string, string>();
        var langDir = writer.OutDir;
        var roots = new List<string> { langDir };
        var varRoot = Path.Combine(outDir, "Variantes");
        if (Directory.Exists(varRoot))
            roots.AddRange(Directory.EnumerateDirectories(varRoot).Select(v => Path.Combine(v, "Languages", Path.GetFileName(langDir))));
        foreach (var folder in conv.Select(e => e.Folder).Distinct())
            foreach (var r in roots)
            {
                var d = Path.Combine(r, "DefInjected", folder);
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.EnumerateFiles(d, "*.xml"))
                    foreach (var kv in writer.ByEnglish(Path.GetRelativePath(langDir, f))) carry.TryAdd(kv.Key, kv.Value);
            }

        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Patch>\n");
        sb.Append("  <!-- Généré par TranslationExtractTool (TextPatches) : éléments de liste sans handle ajoutés par patch, retrouvés par leur texte anglais. {{clé}} = traduction de Keyed\\DFP_TextPatch.xml, remplacée par Sync-Translations.ps1. -->\n");
        var byKey = new Dictionary<string, KeyedEntry>();
        var ops = new HashSet<string>();
        foreach (var e in conv)
        {
            var key = "DFP_TP_" + Hash(e.PatchSel!, 6) + "_" + Hash((e.PatchList ?? e.Leaf) + "\n" + e.Value, 10);
            if (!byKey.TryGetValue(key, out var k))
            {
                k = byKey[key] = new KeyedEntry { File = KeyedFile, Key = key, Value = e.Value, Note = $"{e.DefTypeName} {e.DefName} ({e.PatchList ?? e.Leaf}, ex. {e.Key}) : index variable selon les mods (élément ajouté par patch ou après un élément conditionnel)" };
                if (carry.TryGetValue(LanguageWriter.EnKey(e.Value), out var c)) k.Carry = c;
                keyed.Add(k);
            }
            var en = Regex.Replace(e.Raw.Trim(), @"[ \t\r\n]+", " ");
            // object element: its text field; line of a text list: the <li> itself
            var tag = e.PatchList != null ? "li" : e.Leaf;
            var xpath = e.PatchList != null ? $"{e.PatchSel}//{e.PatchList}/li[normalize-space(.)={DottedDefs.Literal(en)}]"
                                            : $"{e.PatchSel}//li[normalize-space({e.Leaf})={DottedDefs.Literal(en)}]/{e.Leaf}";
            if (!ops.Add(xpath)) continue;
            sb.Append("  <Operation Class=\"PatchOperationReplace\">\n    <success>Always</success>\n    <xpath>").Append(SecurityElement.Escape(xpath))
              .Append("</xpath>\n    <value><").Append(tag).Append(">{{").Append(key).Append("}}</").Append(tag).Append("></value>\n  </Operation>\n");
        }
        sb.Append("</Patch>\n");
        Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
        File.WriteAllText(patchPath, sb.ToString(), new UTF8Encoding(true));
        rep.Notes.Add($"Éléments de liste sans handle ajoutés par patch (index variable selon les mods) : {conv.Count} textes en {byKey.Count} clés Keyed ({KeyedFile}), {ops.Count} opérations de patch par texte anglais (Patches\\{PatchFile})");
        Console.WriteLine($"Textes par patch (éléments ajoutés sans handle) : {byKey.Count} clés, {ops.Count} opérations.");
    }

    static void Remove(string path)
    {
        if (!File.Exists(path)) return;
        File.Delete(path);
        var d = Path.GetDirectoryName(path)!;
        if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
    }

    static string Hash(string s, int n) => System.Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..n].ToLowerInvariant();
}
