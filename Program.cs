using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TranslationExtractor;

static class Program
{
    const string Usage = @"TranslationExtractor — extrait les textes à traduire d'un mod RimWorld (defs + patchs + Keyed)

Usage :
  TranslationExtractor <mod> [options]      mod = chemin, packageId, ID Workshop ou nom
  TranslationExtractor --list-mods [filtre]
  TranslationExtractor --check <dossier|fichier>   vérifie une traduction (TODO, longueurs, placeholders)
  TranslationExtractor --calibrate <Core|Royalty|...>  compare l'extraction aux traductions FR officielles
  TranslationExtractor --fill-tm <dossier|packageId> [--tm-global]
                       remplit les TODO avec la traduction d'une entrée au même texte anglais (même mod, puis tout out\ avec --tm-global)
  TranslationExtractor --label-tables <id[,id2]> [--tables <dossier>]
                       décompose les libellés « matériau x motif » (Flooring Floors) et écrit/met à jour
                       label-patterns.csv et label-materials.csv (défaut : out\<premier id>)
  TranslationExtractor --fill-official <dossier|packageId|all> [--dry-run] [--to <rapport.csv>]
                       remplit les TODO avec la traduction officielle (Officiel.csv) du même anglais, même type de def et même champ
  TranslationExtractor --fill-labels <id[,id2]> [--tables <dossier>]
                       remplit les .label TODO à partir des deux tables traduites
                       (--relabel : régénère aussi les libellés déjà générés, après correction des tables)
     options de ces deux commandes : --label-folder TerrainDef (dossier DefInjected visé), --min-share 3
  TranslationExtractor --export-todo <id[,id2]|all> [--to <fichier>] [--batch 300]
                       écrit les entrées TODO dans une feuille texte (défaut : feuilles\todo_<id>_<date>.txt),
                       une ligne « id || fichier || clé || » par entrée, l'anglais et le contexte au-dessus
  TranslationExtractor --import <feuille>
                       recopie les traductions saisies dans la feuille (entrées encore à TODO seulement)
  TranslationExtractor --compare-ref <id> --ref <mod de traduction|ID Workshop|dossier>
                       compare notre traduction à une traduction tierce : libellés courts différents,
                       clés que seule la référence traduit (écrit out\<id>\compare-ref.csv)
  TranslationExtractor --audit-keys <id[,id2]|all>
                       entrées de out\ dont le champ sert d'identifiant dans le code (comparé, clé de dictionnaire,
                       clé Keyed...) : candidates à vérifier, puis réextraire le mod (écrit out\audit-keys.csv)
  TranslationExtractor --field-usage ""<dll1,dll2|@liste.txt>[|filtre]""
                       diagnostic : champs string utilisés comme identifiant dans ces DLL (+ Assembly-CSharp)

Options :
  --version 1.6        version du jeu visée (défaut : version installée)
  --with a,b           packageIds/noms de mods optionnels à considérer actifs
  --out <dossier>      sortie (défaut : <outil>\out\<packageId>)
  --lang French        nom du dossier de langue
  --placeholder TODO   valeur laissée dans chaque entrée
  --prefill-en         mettre le texte anglais comme valeur
  --skip-shipped       ne pas extraire les entrées que le mod traduit déjà lui-même (voir l'avertissement)
  --fresh              ne pas fusionner avec une sortie existante
  --strict             ignorer les champs sans [MustTranslate]
  --respect-conditions respecter IfModActive/MayRequire/FindMod (défaut : tout est supposé actif, pour extraire tous les textes)
  --variants          relevé seul (n'écrit pas les traductions) : pour chaque mod visé par une condition, textes qui diffèrent du
                       mod seul, dans out_variantes<packageId>.tsv
  --no-implicit        ne pas extraire les textes absents du XML (défauts du code, formes féminines/plurielles, voir implicit-rules.json)
  --scan-dll           analyser les DLL du mod pour trouver où les clés Keyed sont utilisées
  --game-dir <dossier> dossier RimWorld
  --workshop-dir <d>   dossier workshop\content\294100
  --mirror-dir <d>     miroir SteamCMD (défaut D:\Jeux\Rimworld\Miroir\mods\steamapps\workshop\content\294100), lu en dernier :
                       seulement les packageId absents du jeu, de Mods\ et du workshop
  --no-mirror          ignorer le miroir
";

    static string ToolDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            if (File.Exists(Path.Combine(d.FullName, "TranslationExtractor.csproj"))) return d.FullName;
            d = d.Parent;
        }
        return @"D:\Jeux\Rimworld\TranslationExtractTool";
    }

    /// <summary>The translation pack (Officiel.csv, Glossaire.csv, Remplissage_exclusions.csv), next to the tool.</summary>
    public static string PackDir => Path.Combine(ToolDir(), "..", "Dibolic_FrenchModsPack");

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string? target = null, outDir = null, with = null, lang = "French", placeholder = "TODO",
                gameDir = null, workDir = null, version = null, checkPath = null, calibrate = null, listFilter = null, probe = null;
        bool prefill = false, fresh = false, strict = false, scanDll = false, list = false, skipShipped = false, noImplicit = false, noTouched = false; bool variants = false; string? dumpDef = null;
        string? fillTm = null, labelTables = null, fillLabels = null, tablesDir = null; string labelFolder = "TerrainDef"; bool tmGlobal = false, relabel = false; int minShare = 3;
        string? fillOfficial = null; bool dryRun = false;
        string? fieldUsage = null, auditKeys = null;
        string? mirrorDir = null; bool noMirror = false;
        string? exportTodo = null, importSheet = null, sheetFile = null, compareRef = null, refArg = null; int batch = 0;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new Exception("Valeur manquante pour " + args[i]);
            switch (args[i])
            {
                case "--version": version = Next(); break;
                case "--with": with = Next(); break;
                case "--out": outDir = Next(); break;
                case "--lang": lang = Next(); break;
                case "--placeholder": placeholder = Next(); break;
                case "--prefill-en": prefill = true; break;
                case "--fresh": fresh = true; break;
                case "--skip-shipped": skipShipped = true; break;
                case "--strict": strict = true; break;
                case "--no-implicit": noImplicit = true; break;
                case "--no-touched": noTouched = true; break;
                case "--dump-def": dumpDef = Next(); break;
                case "--respect-conditions": GameEnv.AssumeAll = false; break;
                case "--variants": variants = true; break;
                case "--scan-dll": scanDll = true; break;
                case "--game-dir": gameDir = Next(); break;
                case "--workshop-dir": workDir = Next(); break;
                case "--mirror-dir": mirrorDir = Next(); break;
                case "--no-mirror": noMirror = true; break;
                case "--check": checkPath = Next(); break;
                case "--probe": probe = Next(); break;
                case "--calibrate": calibrate = Next(); break;
                case "--fill-tm": fillTm = Next(); break;
                case "--fill-official": fillOfficial = Next(); break;
                case "--dry-run": dryRun = true; break;
                case "--tm-global": tmGlobal = true; break;
                case "--label-tables": labelTables = Next(); break;
                case "--fill-labels": fillLabels = Next(); break;
                case "--tables": tablesDir = Next(); break;
                case "--label-folder": labelFolder = Next(); break;
                case "--min-share": minShare = int.Parse(Next()); break;
                case "--relabel": relabel = true; break;
                case "--export-todo": exportTodo = Next(); break;
                case "--to": sheetFile = Next(); break;
                case "--batch": batch = int.Parse(Next()); break;
                case "--import": importSheet = Next(); break;
                case "--compare-ref": compareRef = Next(); break;
                case "--field-usage": fieldUsage = Next(); break;
                case "--audit-keys": auditKeys = Next(); break;
                case "--ref": refArg = Next(); break;
                case "--list-mods": list = true; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) listFilter = args[++i]; break;
                case "-h": case "--help": Console.WriteLine(Usage); return 0;
                default: if (args[i].StartsWith("--")) { Console.Error.WriteLine("Option inconnue " + args[i]); return 2; } target = args[i]; break;
            }
        }

        if (checkPath != null) return Checker.Run(checkPath);
        // post-extraction helpers: they only read and write under out\ (or the given folder)
        var outRoot = Path.Combine(ToolDir(), "out");
        string[] Ids(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            if (fillTm != null) return TranslationMemory.Run(fillTm, outRoot, lang, placeholder, tmGlobal);
            if (fillOfficial != null) return OfficialFill.Run(fillOfficial, outRoot, lang, placeholder, PackDir, sheetFile, dryRun);
            if (labelTables != null) return LabelGen.Tables(Ids(labelTables), outRoot, lang, placeholder, tablesDir, labelFolder, minShare);
            if (fillLabels != null) return LabelGen.Fill(Ids(fillLabels), outRoot, lang, placeholder, tablesDir, labelFolder, minShare, relabel);
            if (exportTodo != null) return Worksheet.Export(Ids(exportTodo), outRoot, lang, placeholder, sheetFile, batch, ToolDir());
            if (importSheet != null) return Worksheet.Import(importSheet, outRoot, lang, placeholder);
        }
        catch (Exception e) when (fillTm != null || fillOfficial != null || labelTables != null || fillLabels != null || exportTodo != null || importSheet != null) { Console.Error.WriteLine(e.Message); return 2; }
        if (probe != null)
        {
            var pe = new GameEnv(); pe.Scan(); var rr = new Report();
            using var ti = new TypeIndex(pe.ManagedDir, Array.Empty<string>(), rr);
            if (probe.StartsWith("ctor:")) Probe2.Ctor(ti, probe[5..]); else Probe.Dump(ti, probe); return 0;
        }

        var env = new GameEnv();
        if (gameDir != null) env.GameDir = gameDir;
        if (workDir != null) env.WorkshopDir = workDir;
        if (noMirror) env.MirrorDir = null; else if (mirrorDir != null) env.MirrorDir = mirrorDir;
        if (version != null) env.Version = version;
        env.Scan();
        if (auditKeys != null) { GameEnv.AssumeAll = true; return AuditKeys.Run(auditKeys, env, Path.Combine(ToolDir(), "out"), lang, placeholder); }

        if (list)
        {
            foreach (var m in env.Index.Where(m => listFilter == null || m.Name.Contains(listFilter, StringComparison.OrdinalIgnoreCase) || m.PackageId.Contains(listFilter, StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine($"{m.PackageId,-45} {m.Name}   {(m.Official ? "(officiel)" : m.Root)}");
            return 0;
        }
        if (fieldUsage != null)
        {
            // diagnostic: identifier usages found in the given DLLs (comma-separated), optional filter after ':'
            var parts = fieldUsage.Split('|');
            var dllArg = parts[0].StartsWith("@") ? string.Join(",", File.ReadAllLines(parts[0][1..])) : parts[0];
            var idx = FieldUsageIndex.Build(dllArg.Split(',', StringSplitOptions.RemoveEmptyEntries).Append(Path.Combine(env.ManagedDir, "Assembly-CSharp.dll")));
            foreach (var kv in idx.All.Where(k => parts.Length < 2 || k.Key.Contains(parts[1], StringComparison.OrdinalIgnoreCase)).OrderBy(k => k.Key))
                Console.WriteLine($"{kv.Key}\t{string.Join(" ; ", kv.Value.Select(u => u.Kind + " " + u.Where))}");
            return 0;
        }
        if (compareRef != null)
        {
            if (refArg == null) { Console.Error.WriteLine("--compare-ref demande --ref <mod de traduction|ID Workshop|dossier>"); return 2; }
            try { return CompareRef.Run(compareRef, refArg, outRoot, lang, placeholder, env); }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
        }
        if (calibrate != null) target = calibrate;
        if (target == null) { Console.WriteLine(Usage); return 1; }

        var sw = Stopwatch.StartNew();
        var rep = new Report();
        ModMeta mod;
        try { mod = env.ResolveTarget(target); }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
        Console.WriteLine($"Cible : {mod}  ({mod.Root})  version {env.Version}");

        var extra = (with ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Passe "toutes conditions" : charger aussi les mods installés que la cible vise (IfModActive de LoadFolders,
        // MayRequire, PatchOperationFindMod), sinon ses patchs sur ces mods ne trouvent rien (ex. Intimacy sur VRE Highmate).
        var autoWith = TargetedMods(env, mod);
        var extraAll = extra.Concat(autoWith.Select(m => m.PackageId)).Distinct().ToArray();
        if (autoWith.Count > 0) rep.Notes.Add($"Mods visés par les conditions, chargés pour la passe « toutes conditions » : {string.Join(", ", autoWith.Select(m => m.Name))}");
        // active mods P reaches without naming them (xpath on their defs, defs built on a def P patches): see AffectedMods
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (GameEnv.AssumeAll && !mod.Official && !noTouched && calibrate == null)
        {
            var tm = AffectedMods.Find(env, mod, env.BuildLoadOrder(mod, extraAll, new Report()), outRoot, rep);
            if (tm.Count > 0)
            {
                rep.Notes.Insert(rep.Notes.Count - tm.Count, $"Mods actifs touchés par les patchs du mod sans être visés (xpath sur leurs defs, defs bâties sur une def qu'il patche), chargés dans une passe à part dont seules les clés de leurs defs sont gardées (--no-touched pour ne pas le faire) : {tm.Count}");
                touched.UnionWith(tm.Select(m => GameEnv.NormId(m.PackageId)));
            }
        }
        var sw0 = sw;
        string tid = mod.PackageId;

        // Une passe = un jeu de conditions. Par défaut deux passes : conditions respectées (mod seul), puis tout supposé actif
        // (variantes IfModActive/MayRequire/FindMod, CE...) ; l'union est extraite, la première passe l'emportant en cas de conflit
        // (des variantes exclusives peuvent se remplacer l'une l'autre : on garde alors les deux jeux de clés).
        // defName chargés (tous mods de l'ordre de chargement, toutes conditions) : une clé de l'English DefInjected
        // du mod dont la def n'existe plus nulle part est une clé périmée (def retirée par l'auteur), refusée par le jeu
        var loadedDefs = new HashSet<string>(StringComparer.Ordinal);
        // clés de l'English DefInjected du mod dont le premier champ n'existe pas dans la classe de la def (CMC_Xenotype.labelPlural)
        var badEnglishField = new HashSet<string>(StringComparer.Ordinal);
        List<Entry> Collect(bool assumeAll, bool note, string[]? orderIds = null)
        {
            GameEnv.AssumeAll = assumeAll;
            var order = env.BuildLoadOrder(mod, orderIds ?? (assumeAll ? extraAll : extra), rep);
            if (note) Console.WriteLine("Ordre : " + string.Join(" > ", order.Select(o => o.Name)));
            var pipe = new Pipeline(env, order, mod, rep);
            pipe.Load();
            Console.WriteLine($"[{(assumeAll ? "toutes conditions" : "conditions respectées")}] Defs chargées : {pipe.BaseDoc.DocumentElement!.ChildNodes.Count}, patchs : {pipe.Patches.Count}  ({sw.Elapsed.TotalSeconds:F1}s)");

            // DLL des mods (cible + dépendances) pour résoudre les types custom
            var dlls = order.Where(o => !o.Official).SelectMany(o => o.Folders)
                .Select(f => Path.Combine(f, "Assemblies")).Where(Directory.Exists).Distinct()
                .SelectMany(d => Directory.GetFiles(d, "*.dll")).ToList();
            using var types = new TypeIndex(env.ManagedDir, dlls, rep);
            var ext = new Extraction(types, rep) { IncludeUnmarked = !strict, CountOrigin = mod.PackageId, ImplicitDefaults = !noImplicit, Companions = CompanionFile.Load(Path.Combine(ToolDir(), "implicit-rules.json")) };

            // defs définies dans le XML chargé, avant les patchs : une def qu'un patch retire n'est retirée que pour
            // certaines combinaisons de mods (dossiers de compatibilité exclusifs supposés tous actifs ici) ; ses clés restent
            foreach (var n in pipe.BaseDoc.DocumentElement!.ChildNodes.OfType<System.Xml.XmlElement>())
            {
                var dn = n["defName"]?.InnerText.Trim();
                if (string.IsNullOrEmpty(dn)) continue;
                loadedDefs.Add(dn);
                if (n["recipeMaker"] != null) loadedDefs.Add("Make_" + dn);
            }
            // run B : tous les patchs
            var docB = pipe.Build(true);
            var defsByName = new Dictionary<string, List<System.Xml.XmlElement>>(StringComparer.Ordinal);
            foreach (var n in docB.DocumentElement!.ChildNodes.OfType<System.Xml.XmlElement>())
            {
                var dn = n["defName"]?.InnerText.Trim();
                if (string.IsNullOrEmpty(dn)) continue;
                loadedDefs.Add(dn);
                // un même defName peut exister dans deux types (StatDef Beauty, RoomStatDef Beauty)
                if (!defsByName.TryGetValue(dn, out var dl)) defsByName[dn] = dl = new();
                dl.Add(n);
                // recette générée par le jeu depuis recipeMaker (RecipeDefGenerator) : Make_<defName>
                if (n["recipeMaker"] != null) loadedDefs.Add("Make_" + dn);
            }
            if (assumeAll && !mod.Official)
                foreach (var f in mod.Folders)
                {
                    var di = Path.Combine(f, "Languages", "English", "DefInjected");
                    if (!Directory.Exists(di)) continue;
                    foreach (var file in Directory.EnumerateFiles(di, "*.xml", SearchOption.AllDirectories))
                    {
                        System.Xml.XmlDocument d = new();
                        try { d.Load(file); } catch { continue; }
                        foreach (var el in d.DocumentElement!.ChildNodes.OfType<System.Xml.XmlElement>())
                        {
                            var parts = el.Name.Split('.');
                            if (parts.Length < 2 || !defsByName.TryGetValue(parts[0], out var defEls)) continue;
                            // écartée seulement si aucune def de ce nom (tous types) n'accepte le chemin


                            bool anyOk = false, judged = false;
                            foreach (var defEl in defEls)
                            {
                                var cls = defEl.GetAttribute("Class"); if (cls == "") cls = defEl.Name;
                                var t = types.Resolve(cls);
                                if (t == null || !TypeIndex.IsDef(t)) { anyOk = true; break; }   // type inconnu : on garde
                                judged = true;
                                var fld = types.Field(t, parts[1]);
                                if (fld == null) continue;                                       // champ absent de cette classe
                                if (parts.Length >= 3 && fld.Field.FieldType.FullName != "System.String")
                                {
                                    // sous-champ d'un objet que la def n'a pas (absent du XML, non créé par le constructeur) :
                                    // le jeu ne peut pas l'injecter (WG_HeavyExoskeleton.generalRules.rulesStrings)
                                    if (defEl[parts[1]] == null && types.CtorCreates(t, fld.Field.Name) == false) continue;
                                    // dernier champ absent de la classe de l'élément visé (DMS subTurrets.0.command_Target)
                                    if (LastFieldMissing(types, t, defEl, parts)) continue;
                                }
                                anyOk = true; break;
                            }
                            if (judged && !anyOk) badEnglishField.Add(el.Name);
                        }
                    }
                }
            if (dumpDef != null) foreach (var n in docB.SelectNodes("//*[defName='" + dumpDef + "']")!.OfType<System.Xml.XmlElement>()) Console.WriteLine(n.OuterXml);
            var entriesB = ext.ExtractDefs(docB, o => true);
            // textes que seules les options du mod ajoutent (patchs OptionalPatch, PatchOperationModOption…) : clés nouvelles
            // seulement, un texte existant modifié par une option garderait sa traduction quand l'option est désactivée
            List<Entry> fromOptions = new();
            if (assumeAll && !mod.Official && pipe.TargetHasOptions)
            {
                var known = entriesB.Select(e => e.Folder + "/" + e.Key).ToHashSet();
                fromOptions = ext.ExtractDefs(pipe.Build(true, options: true), o => true).Where(e => !known.Contains(e.Folder + "/" + e.Key)).ToList();
                // un élément de plus renumérote les handles identiques (x -> x-0) : pas une nouvelle clé
                fromOptions = NotRenumbered(fromOptions, entriesB);
                rep.Notes.Add($"Textes ajoutés par les patchs liés à une option du mod (désactivée par défaut) : {fromOptions.Count}");
            }
            Console.WriteLine($"Entrées brutes : {entriesB.Count}  ({sw.Elapsed.TotalSeconds:F1}s)");

            if (mod.Official) return entriesB.Where(e => e.Origin == tid).ToList();
            var own = entriesB.Where(e => e.Origin == tid).ToList();
            var foreign = entriesB.Where(e => e.Origin != tid).ToList();
            // (key, text) pairs: a key can appear twice in one def with different texts (same TKey in two quest nodes),
            // keeping one text per key would report the other one as changed by the mod
            var baseline = new HashSet<string>();
            if (pipe.Patches.Any(p => p.Mod == mod) && foreign.Count > 0)
            {
                var docA = pipe.Build(false);
                foreach (var e in ext.ExtractDefs(docA, o => o != tid)) baseline.Add(e.Folder + "/" + e.Key + "\n" + e.Sig);
            }
            else foreach (var e in foreign) baseline.Add(e.Folder + "/" + e.Key + "\n" + e.Sig);
            var changed = foreign.Where(e => !baseline.Contains(e.Folder + "/" + e.Key + "\n" + e.Sig)).ToList();
            if (note) rep.Notes.Add($"Defs du mod : {own.Count} entrées ; textes ajoutés/modifiés par ses patchs sur d'autres mods : {changed.Count}");
            return own.Concat(changed).Concat(fromOptions).ToList();
        }

        var wantAll = GameEnv.AssumeAll;
        List<Entry> entries;
        Dictionary<string, (VariantCandidate c, List<Entry> list)> variantEntries = new();
        if (wantAll && !mod.Official)
        {
            Console.WriteLine("Étape : mod seul (conditions respectées)");
            var first = Collect(false, false);
            Console.WriteLine("Étape : toutes conditions supposées remplies");
            var all = Collect(true, true);    // laisse mod.Folders au maximum (Keyed de tous les dossiers)
            var skippedSnap = new Dictionary<string, int>(rep.SkippedUnmarked);   // variant passes must not inflate these counts
            var seen = first.Select(e => e.Folder + "/" + e.Key).ToHashSet();
            var onlyAll = NotRenumbered(all.Where(e => !seen.Contains(e.Folder + "/" + e.Key)), first);
            rep.Notes.Add($"Textes propres aux variantes conditionnelles (dossiers IfModActive, MayRequire, FindMod, CE...) : {onlyAll.Count} entrées en plus du mod seul");
            entries = first.Concat(onlyAll).ToList();
            ReportShiftedLists(first, all, rep);
            var du = rep.UnknownTypes.Distinct().ToList(); rep.UnknownTypes.Clear(); rep.UnknownTypes.AddRange(du);
            // variantes : une passe « mod seul + X » par mod X visé (X supposé actif même non installé). En extraction, seulement
            // si une clé change de texte selon les conditions, et seulement les mods seuls (pas les ensembles IfModActiveAll)
            var fSig0 = first.GroupBy(e => e.Folder + "/" + e.Key).ToDictionary(g => g.Key, g => g.First().Sig);
            bool conflicts = all.Any(e => fSig0.TryGetValue(e.Folder + "/" + e.Key, out var s) && s != e.Sig);
            if (variants || conflicts)
            {
                var runs = new List<(VariantCandidate c, List<Entry> list)>();
                var vcands = VariantCandidates(env, mod).Where(c => variants || !c.IsGroup).ToList();
                int vi = 0;
                Console.WriteLine($"Passes « avec X » (textes qui changent selon un mod) : {vcands.Count} au total");
                foreach (var c in vcands)
                {
                    GameEnv.Assumed.Clear(); GameEnv.Assumed.UnionWith(c.Assumed);
                    Console.WriteLine($"[{++vi}/{vcands.Count}] Variante : {c.Label}");
                    try { runs.Add((c, Collect(false, false, extra.Concat(c.Load).Distinct().ToArray()))); }
                    finally { GameEnv.Assumed.Clear(); }
                }
                GameEnv.AssumeAll = wantAll;
                // les passes de variantes ont recalculé les dossiers du mod : revenir au maximum (Keyed de tous les dossiers)
                env.ComputeFolders(mod, new HashSet<string>());
                du = rep.UnknownTypes.Distinct().ToList(); rep.UnknownTypes.Clear(); rep.UnknownTypes.AddRange(du);
                if (variants) return WriteVariantReport(mod, first, all, runs.Select(r => (r.c.Label, r.list)).ToList());
                variantEntries = VariantEntries(entries, runs, rep);
            }
            // defs that only exist under a condition X (absent from the mod alone): the "all conditions" pass also applies
            // every other condition Y to them, so the base holds the "with Y" text (EPOE menu with ABE, VVE upgrade nodes
            // with CE). One "all conditions except Y" pass per candidate gives the "without Y" text.
            if (!variants) ExceptVariants(first, all, entries, variantEntries);
            if (touched.Count > 0) TouchedPass(entries);
            rep.SkippedUnmarked.Clear(); foreach (var kv in skippedSnap) rep.SkippedUnmarked[kv.Key] = kv.Value;

        // active mods touched by the mod's patches (AffectedMods): one "all conditions" pass with them loaded, keeping only the
        // keys of their defs that the mod's patches change (written like keys patched on any other mod: Patches_* files)
        void TouchedPass(List<Entry> entries)
        {
            Console.WriteLine($"Passe avec les mods touchés : {touched.Count}");
            var tp = Collect(true, false, extraAll.Concat(touched).Distinct().ToArray());
            var have = entries.Select(e => e.Folder + "/" + e.Key).ToHashSet();
            var add = tp.Where(e => touched.Contains(GameEnv.NormId(e.Origin)) && have.Add(e.Folder + "/" + e.Key)).ToList();
            entries.AddRange(add);
            foreach (var g in add.GroupBy(e => GameEnv.NormId(e.Origin)))
                rep.Notes.Add($"  clés sur les defs de {g.Key} : {g.Count()}");
            if (add.Count == 0) rep.Notes.Add("  aucune clé modifiée sur les defs des mods touchés");
            GameEnv.AssumeAll = wantAll;
            env.ComputeFolders(mod, new HashSet<string>());
            var du = rep.UnknownTypes.Distinct().ToList(); rep.UnknownTypes.Clear(); rep.UnknownTypes.AddRange(du);
        }

        void ExceptVariants(List<Entry> first, List<Entry> all, List<Entry> entries, Dictionary<string, (VariantCandidate c, List<Entry> list)> variantEntries)
        {
            var firstDefs = first.Select(e => e.DefName).ToHashSet(StringComparer.Ordinal);
            var condDefs = all.Where(e => !firstDefs.Contains(e.DefName) && !LangXml.Unreachable(e.DefName) && !touched.Contains(GameEnv.NormId(e.Origin))).Select(e => e.DefName).ToHashSet(StringComparer.Ordinal);
            if (condDefs.Count == 0) return;
            var allByDef = all.Where(e => condDefs.Contains(e.DefName)).GroupBy(e => e.DefName).ToDictionary(g => g.Key, g => g.ToList());
            var rebased = new HashSet<string>(StringComparer.Ordinal);
            var cands = VariantCandidates(env, mod);   // leaves mod.Folders at "all conditions"
            // only try Y when a file of the mod that mentions one of these defs is tied to Y (it names Y, or sits in a folder
            // loaded under a condition naming Y): one extra pass per relevant candidate, not per candidate
            var lfConds = new List<(string dir, string cond)>();
            var lfPath = Path.Combine(mod.Root, "LoadFolders.xml");
            if (File.Exists(lfPath))
                foreach (Match m in Regex.Matches(File.ReadAllText(lfPath), "<li\\s+([^>]*IfMod[^>]*)>\\s*([^<]*?)\\s*</li>"))
                    lfConds.Add((Path.GetFullPath(Path.Combine(mod.Root, m.Groups[2].Value.Trim().TrimStart('/'))).TrimEnd('\\') + "\\", m.Groups[1].Value));
            var files = mod.Folders.SelectMany(f => new[] { "Defs", "Patches" }.Select(s => Path.Combine(f, s))).Where(Directory.Exists).Distinct()
                .SelectMany(d => Directory.EnumerateFiles(d, "*.xml", SearchOption.AllDirectories))
                .Select(p => { try { return (p, t: File.ReadAllText(p)); } catch { return (p, t: ""); } })
                .Where(x => condDefs.Any(d => x.t.Contains(d, StringComparison.Ordinal))).ToList();
            // ...and when one of those defs is not Y's own (a def of Y only exists with Y: no "without Y" text to give;
            // FrozenSnowFox Tweaks cites dozens of mods, each patching its own defs)
            bool Relevant(VariantCandidate c)
            {
                var tied = files.Where(x => c.Assumed.Any(a => x.t.Contains(a, StringComparison.OrdinalIgnoreCase)
                    || lfConds.Any(l => x.p.StartsWith(l.dir, StringComparison.OrdinalIgnoreCase) && l.cond.Contains(a, StringComparison.OrdinalIgnoreCase)))).ToList();
                if (tied.Count == 0) return false;
                return condDefs.Any(d => !c.Assumed.Contains(allByDef[d][0].Origin) && tied.Any(x => x.t.Contains(d, StringComparison.Ordinal)));
            }
            // Compter d'abord les passes pertinentes pour afficher la progression
            var relevantCandidates = cands.Where(c => !c.IsGroup && c.Id != null && Relevant(c)).ToList();
            int totalPasses = relevantCandidates.Count;
            if (totalPasses > 12) totalPasses = 12;   // la boucle avertit pour les passes écartées
            if (totalPasses > 0)
                Console.WriteLine($"Passes « toutes conditions sauf » : {totalPasses} au total");
            int passes = 0;
            foreach (var c in relevantCandidates)
            {
                if (++passes > 12) { rep.Warn($"Passes « toutes conditions sauf » limitées à 12 : {c.Label} et les suivants non essayés"); break; }
                GameEnv.Excluded.Clear();
                foreach (var a in c.Assumed) { GameEnv.Excluded.Add(a); GameEnv.Excluded.Add(GameEnv.NormId(a)); }
                var load = c.Load.Select(GameEnv.NormId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                List<Entry> without;
                Console.WriteLine($"[{passes}/{totalPasses}] Variante (toutes conditions sauf) : {c.Label}");
                try { without = Collect(true, false, extraAll.Where(i => !load.Contains(GameEnv.NormId(i)) && !GameEnv.Excluded.Contains(i)).ToArray()); }
                finally { GameEnv.Excluded.Clear(); }
                var woByDef = without.Where(e => condDefs.Contains(e.DefName)).GroupBy(e => e.DefName).ToDictionary(g => g.Key, g => g.ToList());
                var withY = new List<Entry>();
                foreach (var (def, wo) in woByDef)
                {
                    var al = allByDef[def];
                    var woSig = wo.Select(e => e.Key + "\n" + e.Sig).ToHashSet();
                    var alSig = al.Select(e => e.Key + "\n" + e.Sig).ToHashSet();
                    if (woSig.SetEquals(alSig)) continue;   // Y does not touch this def (or Y provides it: absent from woByDef)
                    // A def already rebased by an earlier Y (several mods provide or change it, e.g. the same scenario
                    // added by a VFE Ancients patch and a VQE Ancients patch): keep the first split only, a second
                    // variant would repeat keys of the base.
                    if (!rebased.Add(def)) { rep.Warn($"Def {def} modifiée par plusieurs mods conditionnels : variante « avec {c.Label} » non écrite (base = sans le premier), à vérifier"); continue; }
                    // with Y: keys whose text differs, or that only exist with Y
                    withY.AddRange(al.Where(e => !woSig.Contains(e.Key + "\n" + e.Sig)));
                    // base: the def as it is without Y (folder and file of the "all conditions" entries)
                    var proto = al[0];
                    entries.RemoveAll(e => e.DefName == def && al.Any(a => a.Folder == e.Folder));
                    foreach (var e in wo)
                    {
                        var same = al.FirstOrDefault(a => a.Key == e.Key) ?? proto;
                        e.Folder = same.Folder; e.LegacyFolder = same.LegacyFolder; e.File = same.File; e.Origin = same.Origin;
                        entries.Add(e);
                    }
                }
                if (withY.Count == 0) continue;
                var id = GameEnv.NormId(c.Id);
                if (variantEntries.TryGetValue(id, out var prev)) prev.list.AddRange(withY.Where(e => !prev.list.Any(p => p.Key == e.Key)));
                else variantEntries[id] = (c, withY);
                rep.Notes.Add($"Variante « avec {c.Label} » (defs propres aux conditions, base = toutes conditions sauf {c.Label}) : {withY.Count} clés -> Variantes\\{id}");
            }
            GameEnv.AssumeAll = wantAll;
            env.ComputeFolders(mod, new HashSet<string>());
            var du = rep.UnknownTypes.Distinct().ToList(); rep.UnknownTypes.Clear(); rep.UnknownTypes.AddRange(du);
        }
        }
        else if (variants) { Console.Error.WriteLine("--variants : sans objet avec --respect-conditions ou un contenu officiel"); return 2; }
        else entries = Collect(wantAll, true);

        if (calibrate != null) return Calibrate(env, mod, entries, rep);
        if (!mod.Official) entries.AddRange(EnglishDefInjected(mod, entries, rep, loadedDefs, badEnglishField));

        // Keyed
        Dictionary<string, List<string>> usages = new();
        if (scanDll)
            foreach (var d in mod.Folders.Select(f => Path.Combine(f, "Assemblies")).Where(Directory.Exists).Distinct())
                foreach (var dll in Directory.GetFiles(d, "*.dll"))
                    foreach (var kv in DllStringScanner.Scan(dll)) usages[kv.Key] = kv.Value;
        var keyed = new Extraction(null!, rep).ExtractKeyed(mod, usages);
        if (keyed.Count == 0 && mod.Folders.All(f => !Directory.Exists(Path.Combine(f, "Languages", "English", "Keyed"))))
            rep.Notes.Add("Aucun dossier Languages/English/Keyed dans le mod.");

        // traduction déjà embarquée par le mod : avertir, mesurer la couverture, option pour ne pas la ré-extraire
        var shipped = ShippedFrench.Load(mod, lang, rep);
        if (shipped.Any)
        {
            var sbShipped = new StringBuilder();
            var (doneDefs, doneKeyed) = shipped.Evaluate(entries, keyed, rep, sbShipped);
            rep.ShippedText = sbShipped.ToString();
            if (skipShipped)
            {
                var d = doneDefs.ToHashSet(); var k = doneKeyed.ToHashSet();
                entries = entries.Where(e => !d.Contains(e)).ToList();
                keyed = keyed.Where(x => !k.Contains(x)).ToList();
                rep.Notes.Add($"--skip-shipped : {doneDefs.Count} defs et {doneKeyed.Count} Keyed déjà traduits par le mod ne sont pas extraits.");
                Console.WriteLine($"--skip-shipped : {doneDefs.Count} defs et {doneKeyed.Count} Keyed ignorés.");
            }
        }

        outDir ??= Path.Combine(ToolDir(), "out", mod.PackageId);
        var langDir = Path.Combine(outDir, "Languages", lang);
        var rules = new ContextResolver(Path.Combine(ToolDir(), "context-rules.json"));
        var wo = new WriterOptions { OutDir = langDir, Placeholder = placeholder, PrefillEn = prefill, Fresh = fresh };
        var writer = new LanguageWriter(wo, rules, new OfficialFr(env.GameDir), rep);
        // menu texts and texts patched by their English text: from the variants into the base (found by their English text, whatever mods are active)
        foreach (var v in variantEntries.Values)
        {
            var mv = v.list.Where(e => (e.Folder == "XmlExtensions.SettingsMenuDef" && (e.TKeyField != null || e.OwnTKey != null) && e.Items == null && e.Raw.Trim() != "") || TextPatches.Is(e)).ToList();
            if (mv.Count == 0) continue;
            v.list.RemoveAll(mv.Contains);
            entries.AddRange(mv);
        }
        TextPatches.Convert(entries, keyed, writer, outDir, rep);
        DottedDefs.Convert(entries, keyed, writer, outDir, rep);
        writer.WriteDefs(entries, tid);
        writer.WriteKeyed(keyed);
        writer.CleanOrphans();
        WriteVariants(outDir, lang, placeholder, prefill, fresh, rules, env, tid, variantEntries, rep);
        var strings = StringsFiles.Extract(mod, langDir, placeholder, fresh, entries, rep);
        if (strings.Files > 0) Console.WriteLine($"Fichiers de mots (Strings) : {strings.Files} fichiers, {strings.Lines} lignes, {strings.Preserved} traductions reprises" +
                                                 (strings.Manual > 0 ? $", {strings.Manual} restructurés à la main (non réécrits)" : ""));

        WriteReport(outDir, mod, entries, keyed, writer, rep, env);
        Console.WriteLine($"\n{writer.Written} entrées écrites ({entries.Count} defs, {keyed.Count} keyed), {writer.Preserved} traductions conservées, " +
                          $"{writer.Changed} EN modifiés, {writer.Obsolete} obsolètes.");
        if (writer.Renamed > 0) Console.WriteLine($"{writer.Renamed} traductions reprises d'une clé renommée (commentaire « Auto (clé renommée… » à relire, sauf TKey de quête).");
        Console.WriteLine($"Sortie : {langDir}");
        Console.WriteLine($"Rapport : {Path.Combine(outDir, "report.txt")}  ({sw.Elapsed.TotalSeconds:F1}s)");
        return 0;
    }

    /// <summary>
    /// Without the entries that a second pass only renumbered: "x-0" is "x" when another "x" was added after it
    /// (the game reads "x" as the first one, loading both gives a "Duplicate" error).
    /// </summary>
    /// <summary>
    /// Listes dont les index changent entre la passe « mod seul » et la passe « toutes conditions » (élément inséré ou
    /// retiré avant la fin par un patch conditionnel). Un ajout en fin de liste est sans risque. Sinon : une clé commune
    /// au texte différent garde le texte « mod seul » (faux quand la condition est remplie : libellé sur la mauvaise case),
    /// et une clé propre à la variante tombe sur un autre élément (ou hors limites) quand la condition n'est pas remplie.
    /// </summary>
    static void ReportShiftedLists(List<Entry> first, List<Entry> all, Report rep)
    {
        static IEnumerable<(string prefix, int index)> Lists(Entry e)
        {
            var segs = e.Path.Split('.');
            for (int i = 0; i < segs.Length; i++)
                if (segs[i].Length > 0 && segs[i].All(char.IsDigit))
                    yield return (e.Folder + "/" + e.DefName + "." + string.Join('.', segs.Take(i)), int.Parse(segs[i]));
        }
        Dictionary<string, int> Max(List<Entry> l)
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in l) foreach (var (p, i) in Lists(e)) d[p] = Math.Max(d.TryGetValue(p, out var m) ? m : -1, i);
            return d;
        }
        var mf = Max(first); var ma = Max(all);
        var fSig = first.GroupBy(e => e.Folder + "/" + e.Key).ToDictionary(g => g.Key, g => g.First().Sig);
        var aSig = all.GroupBy(e => e.Folder + "/" + e.Key).ToDictionary(g => g.Key, g => g.First().Sig);
        // liste touchée : une clé commune aux deux passes a un texte différent, ou une clé de la variante a un index <= max « mod seul »
        var shifted = new SortedDictionary<string, (int conflicts, int extra)>(StringComparer.Ordinal);
        foreach (var e in all)
        {
            var k = e.Folder + "/" + e.Key;
            foreach (var (p, i) in Lists(e))
            {
                if (!mf.TryGetValue(p, out var maxF)) continue;      // liste absente du mod seul : ajout complet, sans risque
                bool conflict = fSig.TryGetValue(k, out var s) && s != e.Sig;
                bool extra = !fSig.ContainsKey(k) && i <= maxF;
                if (!conflict && !extra) continue;
                shifted.TryGetValue(p, out var c);
                shifted[p] = (c.conflicts + (conflict ? 1 : 0), c.extra + (extra ? 1 : 0));
                break;
            }
        }
        // clés « mod seul » absentes de la variante (élément retiré par la condition)
        var missing = first.Count(e => !aSig.ContainsKey(e.Folder + "/" + e.Key) && Lists(e).Any(x => shifted.ContainsKey(x.prefix)));
        // même clé, texte différent, hors listes (texte remplacé par une variante : CE, compat) : même limite
        var plain = all.Count(e => !Lists(e).Any() && fSig.TryGetValue(e.Folder + "/" + e.Key, out var s) && s != e.Sig);
        if (plain > 0) rep.Notes.Add($"Clés hors listes au texte différent selon une condition (le texte « mod seul » est gardé) : {plain}");
        if (shifted.Count == 0) return;
        // à risque : une même clé change de texte selon la condition (la passe « mod seul » l'emporte : texte faux
        // pour les joueurs qui ont le mod visé). Les clés propres à la variante ne donnent qu'une erreur de chargement
        // sans effet quand la condition n'est pas remplie (champ absent de l'élément, index hors limites).
        var risky = shifted.Where(x => x.Value.conflicts > 0).ToList();
        rep.Notes.Add($"Listes modifiées par une variante conditionnelle avant leur fin : {shifted.Count} ; à risque (même clé, texte différent selon la condition) : {risky.Count} listes, {risky.Sum(x => x.Value.conflicts)} clés ; clés propres à la variante (erreur sans effet sans la condition) : {shifted.Values.Sum(v => v.extra)} ; clés absentes de la variante : {missing}");
        foreach (var (p, v) in risky.Take(30)) rep.Notes.Add($"  à risque : {p} (clés au texte différent : {v.conflicts})");
    }

    static List<Entry> NotRenumbered(IEnumerable<Entry> added, List<Entry> before)
    {
        var sigs = before.Select(e => e.Folder + "/" + e.Key + "\n" + e.Sig).ToHashSet();
        return added.Where(e => !e.Path.Contains("-0")
            || !sigs.Contains(e.Folder + "/" + e.DefName + "." + Regex.Replace(e.Path, @"-0(?=\.|$)", "") + "\n" + e.Sig)).ToList();
    }

    /// <summary>Textes que le mod ne met que dans sa traduction anglaise (Languages/English*/DefInjected), absents du XML
    /// de ses defs (ex. Simple Improve : labels de WorkTypeDef) : le jeu les affiche, ils doivent être traduits.</summary>
    static List<Entry> EnglishDefInjected(ModMeta mod, List<Entry> entries, Report rep, HashSet<string> loadedDefs, HashSet<string> badField)
    {
        var noField = 0;
        var stale = new SortedSet<string>(StringComparer.Ordinal);
        var have = entries.Select(e => e.Folder + "/" + e.Key).ToHashSet();
        // dossier d'une sous-classe -> type à base de données, comme nos extractions
        var folderMap = entries.Where(e => e.LegacyFolder != "" && e.LegacyFolder != e.Folder).GroupBy(e => e.LegacyFolder).ToDictionary(g => g.Key, g => g.First().Folder);
        // champs déjà extraits (def + dernier segment) : une clé anglaise indexée (stages.0.label) en serait un doublon
        var leaves = entries.Select(e => e.Folder + "/" + e.DefName + "/" + e.Leaf).ToHashSet();
        var indexed = new System.Text.RegularExpressions.Regex(@"\.\d+(\.|$)");
        // chemins extraits par def : une clé anglaise qui s'en écarte sur un élément de liste nommé avant le dernier
        // champ (handle disparu : partie du corps renommée, handle à la casse différente) est périmée
        var paths = entries.GroupBy(e => e.Folder + "/" + e.DefName).ToDictionary(g => g.Key, g => g.Select(e => e.Path.Split('.')).ToList());
        var staleHandles = 0;
        var knownFolders = entries.SelectMany(e => new[] { e.Folder, e.LegacyFolder }).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.Ordinal);
        var underText = 0;
        var fromXml = entries.GroupBy(e => e.Folder + "/" + e.Key).ToDictionary(g => g.Key, g => g.First());
        var overridden = new HashSet<string>(StringComparer.Ordinal);
        var overrides = 0;
        var res = new List<Entry>();
        foreach (var f in mod.Folders)
        {
            var lang = Path.Combine(f, "Languages");
            if (!Directory.Exists(lang)) continue;
            foreach (var en in Directory.GetDirectories(lang).Where(d => Path.GetFileName(d).StartsWith("English", StringComparison.OrdinalIgnoreCase)))
            {
                var di = Path.Combine(en, "DefInjected");
                if (!Directory.Exists(di)) continue;
                foreach (var typeDir in Directory.GetDirectories(di))
                {
                    var folder = Path.GetFileName(typeDir);
                    // comme LoadedLanguage : un dossier qui ne nomme aucun type est relu sans sa dernière lettre (RecipeDefs -> RecipeDef)
                    if (!knownFolders.Contains(folder) && folder.Length > 3 && knownFolders.Contains(folder[..^1])) folder = folder[..^1];
                    if (folderMap.TryGetValue(folder, out var mapped)) folder = mapped;
                    foreach (var file in Directory.EnumerateFiles(typeDir, "*.xml", SearchOption.AllDirectories))
                    {
                        System.Xml.XmlDocument doc = new();
                        try { doc.Load(file); } catch { continue; }
                        foreach (var el in doc.DocumentElement!.ChildNodes.OfType<System.Xml.XmlElement>())
                        {
                            var key = el.Name; var dot = key.IndexOf('.');
                            if (dot <= 0) continue;
                            // clé aussi extraite du XML : le jeu injecte la traduction anglaise du mod quand l'anglais est
                            // actif (InjectIntoData_BeforeImpliedDefs), c'est donc ce texte que voit le joueur anglais
                            if (fromXml.TryGetValue(folder + "/" + key, out var xe) && overridden.Add(folder + "/" + key))
                            {
                                static string N(string s) => s.Replace("\r\n", "\n").Trim().Replace("\n", "\\n");
                                var li = el.ChildNodes.OfType<System.Xml.XmlElement>().Where(x => x.Name == "li").Select(x => N(x.InnerText)).ToList();
                                var txt = N(el.InnerText);
                                if (xe.Items != null ? li.Count > 0 && !li.SequenceEqual(xe.Items.Select(N)) : li.Count == 0 && txt != "" && txt != xe.Value)
                                {
                                    if (xe.Items != null) xe.Items = li; else { xe.Value = txt; xe.Raw = el.InnerText; }
                                    xe.Note = "texte de la traduction anglaise du mod (Languages/English/DefInjected), qui remplace en jeu celui du XML";
                                    overrides++;
                                }
                            }
                            if (have.Contains(folder + "/" + key)) continue;
                            if (indexed.IsMatch(key) && leaves.Contains(folder + "/" + key[..dot] + "/" + key[(key.LastIndexOf('.') + 1)..])) continue;
                            if (loadedDefs.Count > 0 && !IsLoadedOrImplied(key[..dot], loadedDefs) && !MentionedByMod(mod, key[..dot])) { stale.Add(folder + "/" + key[..dot]); continue; }
                            if (badField.Contains(key)) { noField++; continue; }
                            if (paths.TryGetValue(folder + "/" + key[..dot], out var known) && StaleHandle(key[(dot + 1)..].Split('.'), known)) { staleHandles++; continue; }
                            // prolonge un champ texte déjà extrait (RKCS_RemoveControlSpine.description.ThingDef) : chemin impossible
                            if (Enumerable.Range(dot + 1, key.Length - dot - 1).Any(i => key[i] == '.' && have.Contains(folder + "/" + key[..i]))) { underText++; continue; }
                            have.Add(folder + "/" + key);
                            var lis = el.ChildNodes.OfType<System.Xml.XmlElement>().Where(x => x.Name == "li").Select(x => x.InnerText).ToList();
                            if (lis.Count == 0 && string.IsNullOrWhiteSpace(el.InnerText)) continue;
                            res.Add(new Entry
                            {
                                Folder = folder, LegacyFolder = folder, File = Path.GetFileName(file), DefName = key[..dot], Path = key[(dot + 1)..],
                                Value = lis.Count == 0 ? el.InnerText : "", Items = lis.Count > 0 ? lis : null,
                                DefTypeName = folder.Contains('.') ? folder[(folder.LastIndexOf('.') + 1)..] : folder, TypeChain = new() { folder },
                                Origin = mod.PackageId, Marked = true, FieldType = lis.Count > 0 ? "List<string>" : "string",
                                Note = "texte fourni seulement par la traduction anglaise du mod (Languages/English/DefInjected)",
                            });
                        }
                    }
                }
            }
        }
        if (res.Count > 0) rep.Notes.Add($"Textes pris dans la traduction anglaise du mod (absents du XML des defs) : {res.Count}");
        if (overrides > 0) rep.Notes.Add($"Textes du XML remplacés par ceux de la traduction anglaise du mod (le jeu affiche ces derniers en anglais) : {overrides}");
        if (stale.Count > 0) rep.Notes.Add($"Defs de la traduction anglaise du mod introuvables (retirées du mod, clés ignorées) : {stale.Count} : {string.Join(", ", stale)}");
        if (noField > 0) rep.Notes.Add($"Clés de la traduction anglaise du mod sur un champ absent de la classe de la def (clés ignorées) : {noField}");
        if (underText > 0) rep.Notes.Add($"Clés de la traduction anglaise du mod placées sous un champ texte (chemin impossible, clés ignorées) : {underText}");
        if (staleHandles > 0) rep.Notes.Add($"Clés de la traduction anglaise du mod dont l'élément de liste n'existe plus dans la def (clés ignorées) : {staleHandles}");
        return res;
    }

    /// <summary>Def chargée, ou générée par le jeu à partir d'une def chargée (ThingDefGenerator_Buildings : Blueprint_X,
    /// Blueprint_Install_X, Frame_X ; corps Corpse_X ; viande Meat_X ; KeyBindingCategoryDef Architect_X d'une catégorie
    /// d'architecte ; recettes Make_X / Administer_X).</summary>
    static readonly string[] ImpliedPrefixes = { "Blueprint_Install_", "Blueprint_", "Frame_", "Corpse_", "Meat_", "Architect_", "Make_", "Administer_" };
    /// <summary>Le mod cite ce defName dans ses Defs ou Patches (tous dossiers, conditionnels compris) : def d'un mod
    /// visé mais non installé (Ultimate Patcher Concrete -> Expanded Materials), retirée seulement dans certaines
    /// combinaisons, etc. La clé est gardée : elle sert aux joueurs qui ont ce mod.</summary>
    static readonly Dictionary<string, string> modXmlText = new();
    static bool MentionedByMod(ModMeta mod, string defName)
    {
        if (!modXmlText.TryGetValue(mod.PackageId, out var all))
        {
            var sb = new System.Text.StringBuilder();
            foreach (var f in Directory.EnumerateFiles(mod.Root, "*.xml", SearchOption.AllDirectories))
            {
                var rel = f[(mod.Root.TrimEnd('\\', '/').Length + 1)..];
                if (rel.Contains("Languages" + Path.DirectorySeparatorChar) || rel.Contains("Languages/")) continue;
                // dossier d'une autre version du jeu (1.4\Defs…) : il cite encore les defs retirées depuis
                var top = rel.Split('\\', '/')[0];
                if (Regex.IsMatch(top, @"^\d+\.\d+$") && !mod.Folders.Any(x => x.StartsWith(Path.Combine(mod.Root, top), StringComparison.OrdinalIgnoreCase))) continue;
                // sans les commentaires : une def mise en commentaire par l'auteur est retirée (DMS_HeavyGears)
                try { sb.Append(Regex.Replace(File.ReadAllText(f), "<!--.*?-->", "", RegexOptions.Singleline)).Append('\n'); } catch { }
            }
            modXmlText[mod.PackageId] = all = sb.ToString();
        }
        return Regex.IsMatch(all, @"(?<![\w.])" + Regex.Escape(defName) + @"(?![\w])");
    }

    static bool IsLoadedOrImplied(string defName, HashSet<string> loaded)
    {
        if (loaded.Contains(defName)) return true;
        foreach (var p in ImpliedPrefixes)
            if (defName.StartsWith(p, StringComparison.Ordinal) && loaded.Contains(defName[p.Length..])) return true;
        return false;
    }

    /// <summary>Suit le chemin d'une clé (defName.champ.index|handle.champ…) dans le XML de la def et dans les classes :
    /// vrai seulement si l'objet visé est trouvé avec certitude et que sa classe n'a pas le dernier champ. Tout doute
    /// (type non résolu, élément introuvable, handle non reconnu) rend faux : la clé est gardée.</summary>
    static bool LastFieldMissing(TypeIndex types, Type defType, System.Xml.XmlElement defEl, string[] parts)
    {
        Type t = defType; System.Xml.XmlElement? x = defEl; Type? elem = null;
        for (int i = 1; i < parts.Length; i++)
        {
            var s = parts[i];
            bool last = i == parts.Length - 1;
            if (elem != null)
            {
                if (x == null) return false;
                var lis = x.ChildNodes.OfType<System.Xml.XmlElement>().Where(e => e.Name == "li").ToList();
                System.Xml.XmlElement? li = null;
                if (s.All(char.IsDigit)) { int n = int.Parse(s); if (n < lis.Count) li = lis[n]; }
                else
                {
                    var h = s; var dash = s.LastIndexOf('-'); if (dash > 0 && s[(dash + 1)..].All(char.IsDigit)) h = s[..dash];
                    li = lis.FirstOrDefault(e => HandleOf(types, e, elem).Contains(h));
                }
                if (li == null || last) return false;
                var cls = li.GetAttribute("Class");
                t = cls != "" ? types.Resolve(cls)! : elem;
                if (t == null) return false;
                x = li; elem = null;
                continue;
            }
            var f = types.Field(t, s);
            if (f == null) return last;
            if (last) return false;
            var ft = f.Field.FieldType;
            var child = x?[s];
            if (ft.IsGenericType && ft.Name.StartsWith("List`"))
            {
                elem = ft.GetGenericArguments()[0];
                x = child;
            }
            else
            {
                var cls = child?.GetAttribute("Class") ?? "";
                var nt = cls != "" ? types.Resolve(cls) : ft;
                if (nt == null || nt.FullName == "System.String") return false;
                t = nt; x = child;
            }
        }
        return false;
    }

    /// <summary>Noms possibles d'un élément de liste (champs [TranslationHandle] lus dans le XML, compClass par défaut).</summary>
    static HashSet<string> HandleOf(TypeIndex types, System.Xml.XmlElement li, Type elem)
    {
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cls = li.GetAttribute("Class");
        var t = cls != "" ? types.Resolve(cls) ?? elem : elem;
        foreach (var c in li.ChildNodes.OfType<System.Xml.XmlElement>())
        {
            var v = c.InnerText.Trim();
            if (v == "" || c.HasChildNodes && c.FirstChild is System.Xml.XmlElement) continue;
            res.Add(v.Replace(' ', '_'));
            var dot = v.LastIndexOf('.'); if (dot >= 0) res.Add(v[(dot + 1)..]);
        }
        foreach (var hf in types.HandleFields(t))
            if (li[hf.Field.Name] == null && types.DefaultTypeAssigned(t, hf.Field.Name) is { } dt) res.Add(dt);
        return res;
    }

    /// <summary>Le chemin anglais s'écarte des chemins extraits de la même def sur un segment qui n'est ni le dernier
    /// (champ), ni un index : élément de liste nommé introuvable. Exige au moins un champ commun (la def a été lue à cet endroit).</summary>
    static bool StaleHandle(string[] segs, List<string[]> known)
    {
        int best = 0;
        foreach (var k in known)
        {
            int i = 0;
            while (i < segs.Length && i < k.Length && string.Equals(segs[i], k[i], StringComparison.Ordinal)) i++;
            if (i > best) best = i;
        }
        if (best == 0 || best >= segs.Length - 1) return false;
        var seg = segs[best];
        if (seg.All(char.IsDigit)) return false;
        // verbes et outils : remaniés par les variantes conditionnelles (Combat Extended : Verb_ShootCE, outils CE),
        // traduites pour les joueurs qui les ont ; on ne juge pas ces handles
        if (segs[best - 1] is "verbs" or "tools") return false;
        // le segment doit être un élément de liste : d'autres chemins extraits ont, au même rang, un autre élément suivi de champs
        var prefix = segs.Take(best).ToArray();
        return known.Any(k => k.Length > best + 1 && k.Take(best).SequenceEqual(prefix) && !k[best].All(char.IsDigit));
    }

    /// <summary>Mods installés (hors officiels et cible) visés par les conditions du mod : IfModActive* de LoadFolders,
    /// MayRequire/MayRequireAnyOf de ses XML, noms de PatchOperationFindMod.</summary>
    static List<ModMeta> TargetedMods(GameEnv env, ModMeta mod)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lf = Path.Combine(mod.Root, "LoadFolders.xml");
        if (File.Exists(lf))
            foreach (Match m in Regex.Matches(File.ReadAllText(lf), "IfModActive(?:Any|All)?\\s*=\\s*\"([^\"]+)\""))
                foreach (var x in m.Groups[1].Value.Split(',')) ids.Add(x.Trim());
        var saved = GameEnv.AssumeAll; GameEnv.AssumeAll = true;
        try { env.ComputeFolders(mod, new HashSet<string>()); } finally { GameEnv.AssumeAll = saved; }
        foreach (var f in mod.Folders)
            foreach (var sub in new[] { "Defs", "Patches" })
            {
                var d = Path.Combine(f, sub);
                if (!Directory.Exists(d)) continue;
                foreach (var file in Directory.EnumerateFiles(d, "*.xml", SearchOption.AllDirectories))
                {
                    string t; try { t = File.ReadAllText(file); } catch { continue; }
                    foreach (Match m in Regex.Matches(t, "MayRequire(?:AnyOf)?\\s*=\\s*\"([^\"]+)\""))
                        foreach (var x in m.Groups[1].Value.Split(',')) ids.Add(x.Trim());
                    foreach (Match m in Regex.Matches(t, "<mods>(.*?)</mods>", RegexOptions.Singleline))
                        foreach (Match li in Regex.Matches(m.Groups[1].Value, "<li>\\s*(.*?)\\s*</li>", RegexOptions.Singleline))
                            names.Add(System.Net.WebUtility.HtmlDecode(li.Groups[1].Value));
                }
            }
        var res = new List<ModMeta>();
        foreach (var id in ids) { var m = env.FindByPackageId(id); if (m != null) res.Add(m); }
        foreach (var n in names) { var m = env.Index.FirstOrDefault(i => i.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); if (m != null) res.Add(m); }
        return res.Where(m => !m.Official && m.Root != mod.Root).GroupBy(m => m.Root).Select(g => g.First()).ToList();
    }

    /// <summary>Mods cités par les conditions du mod (IfModActive*, MayRequire*, FindMod), installés ou non, un par candidat ;
    /// plus un candidat par groupe IfModActiveAll de plusieurs mods. assumed = packageId et noms supposés actifs,
    /// load = packageId installés à charger (pour que les patchs trouvent leurs defs).</summary>
    static List<VariantCandidate> VariantCandidates(GameEnv env, ModMeta mod)
    {
        var ids = new List<string>(); var names = new List<string>(); var groups = new List<string[]>();
        void AddIds(string v) { foreach (var x in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) ids.Add(GameEnv.NormId(x)); }
        var lf = Path.Combine(mod.Root, "LoadFolders.xml");
        if (File.Exists(lf))
            foreach (Match m in Regex.Matches(File.ReadAllText(lf), "IfModActive(Any|All)?\\s*=\\s*\"([^\"]+)\""))
            {
                AddIds(m.Groups[2].Value);
                var g = m.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(GameEnv.NormId).ToArray();
                if (m.Groups[1].Value == "All" && g.Length > 1) groups.Add(g);
            }
        var saved = GameEnv.AssumeAll; GameEnv.AssumeAll = true;
        try { env.ComputeFolders(mod, new HashSet<string>()); } finally { GameEnv.AssumeAll = saved; }
        foreach (var f in mod.Folders)
            foreach (var sub in new[] { "Defs", "Patches" })
            {
                var d = Path.Combine(f, sub);
                if (!Directory.Exists(d)) continue;
                foreach (var file in Directory.EnumerateFiles(d, "*.xml", SearchOption.AllDirectories))
                {
                    string t; try { t = File.ReadAllText(file); } catch { continue; }
                    foreach (Match m in Regex.Matches(t, "MayRequire(?:AnyOf)?\\s*=\\s*\"([^\"]+)\"")) AddIds(m.Groups[1].Value);
                    foreach (Match m in Regex.Matches(t, "<mods>(.*?)</mods>", RegexOptions.Singleline))
                        foreach (Match li in Regex.Matches(m.Groups[1].Value, "<li>\\s*(.*?)\\s*</li>", RegexOptions.Singleline))
                            names.Add(System.Net.WebUtility.HtmlDecode(li.Groups[1].Value).Trim());
                }
            }
        var res = new List<VariantCandidate>();
        var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Add(string? id, string? name)
        {
            var m = id != null ? env.FindByPackageId(id) : env.Index.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (m != null && (m.Official || m.Root == mod.Root)) return;
            if (m == null && id != null && (id.StartsWith("ludeon.") || id == mod.PackageId)) return;
            var key = m?.PackageId ?? id ?? name!.ToLowerInvariant();
            if (!byKey.TryGetValue(key, out var i))
            {
                byKey[key] = i = res.Count;
                var label = m != null ? $"{m.Name} ({m.PackageId})" : id ?? name!;
                if (m == null) label += " [non installé]";
                res.Add(new VariantCandidate(label, m?.PackageId ?? id, new HashSet<string>(StringComparer.OrdinalIgnoreCase), m != null ? new List<string> { m.PackageId } : new(), false));
            }
            if (m != null) { res[i].Assumed.Add(m.PackageId); res[i].Assumed.Add(m.Name); }
            if (id != null) { res[i].Assumed.Add(id); if (res[i].Id == null) res[i] = res[i] with { Id = id }; }
            if (name != null) res[i].Assumed.Add(name);
        }
        foreach (var id in ids.Distinct()) Add(id, null);
        // nom d'un mod non installé : son packageId d'après les dépendances déclarées par les autres mods (même candidat que MayRequire)
        // (Combat Extended n'est jamais une dépendance déclarée : son packageId est connu ici)
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Combat Extended"] = "ceteam.combatextended" };
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            if (env.Index.Any(i => i.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                || !(env.DependencyNames.TryGetValue(n, out var nid) || known.TryGetValue(n, out nid))) Add(null, n);
            else Add(nid, n);
        foreach (var g in groups.GroupBy(g => string.Join(",", g)).Select(x => x.First()))
        {
            var parts = g.Select(id => res.FirstOrDefault(r => r.Assumed.Contains(id))).Where(r => r != null).ToList();
            if (parts.Count == 0) continue;
            res.Add(new VariantCandidate("ensemble " + string.Join(" + ", g), null, parts.SelectMany(p => p!.Assumed).ToHashSet(StringComparer.OrdinalIgnoreCase), parts.SelectMany(p => p!.Load).Distinct().ToList(), true));
        }
        return res;
    }

    /// <summary>Par mod X visé : clés dont le texte avec X diffère de la base (mod seul + clés propres aux variantes), et
    /// clés que seul X produit. Elles vont dans out\&lt;id&gt;\Variantes\&lt;X&gt;\ ; la base garde le texte « mod seul ».</summary>
    static Dictionary<string, (VariantCandidate c, List<Entry> list)> VariantEntries(List<Entry> baseEntries,
        List<(VariantCandidate c, List<Entry> list)> runs, Report rep)
    {
        // base par clé (DefName.chemin) : une passe de variante sans les DLL de compatibilité chargées par la passe « toutes
        // conditions » peut classer une def sous un autre dossier (CombatExtended.AmmoDef au lieu de ThingDef)
        var b = baseEntries.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.ToList());
        Entry? Base(Entry e) => b.TryGetValue(e.Key, out var l) ? l.FirstOrDefault(x => x.Folder == e.Folder) ?? (l.Count == 1 ? l[0] : null) : null;
        static string? ListPrefix(Entry e)
        {
            var segs = e.Path.Split('.');
            var i = Array.FindIndex(segs, s => s.Length > 0 && s.All(char.IsDigit));
            return i < 0 ? null : e.DefName + "." + string.Join('.', segs.Take(i));
        }
        var res = new Dictionary<string, (VariantCandidate c, List<Entry> list)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (c, list) in runs)
        {
            var seen = new HashSet<string>();
            var changed = new List<Entry>(); var absent = new List<Entry>();
            foreach (var e in list)
            {
                if (LangXml.Unreachable(e.DefName) || !seen.Add(e.Key)) continue;
                var be = Base(e);
                if (be == null) { absent.Add(e); continue; }
                if (be.Sig == e.Sig) continue;
                e.Folder = be.Folder; e.LegacyFolder = be.LegacyFolder; e.File = be.File; e.Origin = be.Origin;
                changed.Add(e);
            }
            if (changed.Count == 0) continue;
            // clé que seul X produit : gardée seulement dans une liste dont X change aussi un texte (index décalés) ;
            // ailleurs la passe « toutes conditions » l'a déjà mise dans la base
            var prefixes = changed.Select(ListPrefix).Where(p => p != null).ToHashSet();
            var sel = changed.Concat(absent.Where(e => ListPrefix(e) is { } p && prefixes.Contains(p))).ToList();
            foreach (var e in sel.Except(changed))
            {
                var sib = changed.First(x => ListPrefix(x) == ListPrefix(e));
                e.Folder = sib.Folder; e.LegacyFolder = sib.LegacyFolder; e.File = sib.File; e.Origin = sib.Origin;
            }
            if (c.Id == null) { rep.Warn($"Variante sans packageId connu, non écrite ({sel.Count} clés) : {c.Label}"); continue; }
            var id = GameEnv.NormId(c.Id);
            if (res.TryGetValue(id, out var prev)) { prev.list.AddRange(sel.Where(e => !prev.list.Any(p => p.Key == e.Key))); continue; }
            res[id] = (c, sel);
        }
        // une même clé dans deux variantes : chargée deux fois si les deux mods sont actifs (à trancher à la synchro)
        var dup = res.SelectMany(kv => kv.Value.list.Select(e => (k: e.Folder + "/" + e.Key, x: kv.Key))).GroupBy(t => t.k).Where(g => g.Count() > 1).ToList();
        if (dup.Count > 0) rep.Notes.Add($"Clés présentes dans plusieurs variantes : {dup.Count} (ex. {dup[0].Key} : {string.Join(", ", dup[0].Select(t => t.x))})");
        foreach (var (id, (c, l)) in res)
            rep.Notes.Add($"Variante « avec {c.Label} » : {l.Count(e => b.ContainsKey(e.Key))} clés au texte différent, {l.Count(e => !b.ContainsKey(e.Key))} propres à cette variante -> Variantes\\{id}");
        return res;
    }

    /// <summary>Écrit chaque variante avec LanguageWriter (fusion : traductions gardées, OBSOLETE, commentaires EN:) ;
    /// une variante qui n'est plus produite garde ses traductions en OBSOLETE, ou est supprimée si elle n'en a pas.</summary>
    static void WriteVariants(string outDir, string lang, string placeholder, bool prefill, bool fresh, ContextResolver rules, GameEnv env,
        string tid, Dictionary<string, (VariantCandidate c, List<Entry> list)> variants, Report rep)
    {
        var root = Path.Combine(outDir, "Variantes");
        var ids = variants.Keys.ToList();
        if (Directory.Exists(root))
            ids.AddRange(Directory.GetDirectories(root).Select(d => Path.GetFileName(d)!).Where(d => !variants.ContainsKey(d)));
        foreach (var id in ids)
        {
            var langDir = Path.Combine(root, id, "Languages", lang);
            var has = variants.TryGetValue(id, out var v);
            var wo = new WriterOptions { OutDir = langDir, Placeholder = placeholder, PrefillEn = prefill, Fresh = fresh,
                HeaderNote = has ? $"Variante : textes du mod quand {v.c.Label} est actif (synchro : dossier « avec {id} »)" : null };
            var w = new LanguageWriter(wo, rules, new OfficialFr(env.GameDir), rep);
            if (has) { w.WriteDefs(v.list, tid); Console.WriteLine($"Variante {id} : {v.list.Count} entrées, {w.Preserved} traductions conservées"); }
            else Console.WriteLine($"Variante {id} : plus produite");
            w.CleanOrphans();
            // dossiers vides laissés par le nettoyage
            var vd = Path.Combine(root, id);
            foreach (var d in Directory.Exists(vd) ? Directory.GetDirectories(vd, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList() : new())
                if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            if (Directory.Exists(vd) && !Directory.EnumerateFileSystemEntries(vd).Any()) Directory.Delete(vd);
        }
        if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
    }

    /// <summary>Relevé des variantes : pour chaque candidat, clés au texte différent du mod seul, ajoutées ou retirées ;
    /// les différences « toutes conditions » qu'aucun candidat seul n'explique sont marquées « non attribué ».</summary>
    static int WriteVariantReport(ModMeta mod, List<Entry> first, List<Entry> all, List<(string label, List<Entry> list)> runs)
    {
        static Dictionary<string, Entry> ByKey(List<Entry> l) => l.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        static bool IsList(Entry e) => e.Path.Split('.').Any(s => s.Length > 0 && s.All(char.IsDigit));
        static string T(Entry? e) => e == null ? "" : e.Sig.Replace("\u0001", " ¶ ").Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ");
        var f = ByKey(first);
        var rows = new List<string>();
        var explained = new HashSet<string>();
        var summary = new StringBuilder();
        summary.AppendLine($"Relevé des variantes : {mod.Name} ({mod.PackageId}) — mod seul : {f.Count} clés");
        void Compare(string label, Dictionary<string, Entry> v, bool unattributed)
        {
            int diff = 0, added = 0, removed = 0, lists = 0;
            foreach (var (k, e) in v)
            {
                string? kind = null;
                if (f.TryGetValue(k, out var fe)) { if (fe.Sig != e.Sig) kind = "différent"; }
                else kind = "ajoutée";
                if (kind == null || (unattributed && explained.Contains(k + "\n" + kind))) continue;
                if (!unattributed) explained.Add(k + "\n" + kind);
                if (kind == "différent") diff++; else added++;
                if (IsList(e)) lists++;
                rows.Add(string.Join('\t', label, kind, IsList(e) ? "liste" : "", e.Folder, e.Key, T(fe), T(e)));
            }
            foreach (var (k, fe) in f)
            {
                if (v.ContainsKey(k) || (unattributed && explained.Contains(k + "\nretirée"))) continue;
                if (!unattributed) explained.Add(k + "\nretirée");
                removed++; if (IsList(fe)) lists++;
                rows.Add(string.Join('\t', label, "retirée", IsList(fe) ? "liste" : "", fe.Folder, fe.Key, T(fe), ""));
            }
            if (diff + added + removed > 0 || !unattributed)
                summary.AppendLine($"  {label} : {diff} texte(s) différent(s), {added} clé(s) ajoutée(s), {removed} retirée(s) (dont {lists} en liste)");
        }
        foreach (var (label, list) in runs) Compare(label, ByKey(list), false);
        Compare("non attribué (toutes conditions)", ByKey(all), true);
        var dir = Path.Combine(ToolDir(), "out", "_variantes");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, mod.PackageId + ".tsv");
        File.WriteAllText(path, "candidat\ttype\tliste\tdossier\tclé\ttexte mod seul\ttexte variante\n" + string.Join("\n", rows) + "\n", new UTF8Encoding(true));
        File.WriteAllText(Path.ChangeExtension(path, ".txt"), summary.ToString(), new UTF8Encoding(true));
        Console.Write(summary);
        Console.WriteLine($"Relevé : {path}");
        return 0;
    }

    static void WriteReport(string outDir, ModMeta mod, List<Entry> entries, List<KeyedEntry> keyed, LanguageWriter w, Report rep, GameEnv env)
    {
        Directory.CreateDirectory(outDir);
        rep.Notes.Add("Non extraits (générés par le code du jeu) : recettes/terrains implicites, valeurs par défaut non littérales (ex. WorkTypeDef.label), textes ajoutés par des patchs C# (CE...). Les formes absentes du XML listées dans implicit-rules.json sont extraites (sauf --no-implicit).");
        var sb = new StringBuilder();
        sb.AppendLine($"Mod : {mod}  — version jeu {env.Version}");
        sb.AppendLine($"Entrées defs : {entries.Count}, Keyed : {keyed.Count}");
        foreach (var n in rep.Notes) sb.AppendLine("Note : " + n);
        sb.AppendLine("\n== Entrées par type de def ==");
        foreach (var g in entries.GroupBy(e => e.Folder).OrderByDescending(g => g.Count()))
            sb.AppendLine($"{g.Count(),6}  {g.Key}");
        if (rep.ShippedText != null) sb.Append(rep.ShippedText);
        if (rep.UnsupportedPatches.Count > 0)
        {
            sb.AppendLine("\n== Patchs non exécutés (classes C# personnalisées) : à vérifier à la main ==");
            foreach (var s in rep.UnsupportedPatches.Distinct()) sb.AppendLine("  " + s);
        }
        if (rep.UnknownTypes.Count > 0)
        {
            sb.AppendLine("\n== Types de def introuvables (DLL absente ?) ==");
            foreach (var s in rep.UnknownTypes) sb.AppendLine("  " + s);
        }
        if (rep.MissingMods.Count > 0)
        {
            sb.AppendLine("\n== Mods manquants ==");
            foreach (var s in rep.MissingMods.Distinct()) sb.AppendLine("  " + s);
        }
        if (rep.LookupSkipped.Count > 0)
        {
            sb.AppendLine("\n== Champs ignorés : utilisés comme identifiant par le code (comparés, clé de dictionnaire, clé Keyed...) ==");
            sb.AppendLine("   Une traduction casserait la recherche (cas Facial Animation RightEyeLabel). Une traduction déjà saisie passe en OBSOLETE.");
            foreach (var kv in rep.LookupSkipped.OrderByDescending(k => k.Value.Count))
                sb.AppendLine($"  {kv.Value.Count,6}  {kv.Key}  [{kv.Value.Reason}]  ex. {kv.Value.Example}");
        }
        if (rep.SkippedUnmarked.Count > 0)
        {
            sb.AppendLine("\n== Champs texte non marqués ignorés (top 40) ==");
            foreach (var kv in rep.SkippedUnmarked.OrderByDescending(k => k.Value).Take(40)) sb.AppendLine($"  {kv.Value,6}  {kv.Key}");
        }
        if (rep.Warnings.Count > 0)
        {
            sb.AppendLine("\n== Avertissements ==");
            foreach (var s in rep.Warnings.Take(200)) sb.AppendLine("  " + s);
        }
        File.WriteAllText(Path.Combine(outDir, "report.txt"), sb.ToString(), new UTF8Encoding(true));
    }

    static int Calibrate(GameEnv env, ModMeta mod, List<Entry> entries, Report rep)
    {
        var fr = new OfficialFr(env.GameDir, Path.GetFileName(mod.Root));
        var official = fr.AllDefKeys();
        var mine = entries.Select(e => e.Folder + "/" + e.Key).ToHashSet();
        var mineMarked = entries.Where(e => e.Marked).Select(e => e.Folder + "/" + e.Key).ToHashSet();
        // le jeu ne produit pas de clés en collection index (rulesStrings.N) : normaliser
        var missing = official.Where(k => !mine.Contains(k)).OrderBy(k => k).ToList();
        var extra = mine.Where(k => !official.Contains(k)).OrderBy(k => k).ToList();
        Console.WriteLine($"Officiel : {official.Count}  Extrait : {mine.Count}  (marqués : {mineMarked.Count})");
        // full lists, for analysis (the console shows 40 of each)
        var calDir = Path.Combine(ToolDir(), "out", "_calibrate");
        Directory.CreateDirectory(calDir);
        File.WriteAllLines(Path.Combine(calDir, Path.GetFileName(mod.Root) + "_manquants.txt"), missing, new UTF8Encoding(true));
        File.WriteAllLines(Path.Combine(calDir, Path.GetFileName(mod.Root) + "_en_trop.txt"), extra, new UTF8Encoding(true));
        Console.WriteLine($"Manquants (dans FR officiel, pas extraits) : {missing.Count}");
        foreach (var k in missing.Take(40)) Console.WriteLine("  - " + k);
        Console.WriteLine($"En trop (extraits, absents du FR officiel) : {extra.Count}");
        foreach (var k in extra.Take(40)) Console.WriteLine("  + " + k);
        Func<string, string> shape = k =>
        {
            var slash = k.IndexOf('/');
            var dot = k.IndexOf('.', slash);
            var s = k.Substring(0, slash) + "/" + (dot >= 0 ? k.Substring(dot + 1) : k);
            return System.Text.RegularExpressions.Regex.Replace(s, @"\b\d+\b", "N");
        };
        Console.WriteLine("-- manquants par forme --");
        foreach (var g in missing.GroupBy(shape).OrderByDescending(g => g.Count()).Take(40)) Console.WriteLine($"  {g.Count(),5} {g.Key}   ex: {g.First()}");
        Console.WriteLine("-- en trop par forme --");
        foreach (var g in extra.GroupBy(shape).OrderByDescending(g => g.Count()).Take(25)) Console.WriteLine($"  {g.Count(),5} {g.Key}   ex: {g.First()}");
        var extraUnmarked = extra.Where(k => !mineMarked.Contains(k)).Count();
        Console.WriteLine($"   dont non marqués : {extraUnmarked}");
        return 0;
    }
}

/// <summary>Mod cité par une condition du mod extrait (relevé et écriture des variantes).</summary>
public sealed record VariantCandidate(string Label, string? Id, HashSet<string> Assumed, List<string> Load, bool IsGroup);
