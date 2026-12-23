using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TranslationExtractor;

public sealed class WriterOptions
{
    public string OutDir = "";
    public string Placeholder = "TODO";
    public bool PrefillEn;
    public bool Fresh;
    /// <summary>Commentaire en tête de chaque fichier (variantes : « Variante : avec X »).</summary>
    public string? HeaderNote;
}

public sealed class LanguageWriter
{
    readonly WriterOptions opt;
    public string OutDir => opt.OutDir;
    readonly ContextResolver ctx;
    readonly OfficialFr official;
    readonly Report rep;
    public int Written, Preserved, Changed, Obsolete, Renamed, Moved;
    readonly HashSet<string> writtenPaths = new(StringComparer.OrdinalIgnoreCase);

    // Keys produced by this run, by scope ("DefInjected/<Folder>" or "Keyed"), and the translations found in all the
    // existing files of that scope before anything is written: a key the mod moved to another file (Fray, 09/12/2026)
    // takes its translation from its former file, which no longer keeps it as OBSOLETE.
    readonly Dictionary<string, HashSet<string>> produced = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, (string path, string inner, string? en, string? review)>> pools = new(StringComparer.OrdinalIgnoreCase);

    static string ScopeOf(string sub, string? folder) => folder == null ? sub : sub + "/" + folder;

    void LoadPool(string scope, string dir, SearchOption depth)
    {
        var pool = new Dictionary<string, (string path, string inner, string? en, string? review)>();
        if (Directory.Exists(dir))
            foreach (var path in Directory.EnumerateFiles(dir, "*.xml", depth))
            {
                var ex = LoadExisting(path);
                foreach (var kv in ex.Map)
                    if (!IsPlaceholder(kv.Value.inner) && !pool.ContainsKey(kv.Key))
                        pool[kv.Key] = (Path.GetFullPath(path), kv.Value.inner, kv.Value.en, ex.Review.TryGetValue(kv.Key, out var rv) ? rv : null);
            }
        pools[scope] = pool;
    }

    /// <summary>Key without translation in its file: take the translation it had in another file of the same scope.</summary>
    void TakeMoved(Existing existing, string scope, string path, string key)
    {
        if (existing.Map.TryGetValue(key, out var cur) && !IsPlaceholder(cur.inner)) return;
        if (!pools.TryGetValue(scope, out var pool) || !pool.TryGetValue(key, out var p)) return;
        if (string.Equals(p.path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return;
        existing.Map[key] = (p.inner, p.en);
        if (p.review != null) existing.Review[key] = p.review;
        Moved++;
    }

    /// <summary>Keys of an existing file that this run writes in another file of the same scope (not obsolete).</summary>
    void AddProducedElsewhere(Existing existing, string scope, HashSet<string> used)
    {
        if (!produced.TryGetValue(scope, out var keys)) return;
        foreach (var k in existing.Map.Keys) if (keys.Contains(k)) used.Add(k);
    }

    /// <summary>
    /// Files of a previous run that this run did not produce (all their keys disappeared): deleted when they only hold
    /// placeholders, otherwise rewritten with their translations as OBSOLETE comments (kept for later runs).
    /// Keys now written in another file of the same scope are not kept (their translation moved there).
    /// </summary>
    public void CleanOrphans()
    {
        if (opt.Fresh) return;
        foreach (var sub in new[] { "DefInjected", "Keyed" })
        {
            var dir = Path.Combine(opt.OutDir, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var path in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories).ToList())
            {
                if (writtenPaths.Contains(Path.GetFullPath(path))) continue;
                var existing = LoadExisting(path);
                var scope = sub == "Keyed" ? ScopeOf(sub, null) : ScopeOf(sub, Path.GetFileName(Path.GetDirectoryName(path)!));
                var elsewhere = new HashSet<string>();
                AddProducedElsewhere(existing, scope, elsewhere);
                if (existing.Map.Where(kv => !elsewhere.Contains(kv.Key)).All(kv => IsPlaceholder(kv.Value.inner)))
                {
                    File.Delete(path);
                    var d = Path.GetDirectoryName(path)!;
                    if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
                    rep.Warn(elsewhere.Count > 0
                        ? $"Fichier plus produit par l'extraction, supprimé (traductions reprises dans les fichiers où le mod a déplacé ses textes) : {Path.GetRelativePath(opt.OutDir, path)}"
                        : $"Fichier plus produit par l'extraction, supprimé (aucune traduction) : {Path.GetRelativePath(opt.OutDir, path)}");
                }
                else
                {
                    var sb = Header();
                    EmitObsolete(sb, existing, elsewhere);
                    Footer(sb);
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                    rep.Warn($"Fichier plus produit par l'extraction, traductions gardées en OBSOLETE : {Path.GetRelativePath(opt.OutDir, path)}");
                }
            }
        }
        if (Moved > 0) rep.Warn($"{Moved} traductions reprises d'un autre fichier (textes déplacés par le mod d'un fichier à l'autre)");
    }

    public LanguageWriter(WriterOptions opt, ContextResolver ctx, OfficialFr official, Report rep)
    { this.opt = opt; this.ctx = ctx; this.official = official; this.rep = rep; }

    static string San(string c)
    {
        while (c.Contains("--")) c = c.Replace("--", "- -");
        return c;
    }
    static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;");

    sealed class Existing
    {
        public Dictionary<string, (string inner, string? en)> Map = new();
        /// <summary>Review note above a translation ("Auto (...) : à relire"), kept while the translation is kept.</summary>
        public Dictionary<string, string> Review = new();
    }

    Existing LoadExisting(string path)
    {
        var ex = new Existing();
        if (!File.Exists(path)) return ex;
        try
        {
            var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            string? en = null;
            string? review = null;
            foreach (var n in doc.Root!.Nodes())
            {
                if (n is XComment c)
                {
                    var t = c.Value.Trim();
                    if (t.StartsWith("EN:")) en = t[3..].Trim();
                    else if (t.StartsWith("Auto (") && !t.StartsWith("Auto (clé renommée")) review = t;
                    else if (t.StartsWith("OBSOLETE"))
                    {
                        // traduction d'une clé disparue : la relire pour qu'elle survive aux réextractions suivantes
                        // (et soit réutilisée si la clé revient)
                        if (LangXml.Parse(t) is { } o && !ex.Map.ContainsKey(o.key))
                        {
                            var oen = Regex.Match(o.rest, @"^\s*EN: (.*)$", RegexOptions.Singleline);
                            ex.Map[o.key] = (o.inner, oen.Success ? oen.Groups[1].Value.Trim() : null);
                        }
                    }
                }
                else if (n is XElement e)
                {
                    var (key, value) = LangXml.Read(e);
                    ex.Map[key] = (string.Concat(value.Nodes().Select(x => x.ToString())), en);
                    en = null;
                    if (review != null) ex.Review[key] = review;
                    review = null;
                }
            }
        }
        catch (Exception e) { rep.Warn($"Fichier existant illisible {path}: {e.Message}"); }
        return ex;
    }

    // -------------------- DefInjected --------------------

    public void WriteDefs(List<Entry> entries, string targetPackageId)
    {
        var groups = entries.GroupBy(e =>
        {
            var file = e.Origin == targetPackageId ? e.File : "Patches_" + e.File.Replace("Patched_", "");
            return (e.Folder, file);
        }).ToList();
        if (!opt.Fresh)
            foreach (var f in groups.GroupBy(g => g.Key.Folder))
            {
                var scope = ScopeOf("DefInjected", f.Key);
                produced[scope] = f.SelectMany(g => g.Select(e => e.Key)).ToHashSet();
                LoadPool(scope, Path.Combine(opt.OutDir, "DefInjected", f.Key), SearchOption.TopDirectoryOnly);
            }
        foreach (var g in groups)
        {
            var path = Path.Combine(opt.OutDir, "DefInjected", g.Key.Folder, g.Key.file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var sb = Header();
            var existing = opt.Fresh ? new Existing() : LoadExisting(path);
            // anciens dossiers (classe exacte au lieu du type à base de données) : reprendre leurs entrées, puis les supprimer
            var legacyPaths = g.Select(e => e.LegacyFolder).Where(f => f != "" && f != g.Key.Folder).Distinct()
                .Select(f => Path.Combine(opt.OutDir, "DefInjected", f, g.Key.file)).Where(File.Exists).ToList();
            if (!opt.Fresh)
                foreach (var lp in legacyPaths)
                {
                    var legacyEx = LoadExisting(lp);
                    foreach (var kv in legacyEx.Map)
                        if (!existing.Map.TryGetValue(kv.Key, out var cur) || IsPlaceholder(cur.inner))
                        {
                            existing.Map[kv.Key] = kv.Value;
                            if (legacyEx.Review.TryGetValue(kv.Key, out var rv)) existing.Review[kv.Key] = rv;
                        }
                }
            var defScope = ScopeOf("DefInjected", g.Key.Folder);
            if (!opt.Fresh) foreach (var e in g) TakeMoved(existing, defScope, path, e.Key);
            var used = new HashSet<string>();
            var seenKeys = new HashSet<string>();
            var vanished = Vanished(existing, g.Select(e => e.Key));
            foreach (var e in g)
            {
                if (!seenKeys.Add(e.Key)) continue;
                Rename(existing, vanished, used, e.Key, e.LegacyPath == null ? null : e.DefName + "." + e.LegacyPath, e.Value, e.Items);
                used.Add(e.Key);
                var (c, max, isShort) = ctx.ForDef(e);
                if (e.Note != null) c = (string.IsNullOrEmpty(c) ? "" : c + " | ") + (e.Note.StartsWith("texte de la traduction anglaise du mod") ? "Texte remplacé : " : "Texte absent du XML : ") + e.Note;
                var soft = ctx.IsSoftDef(e);
                var fr = official.Def(e.Folder, e.Key);
                EmitEntry(sb, e.Key, e.Value, e.Items, c, max, isShort, e.Marked, fr, existing,
                    $"{e.DefTypeName}.{e.Path}", soft, e.Prefill);
            }
            AddProducedElsewhere(existing, defScope, used);
            EmitObsolete(sb, existing, used);
            Footer(sb);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true)); writtenPaths.Add(Path.GetFullPath(path));
            foreach (var lp in legacyPaths)
            {
                File.Delete(lp);
                var dir = Path.GetDirectoryName(lp)!;
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                rep.Warn($"Dossier DefInjected corrigé : {Path.GetFileName(dir)} -> {g.Key.Folder} ({g.Key.file}, traductions reprises)");
            }
        }
    }

    bool IsPlaceholder(string inner)
    {
        var t = inner.Trim();
        return t == "" || t == opt.Placeholder || Regex.IsMatch(t, @"^(\s*<li>\s*" + Regex.Escape(opt.Placeholder) + @"\s*</li>\s*)+$");
    }

    // -------------------- Keyed --------------------

    public void WriteKeyed(List<KeyedEntry> entries)
    {
        var keyedScope = ScopeOf("Keyed", null);
        if (!opt.Fresh)
        {
            produced[keyedScope] = entries.Select(k => k.Key).ToHashSet();
            LoadPool(keyedScope, Path.Combine(opt.OutDir, "Keyed"), SearchOption.AllDirectories);
        }
        foreach (var g in entries.GroupBy(k => k.File))
        {
            var path = Path.Combine(opt.OutDir, "Keyed", g.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var sb = Header();
            var existing = opt.Fresh ? new Existing() : LoadExisting(path);
            if (!opt.Fresh) foreach (var k in g) TakeMoved(existing, keyedScope, path, k.Key);
            var used = new HashSet<string>();
            var vanished = Vanished(existing, g.Select(k => k.Key));
            foreach (var k in g)
            {
                Rename(existing, vanished, used, k.Key, null, k.Value, null);
                if (k.Carry != null && (!existing.Map.TryGetValue(k.Key, out var cur) || IsPlaceholder(cur.inner))) existing.Map[k.Key] = (k.Carry, San(k.Value).Trim());
                used.Add(k.Key);
                var (c, max, isShort) = ctx.ForKeyed(k);
                var usage = k.Usages.Count > 0 ? ContextResolver.UsageHint(k.Usages) : "";
                string? ctxText = k.Note != null ? (string.IsNullOrEmpty(c) ? "" : c + " | ") + k.Note : c;
                if (!string.IsNullOrEmpty(usage)) ctxText = (ctxText == null ? "" : ctxText + " | ") + "utilisé dans : " + usage;
                var fr = official.Keyed(k.Key);
                EmitEntry(sb, k.Key, k.Value, null, ctxText, max, isShort, true, fr, existing,
                    k.Usages.Count > 0 ? string.Join("; ", k.Usages.Take(3)) : null);
            }
            AddProducedElsewhere(existing, keyedScope, used);
            EmitObsolete(sb, existing, used);
            Footer(sb);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true)); writtenPaths.Add(Path.GetFullPath(path));
        }
    }

    /// <summary>
    /// Translations of the plain texts of one written file, by English text: used to carry the translations of defs
    /// the game cannot reach over to Keyed (DottedMenus).
    /// </summary>
    public Dictionary<string, string> ByEnglish(string relPath)
    {
        var res = new Dictionary<string, string>();
        if (opt.Fresh) return res;
        foreach (var v in LoadExisting(Path.Combine(opt.OutDir, relPath)).Map.Values)
            if (v.en != null && !IsPlaceholder(v.inner) && !v.inner.Contains("<li>")) res.TryAdd(v.en, v.inner.Trim());
        return res;
    }

    // -------------------- clés renommées --------------------

    public static string EnKey(string value, List<string>? items = null) => items != null ? LiKey(items) : San(value).Trim();
    static string EnKeyOf(string comment) => comment.Contains("<li>") ? string.Join("\u0001", LiValues(comment)) : comment;
    /// <summary>List items as <see cref="LiValues"/> reads them back from the EN comment.</summary>
    static string LiKey(List<string> items) => string.Join("\u0001", LiValues(string.Concat(items.Select(i => "<li>" + San(i) + "</li>"))));

    readonly Dictionary<string, string> renamedFrom = new();

    /// <summary>Existing translations whose key is no longer produced, by key.</summary>
    Dictionary<string, (string inner, string? en)> Vanished(Existing existing, IEnumerable<string> keys)
    {
        var now = keys.ToHashSet();
        return existing.Map.Where(kv => !now.Contains(kv.Key) && !IsPlaceholder(kv.Value.inner)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>
    /// New key without translation: take over the translation of its former key (legacy), else of the vanished keys of
    /// the same file that had exactly the same English text, when they all have the same translation.
    /// </summary>
    void Rename(Existing existing, Dictionary<string, (string inner, string? en)> vanished, HashSet<string> used, string key, string? legacy, string value, List<string>? items)
    {
        renamedFrom.Remove(key);
        if (vanished.Count == 0) return;
        if (existing.Map.TryGetValue(key, out var cur) && !IsPlaceholder(cur.inner)) return;
        var en = EnKey(value, items);
        if (en == "") return;
        if (legacy != null && vanished.TryGetValue(legacy, out var old) && (old.en == null || EnKeyOf(old.en) == en))
        {
            existing.Map[key] = (old.inner, old.en ?? en);
            used.Add(legacy); Renamed++;
            return;
        }
        var same = vanished.Where(v => v.Value.en != null && EnKeyOf(v.Value.en) == en).ToList();
        if (same.Count == 0 || same.Select(v => v.Value.inner.Trim()).Distinct().Count() > 1) return;
        existing.Map[key] = same[0].Value;
        renamedFrom[key] = same[0].Key;
        foreach (var v in same) used.Add(v.Key);
        Renamed++;
    }

    // -------------------- commun --------------------

    StringBuilder Header()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<LanguageData>\n\n");
        if (opt.HeaderNote != null) sb.Append("  <!-- " + San(opt.HeaderNote) + " -->\n\n");
        return sb;
    }
    static void Footer(StringBuilder sb) => sb.Append("</LanguageData>\n");

    void EmitEntry(StringBuilder sb, string key, string value, List<string>? items, string? context, int? max, bool isShort,
        bool marked, string? frOfficial, Existing existing, string? where, bool soft = false, string? prefill = null)
    {
        if (prefill != null) context = (string.IsNullOrEmpty(context) ? "" : context + " | ") + prefill;
        string enText = items != null ? string.Join(" | ", items) : value;
        sb.Append("  <!-- EN: ").Append(San(items != null
            ? "\n" + string.Join("\n", items.Select(i => "    <li>" + i + "</li>")) + "\n  "
            : value)).Append(" -->\n");
        if (items == null && Extraction.EdgeSpaceNote(value) is { } edge)
            sb.Append("  <!-- ").Append(edge).Append(" -->\n");

        var ctxParts = new List<string>();
        if (!string.IsNullOrEmpty(context)) ctxParts.Add(context!);
        else if (!marked) ctxParts.Add("champ non marqué [MustTranslate] : probablement du texte, à vérifier");
        if (where != null && context == null) { /* rien */ }
        if (ctxParts.Count > 0)
            sb.Append("  <!-- Contexte: ").Append(San(string.Join(" | ", ctxParts))).Append(" -->\n");

        var ph = ContextResolver.FindPlaceholders(enText);
        if (ph.Count > 0)
            sb.Append("  <!-- Conserver tels quels : ").Append(San(string.Join(" ", ph))).Append(" -->\n");

        int len = enText.Length;
        int? lim = max ?? (isShort ? (int)Math.Ceiling(len * 1.3) + 2 : null);
        if (Regex.IsMatch(enText, "[㐀-鿿]"))
        {
            lim = null;   // texte source en chinois : un nombre de caractères n'a pas de sens pour le français
            sb.Append("  <!-- Texte source en chinois : pas de limite de longueur calculée -->\n");
        }
        if (lim != null)
            sb.Append(soft
                ? $"  <!-- Limite souple (nom d'objet, indicative) : ~{lim} car. (EN: {len}) max={lim} soft -->\n"
                : $"  <!-- Limite: ~{lim} car. (EN: {len}) max={lim} -->\n");

        if (!string.IsNullOrEmpty(frOfficial))
            sb.Append("  <!-- FR du jeu de base : ").Append(San(frOfficial!)).Append(" -->\n");

        // valeur : existante > en > placeholder
        string? keep = null;
        if (existing.Map.TryGetValue(key, out var ex))
        {
            var exInner = ex.inner.Trim();
            bool isPlaceholder = exInner == opt.Placeholder || (opt.PrefillEn && exInner == Esc(enText)) || exInner.Contains("<li>" + opt.Placeholder + "</li>");
            // pré-remplissage jamais modifié : suivre l'anglais s'il a changé (sinon on garderait l'ancien anglais)
            if (prefill != null && items != null && ex.en != null && LiValues(exInner).SequenceEqual(LiValues(ex.en))) isPlaceholder = true;
            if (prefill != null && items == null && ex.en != null && EnKey(System.Net.WebUtility.HtmlDecode(exInner)) == ex.en) isPlaceholder = true;
            if (!isPlaceholder && exInner != "")
            {
                keep = ex.inner;
                Preserved++;
                if (renamedFrom.TryGetValue(key, out var from))
                    sb.Append("  <!-- Auto (clé renommée par le mod, reprise de ").Append(San(from)).Append(") : à relire -->\n");
                else if (existing.Review.TryGetValue(key, out var review))
                    sb.Append("  <!-- ").Append(review).Append(" -->\n");
                if (ex.en != null && items != null && ex.en.Contains("<li>") && EnKeyOf(ex.en) != LiKey(items))
                {
                    sb.Append("  <!-- ATTENTION : liste EN modifiée depuis la traduction. Anciens éléments EN: ").Append(San(string.Join(" ¶ ", LiValues(ex.en)))).Append(" -->\n");
                    Changed++;
                }
                // the comment holds the text with "--" written "- -": compare in that form
                else if (ex.en != null && items == null && ex.en != EnKey(value))
                {
                    sb.Append("  <!-- ATTENTION : texte EN modifié depuis la traduction. Ancien EN: ").Append(San(ex.en)).Append(" -->\n");
                    Changed++;
                }
            }
        }
        sb.Append("  ").Append(LangXml.Open(key));
        if (keep != null) sb.Append(keep);
        else if (items != null)
        {
            sb.Append('\n');
            foreach (var i in items)
                sb.Append("    <li>").Append(opt.PrefillEn || prefill != null ? Esc(i) : opt.Placeholder).Append("</li>\n");
            sb.Append("  ");
        }
        else if (value.Trim() == "") { /* empty English text: nothing to translate, left empty (not TODO) */ }
        else sb.Append(opt.PrefillEn || prefill != null ? Esc(value) : opt.Placeholder);
        sb.Append(LangXml.Close(key)).Append("\n\n");
        Written++;
    }

    /// <summary>Valeurs des &lt;li&gt; d'un contenu XML ou d'un commentaire EN (texte brut, entités décodées).</summary>
    static List<string> LiValues(string s) =>
        Regex.Matches(s, @"<li>(.*?)</li>", RegexOptions.Singleline).Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim()).ToList();

    /// <summary>Début du commentaire EN d'une clé saisie à la main (texte que le mod n'a pas en anglais) : gardée telle quelle,
    /// jamais passée en OBSOLETE.</summary>
    const string ManualKeyNote = "(clé ajoutée à la main";

    void EmitObsolete(StringBuilder sb, Existing existing, HashSet<string> used)
    {
        foreach (var kv in existing.Map)
        {
            if (used.Contains(kv.Key)) continue;
            var inner = kv.Value.inner.Trim();
            if (inner == opt.Placeholder) continue;
            if (kv.Value.en?.StartsWith(ManualKeyNote) == true)
            {
                sb.Append("  <!-- EN: ").Append(San(kv.Value.en)).Append(" -->\n  ").Append(LangXml.Open(kv.Key)).Append(kv.Value.inner).Append(LangXml.Close(kv.Key)).Append("\n\n");
                Written++;
                continue;
            }
            sb.Append("  <!-- OBSOLETE (clé disparue de l'extraction) : ").Append(LangXml.Open(kv.Key))
              .Append(San(inner)).Append(LangXml.Close(kv.Key));
            if (!string.IsNullOrEmpty(kv.Value.en)) sb.Append(" EN: ").Append(San(kv.Value.en!));   // found again if the key is renamed
            sb.Append(" -->\n\n");
            Obsolete++;
        }
    }
}

/// <summary>Vérification d'un dossier de traduction produit par l'outil.</summary>
public static class Checker
{
    public static int Run(string path)
    {
        var files = Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.xml", SearchOption.AllDirectories).ToList()
            : new List<string> { path };
        // out\<id>\Languages\French : vérifier aussi les variantes conditionnelles du mod (out\<id>\Variantes\*\Languages\French)
        var pd = new DirectoryInfo(path);
        if (Directory.Exists(path) && pd.Parent?.Name == "Languages" && pd.Parent.Parent != null)
            foreach (var ld in LangFile.LangDirs(pd.Parent.Parent.FullName, pd.Name).Skip(1))
                files.AddRange(Directory.EnumerateFiles(ld, "*.xml", SearchOption.AllDirectories));
        int todo = 0, tooLong = 0, missingPh = 0, total = 0, softLong = 0, edge = 0;
        foreach (var f in files)
        {
            XDocument doc;
            try { doc = XDocument.Load(f); } catch { continue; }
            string? en = null; int? max = null; bool soft = false, edgeL = false, edgeR = false;
            foreach (var n in doc.Root?.Nodes() ?? Enumerable.Empty<XNode>())
            {
                if (n is XComment c)
                {
                    var t = c.Value.Trim();
                    if (t.StartsWith("EN:")) { en = t[3..].Trim(); max = null; soft = false; edgeL = edgeR = false; }
                    if (t.StartsWith("Espaces à conserver")) { edgeL = t.Contains("au début"); edgeR = t.Contains("à la fin"); }
                    var m = Regex.Match(t, @"max=(\d+)( soft)?");
                    if (m.Success) { max = int.Parse(m.Groups[1].Value); soft = m.Groups[2].Success; }
                }
                else if (n is XElement e)
                {
                    total++;
                    var (key, ve) = LangXml.Read(e);
                    var val = ve.HasElements ? string.Join(" | ", ve.Elements("li").Select(x => x.Value)) : ve.Value;
                    var rel = Path.GetFileName(f);
                    var vm = Regex.Match(f, @"[\\/]Variantes[\\/]([^\\/]+)[\\/]");
                    if (vm.Success) rel = $"[avec {vm.Groups[1].Value}] {rel}";
                    if (val.Contains("TODO")) { todo++; Console.WriteLine($"TODO       {rel}: {key}"); }
                    else
                    {
                        var shown = DisplayLength(val);
                        if (max != null && shown > max) { if (soft) { softLong++; Console.WriteLine($"LONG (souple) {rel}: {key} ({shown}>{max}) {val}"); } else { tooLong++; Console.WriteLine($"TROP LONG  {rel}: {key} ({shown}>{max}) {val}"); } }
                        if (edgeL && !val.StartsWith(" ") || edgeR && !val.EndsWith(" ")) { edge++; Console.WriteLine($"ESPACE     {rel}: {key} espace " + (edgeL && !val.StartsWith(" ") ? "au début" : "à la fin") + $" manquante (texte assemblé par le code) [{val}]"); }
                        if (en != null)
                            foreach (var ph in ContextResolver.FindPlaceholders(en))
                                if (ph.StartsWith("{") && !val.Contains(ph) && !PronounReplaced(ph, val)) { missingPh++; Console.WriteLine($"PLACEHOLDER {rel}: {key} manque {ph}"); }
                    }
                    en = null; max = null; soft = false; edgeL = edgeR = false;
                }
            }
        }
        Console.WriteLine($"\n{total} entrées : {todo} TODO, {tooLong} trop longues, {missingPh} placeholders manquants" + (edge > 0 ? $", {edge} espace(s) de début ou de fin manquante(s)" : "")
            + (softLong > 0 ? $" ({softLong} noms d'objet au-delà de la limite souple, à apprécier)." : "."));
        // fichiers de mots (Strings/*.txt) : un fichier n'est copié dans le pack que sans TODO
        var (txtFiles, txtTodo) = Directory.Exists(path) ? StringsFiles.CountTodo(path, "TODO") : (0, 0);
        if (txtFiles > 0) Console.WriteLine($"Fichiers de mots : {txtFiles} fichiers, {txtTodo} lignes TODO.");
        return todo + tooLong + missingPh + edge + txtTodo == 0 ? 0 : 1;
    }

    /// <summary>
    /// A pronoun symbol of the English text may legitimately be absent from the French one:
    /// possessives are often dropped (Conventions §6), and {X_pronoun}/{X_objective} are often
    /// replaced by the gender form {X_gender ? il : elle}.
    /// </summary>
    static bool PronounReplaced(string ph, string val)
    {
        var m = Regex.Match(ph, @"^\{(\w+?)_(pronoun|objective|possessive|objectivePronoun|possessivePronoun|reflexive)\}$");
        if (!m.Success) return false;
        if (m.Groups[2].Value.StartsWith("possessive")) return true;
        // replaced by the gender form, or by the name itself to avoid an agreement ({LOVER_nameDef})
        var p = m.Groups[1].Value;
        return val.Contains("{" + p + "_gender") || val.Contains("{" + p + "_nameDef}") || val.Contains("{" + p + "_nameFull}") || val.Contains("{" + p + "_labelShort}");
    }

    /// <summary>Length as displayed: a gender form {X_gender ? a : b : c} counts as its longest variant.</summary>
    static int DisplayLength(string val) =>
        Regex.Replace(val, @"\{\w+_gender\s*\?([^}]*)\}", m => m.Groups[1].Value.Split(':').Select(s => s.Trim()).OrderByDescending(s => s.Length).First()).Length;
}
