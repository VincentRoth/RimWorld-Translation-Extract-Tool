using System.Text.RegularExpressions;
using System.Xml;

namespace TranslationExtractor;

/// <summary>Reproduit les PatchOperation XML du jeu (hors classes C# personnalisées).</summary>
public sealed class PatchEngine
{
    readonly XmlDocument doc;
    readonly HashSet<string> activeIds, activeNames;
    readonly Report rep;
    ModMeta curMod = null!;
    string curFile = "";
    bool log;

    public PatchEngine(XmlDocument doc, HashSet<string> ids, HashSet<string> names, Report rep)
    {
        this.doc = doc; activeIds = ids; activeNames = names; this.rep = rep;
        doc.NodeInserted += OnInserted; doc.NodeRemoved += OnRemoved; doc.NodeChanged += OnChanged;
    }

    /// <summary>Stops following the document's changes (to call once the patches are done).</summary>
    public void Detach()
    {
        doc.NodeInserted -= OnInserted; doc.NodeRemoved -= OnRemoved; doc.NodeChanged -= OnChanged;
        inserted.Clear(); byDefName = null; defPos = null;
    }

    public void Run(XmlElement op, ModMeta mod, string file, bool logUnsupported)
    {
        curMod = mod; curFile = file; log = logUnsupported;
        try { Apply(op); }
        catch (Exception ex) { rep.Warn($"Patch {mod.Name}/{file}: {ex.Message}"); }
        TagNewDefs();
    }

    // ---------- following the document's changes ----------
    // A def that a patch puts at the root has no __mod yet: it is tagged with the patching mod. The first call looks
    // at every def; then only at the nodes put at the root since (a tagged def never loses its tag).
    bool tagScanned;
    readonly List<XmlElement> inserted = new();

    // Index of the defs by defName, for the XPath "Defs/Type[defName="X"]…": same nodes as SelectNodes, without going
    // through every def at each patch (Combat Extended: 40 000 patches on 27 000 defs). Rebuilt when a def is put at
    // the root or taken out of it, or when a defName changes.
    Dictionary<string, List<XmlElement>>? byDefName;
    Dictionary<XmlElement, int>? defPos;

    bool InDefName(XmlNode? n)
    {
        var root = doc.DocumentElement;
        for (; n != null && n != root; n = n.ParentNode)
            if (n.Name == "defName" && n.ParentNode != null && n.ParentNode.ParentNode == root) return true;
        return false;
    }

    void OnInserted(object? s, XmlNodeChangedEventArgs e)
    {
        if (e.NewParent == doc.DocumentElement)
        {
            byDefName = null;
            if (e.Node is XmlElement el) inserted.Add(el);
        }
        else if (byDefName != null && InDefName(e.Node)) byDefName = null;
    }

    void OnRemoved(object? s, XmlNodeChangedEventArgs e)
    {
        if (byDefName == null) return;
        var p = e.OldParent;
        if (p == doc.DocumentElement
            || (e.Node.Name == "defName" && p != null && p.ParentNode == doc.DocumentElement)
            || InDefName(p)) byDefName = null;
    }

    void OnChanged(object? s, XmlNodeChangedEventArgs e)
    {
        if (byDefName != null && InDefName(e.Node)) byDefName = null;
    }

    void TagNewDefs()
    {
        var root = doc.DocumentElement!;
        IEnumerable<XmlElement> defs = tagScanned ? inserted.Where(e => e.ParentNode == root) : root.ChildNodes.OfType<XmlElement>();
        foreach (var e in defs.ToList())
            if (!e.HasAttribute("__mod"))
            {
                e.SetAttribute("__mod", curMod.PackageId);
                e.SetAttribute("__file", "Patched_" + curFile);
            }
        tagScanned = true;
        inserted.Clear();
    }

    void BuildIndex()
    {
        byDefName = new(StringComparer.Ordinal);
        defPos = new();
        int i = 0;
        foreach (var d in doc.DocumentElement!.ChildNodes.OfType<XmlElement>())
        {
            defPos[d] = i++;
            foreach (var dn in d.ChildNodes.OfType<XmlElement>())
            {
                if (dn.Name != "defName") continue;
                var v = dn.InnerText;
                if (!byDefName.TryGetValue(v, out var l)) byDefName[v] = l = new();
                if (l.Count == 0 || l[^1] != d) l.Add(d);
            }
        }
    }

    // "Defs/ThingDef[defName="A" or defName="B"]/rest" (also "/Defs/…" and "*")
    static readonly Regex DefNameXPath = new(
        @"^\s*/?Defs/(\*|[A-Za-z_][\w.\-]*)\[\s*(defName\s*=\s*(?:""[^""]*""|'[^']*')(?:\s+or\s+defName\s*=\s*(?:""[^""]*""|'[^']*'))*)\s*\](.*)$",
        RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex DefNameValue = new(@"defName\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Compiled);

    /// <summary>Nodes of an XPath on the document: through the defName index when the XPath allows it, else SelectNodes.</summary>
    List<XmlNode> SelectXPath(string xp)
    {
        var list = new List<XmlNode>();
        var m = DefNameXPath.Match(xp);
        var rest = m.Success ? m.Groups[3].Value.TrimEnd() : "";
        // fast path only when the rest stays inside the def found (no union, no going up or sideways)
        if (m.Success && doc.DocumentElement?.Name == "Defs" && (rest.Length == 0 || (rest[0] == '/' && rest[^1] != '/'))
            && !rest.Contains('|') && !rest.Contains("..") && !Regex.IsMatch(rest, @"ancestor|preceding|following|parent::|\$"))
        {
            if (byDefName == null) BuildIndex();
            var type = m.Groups[1].Value;
            var defs = new List<XmlElement>();
            foreach (Match v in DefNameValue.Matches(m.Groups[2].Value))
            {
                var name = v.Groups[1].Success ? v.Groups[1].Value : v.Groups[2].Value;
                if (byDefName!.TryGetValue(name, out var l))
                    foreach (var d in l) if ((type == "*" || d.Name == type) && !defs.Contains(d)) defs.Add(d);
            }
            if (defs.Count > 1) defs.Sort((a, b) => defPos![a].CompareTo(defPos[b]));
            foreach (var d in defs)
            {
                if (rest.Length == 0) { list.Add(d); continue; }
                var r = d.SelectNodes("." + rest);
                if (r != null) foreach (XmlNode n in r) list.Add(n);
            }
            return list;
        }
        var all = doc.SelectNodes(xp);
        if (all != null) foreach (XmlNode n in all) list.Add(n);
        return list;
    }

    /// <summary>Run every branch of the patches that depend on a mod option, not only the default one.</summary>
    public bool Options;
    readonly List<(List<XmlElement> ops, ModMeta mod, string file, bool log, bool options)> deferred = new();

    /// <summary>Operations queued by PostInheritanceOperation.Patch, run once inheritance is resolved.</summary>
    public void RunDeferred()
    {
        var list = deferred.ToList(); deferred.Clear();
        foreach (var d in list)
        {
            curMod = d.mod; curFile = d.file; log = d.log; Options = d.options;
            try { RunAll(d.ops); }
            catch (Exception ex) { rep.Warn($"Patch {d.mod.Name}/{d.file} (après héritage) : {ex.Message}"); }
            TagNewDefs();
        }
    }
    int applyDepth;

    // child elements holding the operations of a custom conditional patch (ModSettingsFramework, TooManyMods, Vehicles, VEF…)
    static readonly string[] Containers = { "operations", "patch", "patches", "match", "apply", "caseTrue" };
    static readonly string[] OptionalBranches = { "nomatch", "caseFalse" };
    static readonly HashSet<string> Vanilla = new() { "PatchOperationSequence", "PatchOperationConditional", "PatchOperationFindMod" };

    public static bool UsesOptions(XmlElement op) =>
        op.SelectNodes("descendant-or-self::*[@Class]")!.OfType<XmlElement>().Any(e => !Vanilla.Contains(Cls(e)) && Containers.Concat(OptionalBranches).Any(n => Nested(e, n).Count > 0));

    /// <summary>Operations of a container child: the child itself when it is an operation, else its children.</summary>
    static List<XmlElement> Nested(XmlElement op, string name)
    {
        var c = op[name];
        if (c == null) return new();
        if (c.HasAttribute("Class")) return new() { c };
        return c.ChildNodes.OfType<XmlElement>().Where(e => e.HasAttribute("Class")).ToList();
    }

    bool RunAll(IEnumerable<XmlElement> ops)
    {
        foreach (var o in ops) if (!Apply(o)) return false;
        return true;
    }

    static bool True(string s) => s.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>XML Extensions PatchOperationSafeAdd: add what is missing, go down into what already exists.</summary>
    void SafeAdd(XmlNode parent, XmlNode add, int depth, int max)
    {
        var found = parent.ChildNodes.Cast<XmlNode>().FirstOrDefault(c => c.Name == add.Name);
        if (found == null || depth >= max) { Tag(parent.AppendChild(doc.ImportNode(add, true)), parent); return; }
        if (add.FirstChild == null || !add.FirstChild.HasChildNodes) return;
        foreach (XmlNode c in add.ChildNodes) SafeAdd(found, c, depth + 1, max);
    }

    /// <summary>
    /// Marks the list elements a patch puts into an existing def (__pmod = patching mod, __pdef = XPath of that def):
    /// with no translation handle, the game finds them only by index, and the index depends on every other mod that adds
    /// to the same list (TextPatches.cs translates them by their English text instead).
    /// </summary>
    void Tag(XmlNode imp, XmlNode at)
    {
        if (imp is not XmlElement ie) return;
        var sel = DefSelector(at, doc);   // null: a new def, not an addition to an existing one
        if (sel == null) return;
        void Mark(XmlElement e)
        {
            if (e.Name == "li")
            {
                if (!e.HasAttribute("__pmod")) { e.SetAttribute("__pmod", curMod.PackageId); e.SetAttribute("__pdef", sel); }
                return;   // elements inside: indexed in a list that came whole with this one
            }
            foreach (var c in e.ChildNodes.OfType<XmlElement>()) Mark(c);
        }
        Mark(ie);
    }

    /// <summary>XPath of the def (child of the root) holding a node: by defName, else by Name (abstract).</summary>
    public static string? DefSelector(XmlNode at, XmlDocument doc)
    {
        XmlNode? d = at;
        while (d != null && d.ParentNode != doc.DocumentElement) d = d.ParentNode;
        if (d is not XmlElement de) return null;
        var dn = de["defName"]?.InnerText.Trim();
        var nm = de.GetAttribute("Name");
        var id = !string.IsNullOrEmpty(dn) ? dn : nm;
        if (string.IsNullOrEmpty(id) || id.Contains('"')) return null;
        return !string.IsNullOrEmpty(dn) ? $"Defs/{de.Name}[defName=\"{dn}\"]" : $"Defs/{de.Name}[@Name=\"{nm}\"]";
    }

    static string Cls(XmlElement op)
    {
        var c = op.GetAttribute("Class");
        var i = c.LastIndexOf('.');
        return i >= 0 ? c[(i + 1)..] : c;
    }

    static string Txt(XmlElement op, string name) => op[name]?.InnerText ?? "";

    bool Apply(XmlElement op)
    {
        var mr = op.GetAttribute("MayRequire");
        if (mr != "" && !GameEnv.IsActive(mr, activeIds, false)) return true;
        var mra = op.GetAttribute("MayRequireAnyOf");
        if (mra != "" && !GameEnv.IsActive(mra, activeIds, true)) return true;

        bool res = Core(op);
        switch (Txt(op, "success").ToLowerInvariant())
        {
            case "always": return true;
            case "never": return false;
            case "invert": return !res;
            default: return res;
        }
    }

    List<XmlNode> Select(XmlElement op)
    {
        var xp = Txt(op, "xpath");
        try { return SelectXPath(xp); }
        catch (Exception ex) { rep.Warn($"XPath invalide '{xp}' ({curMod.Name}/{curFile}): {ex.Message}"); }
        return new List<XmlNode>();
    }

    IEnumerable<XmlNode> ValueNodes(XmlElement op)
    {
        var v = op["value"];
        if (v == null) return Enumerable.Empty<XmlNode>();
        return v.ChildNodes.Cast<XmlNode>().ToList();
    }

    bool Core(XmlElement op)
    {
        var cls = Cls(op);
        switch (cls)
        {
            case "PatchOperationSequence":
            {
                var ops = op["operations"];
                if (ops == null) return true;
                foreach (var o in ops.ChildNodes.OfType<XmlElement>())
                    if (!Apply(o)) return false;
                return true;
            }
            case "PatchOperationConditional":
            {
                var m = Select(op);
                var branch = m.Count > 0 ? op["match"] : op["nomatch"];
                return branch == null || Apply(branch);
            }
            case "PatchOperationFindMod":
            {
                var mods = op["mods"]?.ChildNodes.OfType<XmlElement>().Select(x => x.InnerText.Trim().ToLowerInvariant()) ?? Enumerable.Empty<string>();
                bool found = GameEnv.AssumeAll ? mods.Any(n => !GameEnv.ExcludedName(n)) : mods.Any(activeNames.Contains);
                var branch = found ? op["match"] : op["nomatch"];
                return branch == null || Apply(branch);
            }
            case "PatchOperationTest":
                return Select(op).Count > 0;
            case "PatchOperationSuccess":
                return true;
            case "PatchOperationAdd":
            {
                var nodes = Select(op);
                bool prepend = Txt(op, "order").Equals("Prepend", StringComparison.OrdinalIgnoreCase);
                foreach (var n in nodes)
                    foreach (var v in ValueNodes(op))
                    {
                        var imp = doc.ImportNode(v, true);
                        if (prepend && n.FirstChild != null) n.InsertBefore(imp, n.FirstChild); else n.AppendChild(imp);
                        Tag(imp, n);
                    }
                return nodes.Count > 0;
            }
            case "PatchOperationInsert":
            {
                var nodes = Select(op);
                bool append = Txt(op, "order").Equals("Append", StringComparison.OrdinalIgnoreCase);
                foreach (var n in nodes)
                {
                    var parent = n.ParentNode; if (parent == null) continue;
                    XmlNode anchor = n;
                    foreach (var v in ValueNodes(op))
                    {
                        var imp = doc.ImportNode(v, true);
                        if (append) { parent.InsertAfter(imp, anchor); anchor = imp; }
                        else parent.InsertBefore(imp, n);
                        Tag(imp, parent);
                    }
                }
                return nodes.Count > 0;
            }
            case "PatchOperationRemove":
            {
                var nodes = Select(op);
                foreach (var n in nodes) n.ParentNode?.RemoveChild(n);
                return nodes.Count > 0;
            }
            case "PatchOperationReplace":
            {
                var nodes = Select(op);
                foreach (var n in nodes)
                {
                    var parent = n.ParentNode; if (parent == null) continue;
                    foreach (var v in ValueNodes(op)) { var imp = parent.InsertBefore(doc.ImportNode(v, true), n); Tag(imp, parent); }
                    parent.RemoveChild(n);
                }
                return nodes.Count > 0;
            }
            case "PatchOperationAttributeAdd":
            case "PatchOperationAttributeSet":
            {
                var nodes = Select(op);
                var attr = Txt(op, "attribute"); var val = Txt(op, "value");
                foreach (var n in nodes.OfType<XmlElement>())
                    if (cls == "PatchOperationAttributeSet" || !n.HasAttribute(attr)) n.SetAttribute(attr, val);
                return nodes.Count > 0;
            }
            case "PatchOperationAttributeRemove":
            {
                var nodes = Select(op);
                var attr = Txt(op, "attribute");
                foreach (var n in nodes.OfType<XmlElement>()) n.RemoveAttribute(attr);
                return nodes.Count > 0;
            }
            case "PatchOperationSetName":
            {
                var nodes = Select(op);
                var name = Txt(op, "name");
                foreach (var n in nodes.OfType<XmlElement>().ToList())
                {
                    var ne = doc.CreateElement(name);
                    foreach (XmlAttribute a in n.Attributes) ne.SetAttribute(a.Name, a.Value);
                    while (n.FirstChild != null) ne.AppendChild(n.FirstChild);
                    n.ParentNode!.ReplaceChild(ne, n);
                }
                return nodes.Count > 0;
            }
            case "PatchOperationAddModExtension":
            {
                var nodes = Select(op);
                foreach (var n in nodes)
                {
                    var ext = n["modExtensions"];
                    if (ext == null) { ext = doc.CreateElement("modExtensions"); n.AppendChild(ext); }
                    foreach (var v in ValueNodes(op)) Tag(ext.AppendChild(doc.ImportNode(v, true)), ext);
                }
                return nodes.Count > 0;
            }
            case "FindMod":     // XmlExtensions.FindMod
            {
                var names = op["mods"]?.ChildNodes.OfType<XmlElement>().Select(x => x.InnerText.Trim().ToLowerInvariant()).ToList() ?? new();
                var set = True(Txt(op, "packageId")) ? activeIds : activeNames;
                bool and = Txt(op, "logic").Trim().Equals("and", StringComparison.OrdinalIgnoreCase);
                bool found = GameEnv.AssumeAll ? (and ? names.All(n => !GameEnv.ExcludedName(n)) : names.Any(n => !GameEnv.ExcludedName(n))) : (and ? names.All(set.Contains) : names.Any(set.Contains));
                return RunAll(Nested(op, found ? "caseTrue" : "caseFalse"));
            }
            case "OptionalPatch":   // XmlExtensions.OptionalPatch: branch of the option's default value
            {
                var defaults = op["defaultValues"]?.ChildNodes.OfType<XmlElement>().Select(x => True(x.InnerText)).ToList();
                bool on = defaults == null ? True(Txt(op, "defaultValue"))
                    : Txt(op, "logic").Trim().Equals("or", StringComparison.OrdinalIgnoreCase) ? defaults.Any(x => x) : defaults.All(x => x);
                var res = RunAll(Nested(op, on ? "caseTrue" : "caseFalse"));
                if (Options) RunAll(Nested(op, on ? "caseFalse" : "caseTrue"));
                return res;
            }
            case "UseSetting":   // XmlExtensions.UseSetting: {key} replaced by the setting's default value
            {
                var apply = op["apply"];
                if (apply == null) return true;
                var br = Txt(op, "brackets"); if (br.Length != 2) br = "{}";
                var d = new XmlDocument();
                d.LoadXml(apply.OuterXml.Replace(br[0] + Txt(op, "key") + br[1], System.Security.SecurityElement.Escape(Txt(op, "defaultValue"))));
                return RunAll(d.DocumentElement!.ChildNodes.OfType<XmlElement>().Where(e => e.HasAttribute("Class")).ToList());
            }
            case "Patch" when op.GetAttribute("Class").StartsWith("PostInheritanceOperation."):
            {
                // PostInheritanceOperation: the wrapped operation is queued and run right after XmlInheritance.Resolve
                // (VacBarrier Enabler: every powered door, whatever the parent it inherits its comps from)
                var inner = Nested(op, "operation");
                if (inner.Count > 0) deferred.Add((inner, curMod, curFile, log, Options));
                return true;
            }
            case "ApplyPatch":   // XmlExtensions.ApplyPatch: run a PatchDef template, {parameter} replaced by the argument
            {
                var name = Txt(op, "patchName").Trim();
                var pd = doc.DocumentElement!.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.Name.EndsWith("PatchDef")
                    && (e.GetAttribute("Name") == name || e["defName"]?.InnerText.Trim() == name));
                var apply = pd?["apply"];
                if (apply == null) { if (log) rep.UnsupportedPatches.Add($"{curMod.Name}/{curFile}: ApplyPatch, PatchDef introuvable : {name}"); return true; }
                if (++applyDepth > 20) { applyDepth--; rep.Warn($"Patch {curMod.Name}/{curFile}: ApplyPatch {name} trop imbriqué"); return true; }
                try
                {
                    var pars = pd!["parameters"]?.ChildNodes.OfType<XmlElement>().Select(x => x.InnerText.Trim()).ToList() ?? new();
                    var args = op["arguments"]?.ChildNodes.OfType<XmlElement>().Select(x => x.InnerXml).ToList() ?? new();
                    var br = Txt(pd, "brackets"); if (br.Length != 2) br = "{}";
                    var xml = apply.OuterXml;
                    for (int i = 0; i < pars.Count && i < args.Count; i++) xml = xml.Replace(br[0] + pars[i] + br[1], args[i]);
                    var d = new XmlDocument();
                    d.LoadXml(xml);
                    return RunAll(d.DocumentElement!.ChildNodes.OfType<XmlElement>().Where(e => e.HasAttribute("Class")).ToList());
                }
                finally { applyDepth--; }
            }
            // JPatchOperation.dll (shipped by MSE2, A Dog Said 2): copy nodes from fromxpath, or merge by element name
            case "PatchOperationAddCopy":
            case "PatchOperationAddOrMergeCopy":
            case "PatchOperationAddOrMerge":
            {
                bool prepend = Txt(op, "order").Equals("Prepend", StringComparison.OrdinalIgnoreCase);
                bool merge = cls != "PatchOperationAddCopy";
                List<XmlNode> sources;
                if (cls == "PatchOperationAddOrMerge") sources = ValueNodes(op).ToList();
                else
                {
                    sources = new();
                    var fx = Txt(op, "fromxpath");
                    try { foreach (XmlNode s in SelectXPath(fx)) sources.Add(s.Clone()); }
                    catch (Exception ex) { rep.Warn($"XPath invalide '{fx}' ({curMod.Name}/{curFile}): {ex.Message}"); }
                }
                var targets = Select(op);
                bool any = false;
                foreach (var t in targets)
                    foreach (var v in sources)
                    {
                        any = true;
                        var into = merge ? t.ChildNodes.Cast<XmlNode>().FirstOrDefault(x => x.Name == v.Name) : null;
                        if (into == null)
                        {
                            var imp = doc.ImportNode(v, true);
                            if (prepend && t.FirstChild != null) t.InsertBefore(imp, t.FirstChild); else t.AppendChild(imp);
                            Tag(imp, t);
                            continue;
                        }
                        var kids = v.ChildNodes.Cast<XmlNode>().ToList();
                        if (prepend) { kids.Reverse(); foreach (var k in kids) { var imp = doc.ImportNode(k, true); if (into.FirstChild != null) into.InsertBefore(imp, into.FirstChild); else into.AppendChild(imp); Tag(imp, into); } }
                        else foreach (var k in kids) Tag(into.AppendChild(doc.ImportNode(k, true)), into);
                    }
                return any;
            }
            case "PatchOperationSafeAdd":   // XML Extensions
            {
                var nodes = Select(op);
                int max = int.TryParse(Txt(op, "safetyDepth"), out var sd) && sd >= 0 ? sd : 99999;
                foreach (var n in nodes)
                    foreach (var v in ValueNodes(op).OfType<XmlElement>()) SafeAdd(n, v, 0, max);
                return nodes.Count > 0;
            }
            default:
                // other custom class wrapping operations (mod option, feature toggle): run by default when its default
                // value is true, else only with the options
                // plain wrapper (a single <operation>, nothing else to set): run it like a vanilla sequence
                var wrapped = Nested(op, "operation");
                if (wrapped.Count > 0 && op.ChildNodes.OfType<XmlElement>().All(k => k.Name is "operation" or "debug" or "success")) return RunAll(wrapped);
                var nested = Containers.SelectMany(n => Nested(op, n)).ToList();
                if (nested.Count > 0)
                {
                    bool on = new[] { "default", "defaultValue" }.Any(n => True(Txt(op, n)));
                    if (on || Options) RunAll(nested);
                    if (Options) foreach (var n in OptionalBranches) RunAll(Nested(op, n));
                    return true;
                }
                if (log) rep.UnsupportedPatches.Add($"{curMod.Name}/{curFile}: {op.GetAttribute("Class")}" + (Txt(op, "xpath") is { Length: > 0 } x ? $"  xpath={x}" : ""));
                return true;
        }
    }
}
