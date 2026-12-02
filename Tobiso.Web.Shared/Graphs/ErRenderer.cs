using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static Tobiso.Web.Shared.Graphs.DiagramSupport;

namespace Tobiso.Web.Shared.Graphs;

/// <summary>
/// Renders author-written ER diagram blocks (entity-relationship, databáze) in post content to
/// inline SVG, in crow's-foot notation:
/// <code>
/// [er1]
/// title: Školní databáze
/// entity(id: zak): Žák
/// - id_zaka: INT PK
/// - jmeno: VARCHAR(50)
/// - id_tridy: INT FK
/// entity(id: trida): Třída
/// - id_tridy: INT PK
/// - nazev
/// zak 0..N -- 1 trida (patří do)
/// [/er1]
/// </code>
/// A relationship line is <c>a CARD -- CARD b (label)</c>; the cardinality next to an entity says
/// how many of that entity belong to one of the other. Cardinalities: <c>1</c>, <c>0..1</c>,
/// <c>1..N</c>, <c>0..N</c>, <c>N</c> (also <c>M</c>, <c>*</c>) or the Mermaid-style symbols
/// <c>||</c>, <c>|o</c>, <c>}|</c>, <c>}o</c> (mirrored on the right: <c>o|</c>, <c>|{</c>, <c>o{</c>),
/// so <c>CUSTOMER ||--o{ ORDER : places</c> works too; <c>..</c> instead of <c>--</c> draws a dashed
/// (non-identifying) line. Entities named in a relationship but never
/// declared are created without attributes. Layout is layered (left to right by default,
/// <c>direction: down</c> stacks the layers), like <see cref="FlowchartRenderer"/>, and the block is
/// pulled out as a placeholder before any other text processing.
/// </summary>
public static class ErRenderer
{
    private static readonly Regex BlockRegex = new(
        @"^[ \t]*\[(er(?:\d+|-[\w-]+)?)\][ \t]*\r?\n(.*?)^[ \t]*\[/\1\][ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string IdPattern = @"[\p{L}\p{N}_]+";
    private const string CardPattern = @"[|}{oO0-9NnMm.*]+";

    private static readonly Regex RelRegex = new(
        $@"^(?<from>{IdPattern})(?:\s+(?<lc>{CardPattern}))?\s*(?<sep>--|\.\.)\s*(?:(?<rc>{CardPattern})\s+)?(?<to>{IdPattern})(?:\s*\((?<label>[^)]*)\)|\s*:\s*(?<label2>.*))?\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex NumericCardRegex = new(
        @"^(?:(?<min>\d+)\.\.)?(?<max>\d+|N|M|\*)$", RegexOptions.CultureInvariant);

    private const string PlaceholderPrefix = "TOBISOERPLACEHOLDER";
    private static readonly Regex PlaceholderRegex = new($@"(?:<p>\s*)?{PlaceholderPrefix}(\d+)X(?:\s*</p>)?");

    private static readonly HashSet<string> EntityKeys = ["entity", "entita", "tabulka", "table"];
    private static readonly HashSet<string> KeyMarkers = ["PK", "FK", "UQ", "UK"];

    // FK(trida) or FK(trida.id_tridy): the entity (and attribute) a foreign key points at.
    private static readonly Regex FkRefRegex = new(
        @"^FK\((?<e>[\p{L}\p{N}_]+)(?:\.(?<a>[\p{L}\p{N}_]+))?\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Replaces every ER block in <paramref name="content"/> with a placeholder paragraph and returns
    /// the rendered HTML for each one, in order. Pair with <see cref="RestoreBlocks"/>.
    /// </summary>
    public static string ExtractBlocks(string content, List<string> rendered)
    {
        if (string.IsNullOrEmpty(content) || content.IndexOf("[er", StringComparison.OrdinalIgnoreCase) < 0)
            return content;

        return BlockRegex.Replace(content, m =>
        {
            var index = rendered.Count;
            rendered.Add(Render(m.Groups[2].Value, $"er{index}-{StableHash(m.Value)}"));
            return $"\n\n{PlaceholderPrefix}{index}X\n\n";
        });
    }

    /// <summary>Renders the first ER block in <paramref name="text"/> (admin live preview).</summary>
    public static string RenderPreview(string text)
    {
        var rendered = new List<string>();
        ExtractBlocks(text, rendered);
        return rendered.Count > 0 ? rendered[0] : "";
    }

    public static string RestoreBlocks(string html, List<string> rendered)
    {
        if (rendered.Count == 0) return html;
        return PlaceholderRegex.Replace(html, m =>
        {
            var index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return index < rendered.Count ? rendered[index] : m.Value;
        });
    }

    // ──────────────────────────────────────────────────────────────────────
    // Model + parsing
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>Min: 0, 1 or null (not stated). Many: false = at most one.</summary>
    private sealed record Card(int? Min, bool Many);

    private sealed class Attr
    {
        public string Name = "";
        public string? Type;
        public bool Pk, Fk, Uq;
        public string? RefEntity, RefAttr;      // explicit FK(entita) / FK(entita.atribut)
        public (int Entity, int Attr)? Target;  // the PK this FK points at, once resolved
        public string? PkLink;                  // key of this attribute when some FK points at it
        public string? FkLink;                  // key of the PK this FK points at
        public string Links => string.Join(" ", new[] { PkLink, FkLink }.Where(k => k != null).Distinct());
        public string Keys => string.Join(" ", new[] { Pk ? "PK" : null, Fk ? "FK" : null, Uq ? "UQ" : null }.Where(k => k != null));
    }

    private sealed class Entity
    {
        public string Id = "";
        public string Name = "";
        public string? Color;
        public readonly List<Attr> Attrs = [];
        public double W, H, M, C, Cm, Cc, KeyColW;
        public int Layer;
    }

    private sealed class Rel
    {
        public int From, To;
        public Card? FromCard, ToCard;
        public string? Label;
        public bool Dashed;
        public bool Back;
    }

    private sealed class Diagram
    {
        public string? Title;
        public bool Down;
        public bool ShowTypes = true;
        public readonly List<Entity> Entities = [];
        public readonly List<Rel> Rels = [];
        public readonly List<string> Notes = [];
        public readonly List<string> Warnings = [];
    }

    private static Card? ParseCard(string? token, Diagram d)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var t = token.Trim();

        if (t.All(c => c is '|' or 'o' or 'O' or '{' or '}'))
        {
            var zero = t.Contains('o') || t.Contains('O');
            if (t.Contains('{') || t.Contains('}'))
                return new Card(zero ? 0 : t.Contains('|') ? 1 : null, true);
            return new Card(zero ? 0 : 1, false);
        }

        var m = NumericCardRegex.Match(t.ToUpperInvariant());
        if (m.Success)
        {
            var maxText = m.Groups["max"].Value;
            var many = !(int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out var maxNum) && maxNum <= 1);
            int? min = null;
            if (m.Groups["min"].Success)
                min = int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) == 0 ? 0 : 1;
            else if (!many)
                min = maxNum == 0 ? 0 : 1;
            return new Card(min, many);
        }

        d.Warnings.Add($"Neznámá kardinalita „{t}“ (použij 1, 0..1, 1..N nebo 0..N).");
        return null;
    }

    private static Attr? ParseAttr(string text)
    {
        var tokens = text.Trim().Split((char[])[' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).ToList();
        var attr = new Attr();
        while (tokens.Count > 0)
        {
            var fkRef = FkRefRegex.Match(tokens[^1]);
            if (fkRef.Success)
            {
                attr.Fk = true;
                attr.RefEntity = fkRef.Groups["e"].Value;
                if (fkRef.Groups["a"].Success) attr.RefAttr = fkRef.Groups["a"].Value;
                tokens.RemoveAt(tokens.Count - 1);
                continue;
            }
            if (!KeyMarkers.Contains(tokens[^1].ToUpperInvariant())) break;
            switch (tokens[^1].ToUpperInvariant())
            {
                case "PK": attr.Pk = true; break;
                case "FK": attr.Fk = true; break;
                default: attr.Uq = true; break;
            }
            tokens.RemoveAt(tokens.Count - 1);
        }
        var rest = string.Join(" ", tokens);
        var colon = rest.IndexOf(':');
        attr.Name = (colon < 0 ? rest : rest[..colon]).Trim();
        if (colon >= 0)
        {
            var type = rest[(colon + 1)..].Trim();
            if (type.Length > 0) attr.Type = type;
        }
        return attr.Name.Length == 0 ? null : attr;
    }

    private static Diagram Parse(string body)
    {
        var d = new Diagram();
        var ids = new Dictionary<string, int>();
        var pendingRels = new List<(string From, string To, Card? Fc, Card? Tc, string? Label, bool Dashed)>();
        Entity? current = null;

        int AddEntity(string id, string name, string? color)
        {
            ids[Normalize(id)] = d.Entities.Count;
            d.Entities.Add(new Entity { Id = id, Name = name, Color = color });
            return d.Entities.Count - 1;
        }

        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//")) continue;

            if ((line[0] is '-' or '•') && !line.StartsWith("--"))
            {
                if (current == null)
                {
                    d.Warnings.Add($"Atribut „{line[1..].Trim()}“ nepatří k žádné entitě (napiš ho pod řádek entity).");
                    continue;
                }
                var attr = ParseAttr(line[1..]);
                if (attr != null) current.Attrs.Add(attr);
                continue;
            }

            var rm = RelRegex.Match(line);
            if (rm.Success)
            {
                var label = rm.Groups["label"].Success ? rm.Groups["label"].Value
                    : rm.Groups["label2"].Success ? rm.Groups["label2"].Value : "";
                label = label.Trim().Trim('"').Trim();
                pendingRels.Add((rm.Groups["from"].Value, rm.Groups["to"].Value,
                    ParseCard(rm.Groups["lc"].Value, d), ParseCard(rm.Groups["rc"].Value, d),
                    label.Length > 0 ? label : null, rm.Groups["sep"].Value == ".."));
                continue;
            }

            var lm = LineRegex.Match(line);
            if (!lm.Success)
            {
                if (line.Contains("--"))
                    d.Warnings.Add($"Vztahu „{line}“ nerozumím (tvar: a 1 -- 0..N b (popisek)).");
                continue;
            }
            var key = Normalize(lm.Groups["key"].Value);
            var value = lm.Groups["value"].Value.Trim();
            var args = ParseArgs(lm.Groups["args"].Success ? lm.Groups["args"].Value : null);

            if (key is "title" or "nazev" or "nadpis")
            {
                if (value.Length > 0) d.Title = value;
            }
            else if (key is "note" or "poznamka")
            {
                if (value.Length > 0) d.Notes.Add(value);
            }
            else if (key is "types" or "typy" or "typ")
            {
                d.ShowTypes = Normalize(value) is not ("off" or "ne" or "no" or "false" or "0" or "skryt");
            }
            else if (key is "direction" or "smer")
            {
                d.Down = Normalize(value) is "down" or "dolu" or "svisle" or "vertical" or "tb" or "td";
            }
            else if (EntityKeys.Contains(key))
            {
                if (value.Length == 0)
                {
                    d.Warnings.Add("Entita bez názvu je ignorována.");
                    current = null;
                    continue;
                }
                var id = args.GetValueOrDefault("id") ?? args.GetValueOrDefault("") ?? Regex.Replace(value, @"\s+", "_");
                if (ids.ContainsKey(Normalize(id)))
                {
                    d.Warnings.Add($"Id „{id}“ je použité vícekrát, druhá entita je ignorována.");
                    current = null;
                    continue;
                }

                string? color = null;
                var colorToken = args.GetValueOrDefault("color") ?? args.GetValueOrDefault("barva");
                if (colorToken != null)
                {
                    color = GraphRenderer.ResolveColor(colorToken);
                    if (color == null) d.Warnings.Add($"Neznámá barva „{colorToken}“.");
                }
                current = d.Entities[AddEntity(id, value, color)];
            }
        }

        // Entities only named in a relationship are created bare (Mermaid style: A ||--o{ B).
        foreach (var (from, to, fc, tc, label, dashed) in pendingRels)
        {
            if (!ids.TryGetValue(Normalize(from), out var fi)) fi = AddEntity(from, from.Replace('_', ' '), null);
            if (!ids.TryGetValue(Normalize(to), out var ti)) ti = AddEntity(to, to.Replace('_', ' '), null);
            d.Rels.Add(new Rel { From = fi, To = ti, FromCard = fc, ToCard = tc, Label = label, Dashed = dashed });
        }

        ResolveForeignKeys(d, ids);
        return d;
    }

    /// <summary>
    /// Finds the primary key each foreign key points at, so hovering one lights up the other:
    /// explicit FK(entita.atribut) first, then a PK of the same name in a related entity
    /// (Žák.id_tridy → Třída.id_tridy), then a related entity whose name matches the FK's stem
    /// (Kniha.id_autora → Autor), then the only related entity's single PK.
    /// </summary>
    private static void ResolveForeignKeys(Diagram d, Dictionary<string, int> ids)
    {
        static string Stem(string s)
        {
            var n = Normalize(s);
            if (n.StartsWith("id_")) n = n[3..];
            else if (n.EndsWith("_id")) n = n[..^3];
            else if (n.StartsWith("id") && n.Length > 4) n = n[2..];
            return n.Trim('_');
        }
        static bool StemMatches(string stem, string entityName)
        {
            var name = Normalize(entityName).Replace(' ', '_');
            var len = Math.Min(stem.Length, name.Length);
            return len >= 3 && string.CompareOrdinal(stem, 0, name, 0, Math.Max(len - 1, 3)) == 0;
        }
        static int? SinglePk(Entity e)
        {
            var pks = e.Attrs.Select((a, i) => (a, i)).Where(x => x.a.Pk).ToList();
            return pks.Count == 1 ? pks[0].i : null;
        }

        for (var ei = 0; ei < d.Entities.Count; ei++)
        {
            var e = d.Entities[ei];
            var related = d.Rels
                .Where(r => r.From == ei || r.To == ei)
                .Select(r => r.From == ei ? r.To : r.From)
                .Distinct()
                .ToList();

            for (var ai = 0; ai < e.Attrs.Count; ai++)
            {
                var a = e.Attrs[ai];
                if (!a.Fk) continue;
                var self = (ei, ai);
                (int, int)? target = null;

                if (a.RefEntity != null)
                {
                    if (!ids.TryGetValue(Normalize(a.RefEntity), out var te))
                    {
                        d.Warnings.Add($"Cizí klíč „{a.Name}“ odkazuje na neznámou entitu „{a.RefEntity}“.");
                        continue;
                    }
                    var attrs = d.Entities[te].Attrs;
                    var ta = a.RefAttr != null
                        ? attrs.FindIndex(x => Normalize(x.Name) == Normalize(a.RefAttr))
                        : attrs.FindIndex(x => x.Pk && Normalize(x.Name) == Normalize(a.Name)) is var same and >= 0
                            ? same
                            : SinglePk(d.Entities[te]) ?? -1;
                    if (ta < 0)
                    {
                        d.Warnings.Add($"Cizí klíč „{a.Name}“: v entitě „{d.Entities[te].Name}“ nelze najít odkazovaný atribut.");
                        continue;
                    }
                    target = (te, ta);
                }
                else
                {
                    foreach (var te in related)
                    {
                        var ta = d.Entities[te].Attrs.FindIndex(x => x.Pk && Normalize(x.Name) == Normalize(a.Name));
                        if (ta >= 0 && (te, ta) != self) { target = (te, ta); break; }
                    }
                    if (target == null)
                    {
                        var stem = Stem(a.Name);
                        foreach (var te in related)
                            if (StemMatches(stem, d.Entities[te].Name) && SinglePk(d.Entities[te]) is { } pk && (te, pk) != self)
                            {
                                target = (te, pk);
                                break;
                            }
                    }
                    // Last resort only without a self-relationship, where the FK may well point back home.
                    if (target == null && !related.Contains(ei) && related.Count == 1)
                    {
                        var te = related[0];
                        if (SinglePk(d.Entities[te]) is { } pk) target = (te, pk);
                    }
                }
                a.Target = target;
            }
        }

        // One link key per referenced PK, shared with every FK pointing at it.
        var next = 0;
        foreach (var e in d.Entities)
            foreach (var a in e.Attrs)
                if (a.Target is var (te, ta))
                    a.FkLink = d.Entities[te].Attrs[ta].PkLink ??= $"k{next++}";
    }

    // ──────────────────────────────────────────────────────────────────────
    // Layout
    // ──────────────────────────────────────────────────────────────────────

    private const double CharW = 7.4, NameCharW = 8.4, TypeCharW = 6.7, KeyCharW = 7.2;
    private const double HeaderH = 34, RowH = 22, PadX = 12, BodyPad = 5;
    private const double InkPad = 16;
    private const double EndClear = 34; // room for the crow's-foot marks at each end of a line

    private static void Measure(Entity e, bool down)
    {
        var keyLen = e.Attrs.Select(a => a.Keys.Length).DefaultIfEmpty(0).Max();
        e.KeyColW = keyLen > 0 ? keyLen * KeyCharW + 8 : 0;
        var rowW = e.Attrs.Select(a =>
                PadX * 2 + e.KeyColW + a.Name.Length * CharW + (a.Type != null ? 18 + a.Type.Length * TypeCharW : 0))
            .DefaultIfEmpty(0).Max();
        e.W = Math.Max(Math.Max(e.Name.Length * NameCharW + PadX * 2 + 8, rowW), 120);
        e.H = e.Attrs.Count > 0 ? HeaderH + e.Attrs.Count * RowH + BodyPad * 2 : 40;
        e.M = down ? e.H : e.W;
        e.C = down ? e.W : e.H;
    }

    private static double LabelW(string label) => label.Length * 6.8 + 12;

    private sealed class Layout
    {
        public List<List<int>> Layers = [];
        public double[] LayerStart = [];
        public double[] LayerEnd = [];
    }

    private static Layout DoLayout(Diagram d)
    {
        var n = d.Entities.Count;
        foreach (var e in d.Entities) Measure(e, d.Down);

        var outs = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        var ins = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        for (var ri = 0; ri < d.Rels.Count; ri++)
        {
            if (d.Rels[ri].From == d.Rels[ri].To) { d.Rels[ri].Back = true; continue; }
            outs[d.Rels[ri].From].Add(ri);
            ins[d.Rels[ri].To].Add(ri);
        }

        // Relationships that would close a cycle are left out of the layering.
        var state = new int[n];
        void Dfs(int u)
        {
            state[u] = 1;
            foreach (var ri in outs[u])
            {
                var r = d.Rels[ri];
                if (state[r.To] == 1) r.Back = true;
                else if (state[r.To] == 0) Dfs(r.To);
            }
            state[u] = 2;
        }
        for (var i = 0; i < n; i++) if (ins[i].Count == 0 && state[i] == 0) Dfs(i);
        for (var i = 0; i < n; i++) if (state[i] == 0) Dfs(i);

        for (var pass = 0; pass <= n; pass++)
        {
            var changed = false;
            foreach (var r in d.Rels.Where(r => !r.Back))
                if (d.Entities[r.To].Layer < d.Entities[r.From].Layer + 1)
                {
                    d.Entities[r.To].Layer = d.Entities[r.From].Layer + 1;
                    changed = true;
                }
            if (!changed) break;
        }

        // Pull sources forward next to what they connect to (a root feeding only layer 3 sits in 2).
        for (var i = 0; i < n; i++)
        {
            if (ins[i].Any(ri => !d.Rels[ri].Back)) continue;
            var targets = outs[i].Where(ri => !d.Rels[ri].Back).Select(ri => d.Entities[d.Rels[ri].To].Layer).ToList();
            if (targets.Count > 0) d.Entities[i].Layer = targets.Min() - 1;
        }

        var layerCount = d.Entities.Max(x => x.Layer) + 1;
        var layout = new Layout();
        for (var l = 0; l < layerCount; l++) layout.Layers.Add([]);
        for (var i = 0; i < n; i++) layout.Layers[d.Entities[i].Layer].Add(i);

        List<int> Neighbours(int node, bool parents) =>
            (parents ? ins[node] : outs[node])
            .Select(ri => d.Rels[ri])
            .Where(r => !r.Back)
            .Select(r => parents ? r.From : r.To)
            .ToList();

        var pos = new double[n];
        void Reindex()
        {
            foreach (var layer in layout.Layers)
                for (var k = 0; k < layer.Count; k++) pos[layer[k]] = k;
        }
        Reindex();
        for (var sweep = 0; sweep < 4; sweep++)
        {
            var fwd = sweep % 2 == 0;
            for (var step = 1; step < layerCount; step++)
            {
                var l = fwd ? step : layerCount - 1 - step;
                var key = layout.Layers[l].ToDictionary(i => i, i =>
                {
                    var nb = Neighbours(i, fwd);
                    return nb.Count == 0 ? pos[i] : nb.Average(j => pos[j]);
                });
                layout.Layers[l] = layout.Layers[l].OrderBy(i => key[i]).ToList();
                Reindex();
            }
        }

        var crossGap = d.Down ? 48.0 : 40.0;
        foreach (var layer in layout.Layers)
        {
            var total = layer.Sum(i => d.Entities[i].C) + crossGap * (layer.Count - 1);
            var cursor = -total / 2;
            foreach (var i in layer)
            {
                d.Entities[i].Cc = cursor + d.Entities[i].C / 2;
                cursor += d.Entities[i].C + crossGap;
            }
        }

        void Relax(int l, bool useParents)
        {
            var list = layout.Layers[l];
            var desired = new double[list.Count];
            for (var k = 0; k < list.Count; k++)
            {
                var nb = Neighbours(list[k], useParents);
                desired[k] = nb.Count > 0 ? nb.Average(j => d.Entities[j].Cc) : d.Entities[list[k]].Cc;
            }
            var actual = new double[list.Count];
            var prevEnd = double.NegativeInfinity;
            for (var k = 0; k < list.Count; k++)
            {
                var node = d.Entities[list[k]];
                actual[k] = Math.Max(desired[k], prevEnd + crossGap + node.C / 2);
                prevEnd = actual[k] + node.C / 2;
            }
            var shift = Enumerable.Range(0, list.Count).Average(k => desired[k] - actual[k]);
            for (var k = 0; k < list.Count; k++) d.Entities[list[k]].Cc = actual[k] + shift;
        }

        for (var iter = 0; iter < 3; iter++)
        {
            for (var l = 1; l < layerCount; l++) Relax(l, true);
            for (var l = layerCount - 2; l >= 0; l--) Relax(l, false);
        }
        for (var l = 1; l < layerCount; l++) Relax(l, true);

        // The gap between two layers fits the marks at both ends plus the widest label crossing it.
        layout.LayerStart = new double[layerCount];
        layout.LayerEnd = new double[layerCount];
        var m = 0.0;
        for (var l = 0; l < layerCount; l++)
        {
            var size = layout.Layers[l].Max(i => d.Entities[i].M);
            layout.LayerStart[l] = m;
            layout.LayerEnd[l] = m + size;
            foreach (var i in layout.Layers[l]) d.Entities[i].Cm = m + size / 2;

            var crossing = d.Rels.Where(r => !r.Back && r.Label != null
                && Math.Min(d.Entities[r.From].Layer, d.Entities[r.To].Layer) == l).ToList();
            var gap = d.Down ? 96.0 : 130.0;
            if (!d.Down && crossing.Count > 0) gap = Math.Max(gap, crossing.Max(r => LabelW(r.Label!)) + EndClear * 2 + 8);
            m += size + gap;
        }
        return layout;
    }

    // ──────────────────────────────────────────────────────────────────────
    // Rendering
    // ──────────────────────────────────────────────────────────────────────

    // Sides of an entity box in layout space.
    private enum Side { MainStart, MainEnd, CrossNeg, CrossPos }

    private sealed class Port
    {
        public int Rel;
        public bool AtFrom;
        public double Key;
        public double Offset; // along the side, from its centre
    }

    private static string Render(string body, string id)
    {
        var d = Parse(body);
        if (d.Entities.Count == 0)
        {
            var reason = d.Warnings.Count > 0
                ? Enc(string.Join(" ", d.Warnings))
                : "Chybí entity (<code>entity(id: zak): Žák</code>).";
            return $"<div class=\"post-graph-error\">ER diagram se nepodařilo vykreslit – {reason}</div>";
        }

        var layout = DoLayout(d);
        (double X, double Y) P(double main, double cross) => d.Down ? (cross, main) : (main, cross);

        var crossMax = d.Entities.Max(x => x.Cc + x.C / 2);
        var crossMin = d.Entities.Min(x => x.Cc - x.C / 2);

        // 1) Decide how each relationship runs and which sides of its two entities it touches.
        var adjacent = new bool[d.Rels.Count];
        var channelSide = new int[d.Rels.Count];
        var ports = new Dictionary<(int Entity, Side Side), List<Port>>();
        void AddPort(int entity, Side side, Port p)
        {
            if (!ports.TryGetValue((entity, side), out var list)) ports[(entity, side)] = list = [];
            list.Add(p);
        }

        for (var ri = 0; ri < d.Rels.Count; ri++)
        {
            var r = d.Rels[ri];
            var u = d.Entities[r.From];
            var v = d.Entities[r.To];
            if (r.From != r.To && Math.Abs(u.Layer - v.Layer) == 1)
            {
                adjacent[ri] = true;
                var fromFirst = u.Layer < v.Layer;
                AddPort(r.From, fromFirst ? Side.MainEnd : Side.MainStart, new Port { Rel = ri, AtFrom = true, Key = v.Cc });
                AddPort(r.To, fromFirst ? Side.MainStart : Side.MainEnd, new Port { Rel = ri, AtFrom = false, Key = u.Cc });
                continue;
            }

            // Same layer, skipping layers or self-relationship: around the outside of the diagram,
            // on the side where both entities are outermost in their layers.
            bool Outermost(Entity x, int sd) => !layout.Layers[x.Layer].Any(j =>
                d.Entities[j] != x && (sd > 0 ? d.Entities[j].Cc > x.Cc + 1 : d.Entities[j].Cc < x.Cc - 1));
            int Score(int sd) => (Outermost(u, sd) ? 2 : 0) + (Outermost(v, sd) ? 1 : 0);
            var side = Score(-1) > Score(1) ? -1 : 1;
            channelSide[ri] = side;
            var s = side > 0 ? Side.CrossPos : Side.CrossNeg;
            if (r.From == r.To)
            {
                AddPort(r.From, s, new Port { Rel = ri, AtFrom = true, Key = u.Cm - 0.5 });
                AddPort(r.To, s, new Port { Rel = ri, AtFrom = false, Key = u.Cm + 0.5 });
            }
            else
            {
                AddPort(r.From, s, new Port { Rel = ri, AtFrom = true, Key = v.Cm });
                AddPort(r.To, s, new Port { Rel = ri, AtFrom = false, Key = u.Cm });
            }
        }

        // 2) Spread the lines sharing one side, ordered by where their other end is.
        foreach (var ((entity, side), list) in ports)
        {
            var e = d.Entities[entity];
            var length = side is Side.MainStart or Side.MainEnd ? e.C : e.M;
            var sorted = list.OrderBy(p => p.Key).ToList();
            var spacing = sorted.Count > 1 ? Math.Min(28, (length - 20) / (sorted.Count - 1)) : 0;
            // A self-relationship alone on its side gets a wider loop, room for marks at both ends.
            if (sorted.Count == 2 && sorted[0].Rel == sorted[1].Rel) spacing = Math.Min(length - 24, 72);
            for (var k = 0; k < sorted.Count; k++)
                sorted[k].Offset = (k - (sorted.Count - 1) / 2.0) * spacing;
        }
        var portOf = ports.Values.SelectMany(l => l).ToDictionary(p => (p.Rel, p.AtFrom));

        // 3) Route: adjacent layers as orthogonal polylines through the gap, the rest via a channel.
        var gapUse = new Dictionary<int, List<int>>();
        for (var ri = 0; ri < d.Rels.Count; ri++)
        {
            if (!adjacent[ri]) continue;
            var r = d.Rels[ri];
            var a = d.Entities[r.From].Layer < d.Entities[r.To].Layer ? r.From : r.To;
            var b = a == r.From ? r.To : r.From;
            var ca = d.Entities[a].Cc + portOf[(ri, a == r.From)].Offset;
            var cb = d.Entities[b].Cc + portOf[(ri, b == r.From)].Offset;
            if (Math.Abs(ca - cb) < 2) continue; // straight
            var l = d.Entities[a].Layer;
            if (!gapUse.TryGetValue(l, out var list)) gapUse[l] = list = [];
            list.Add(ri);
        }
        var midOf = new Dictionary<int, double>();
        foreach (var (l, list) in gapUse)
        {
            var lo = layout.LayerEnd[l] + EndClear;
            var hi = layout.LayerStart[l + 1] - EndClear;
            for (var k = 0; k < list.Count; k++)
                midOf[list[k]] = list.Count == 1 ? (lo + hi) / 2 : lo + (hi - lo) * k / (list.Count - 1);
        }

        var channelUse = new Dictionary<int, int> { [1] = 0, [-1] = 0 };
        var routes = new List<List<(double X, double Y)>>();
        for (var ri = 0; ri < d.Rels.Count; ri++)
        {
            var r = d.Rels[ri];
            var u = d.Entities[r.From];
            var v = d.Entities[r.To];
            var pu = portOf[(ri, true)].Offset;
            var pv = portOf[(ri, false)].Offset;
            var pts = new List<(double X, double Y)>();

            if (adjacent[ri])
            {
                var dirU = u.Layer < v.Layer ? 1 : -1;
                var uEdge = u.Cm + dirU * u.M / 2;
                var vEdge = v.Cm - dirU * v.M / 2;
                var cu = u.Cc + pu;
                var cv = v.Cc + pv;
                pts.Add(P(uEdge, cu));
                if (midOf.TryGetValue(ri, out var mid))
                {
                    pts.Add(P(mid, cu));
                    pts.Add(P(mid, cv));
                }
                pts.Add(P(vEdge, cv));
            }
            else
            {
                var side = channelSide[ri];
                var ch = side > 0
                    ? crossMax + 40 + 16 * channelUse[1]++
                    : crossMin - 40 - 16 * channelUse[-1]++;
                pts.Add(P(u.Cm + pu, u.Cc + side * u.C / 2));
                pts.Add(P(u.Cm + pu, ch));
                pts.Add(P(v.Cm + pv, ch));
                pts.Add(P(v.Cm + pv, v.Cc + side * v.C / 2));
            }
            routes.Add(Dedupe(pts));
        }

        // Screen boxes.
        var boxes = d.Entities.Select(e =>
        {
            var (cx, cy) = P(e.Cm, e.Cc);
            return (X: cx - e.W / 2, Y: cy - e.H / 2);
        }).ToList();

        var minX = boxes.Select((b, i) => b.X).Min();
        var maxX = boxes.Select((b, i) => b.X + d.Entities[i].W).Max();
        var minY = boxes.Select((b, i) => b.Y).Min();
        var maxY = boxes.Select((b, i) => b.Y + d.Entities[i].H).Max();
        foreach (var p in routes.SelectMany(r => r))
        {
            minX = Math.Min(minX, p.X - 12); maxX = Math.Max(maxX, p.X + 12);
            minY = Math.Min(minY, p.Y - 12); maxY = Math.Max(maxY, p.Y + 12);
        }

        // Relationship lines, end marks and labels.
        var edgeSvg = new StringBuilder();
        var labelSvg = new StringBuilder();
        for (var ri = 0; ri < d.Rels.Count; ri++)
        {
            var r = d.Rels[ri];
            var pts = routes[ri];
            if (pts.Count < 2) continue;
            var relLinks = RelLinks(d, r);
            edgeSvg.Append(relLinks.Length > 0 ? $"<g class=\"er-rel\" data-er-link=\"{relLinks}\">" : "<g class=\"er-rel\">");
            edgeSvg.Append($"<path class=\"{(r.Dashed ? "er-edge er-edge--dashed" : "er-edge")}\" d=\"{PathD(pts)}\"/>");
            AppendMark(edgeSvg, pts[0], pts[1], r.FromCard);
            AppendMark(edgeSvg, pts[^1], pts[^2], r.ToCard);
            edgeSvg.Append("</g>");

            var type = d.ShowTypes ? RelType(r) : null;
            if (r.Label != null || type != null)
            {
                // On the longest segment, so the chip stays clear of the end marks.
                var seg = Enumerable.Range(0, pts.Count - 1).MaxBy(k => Dist(pts[k], pts[k + 1]) + (k == (pts.Count - 1) / 2 ? 0.5 : 0));
                var a = pts[seg];
                var b = pts[seg + 1];
                // A segment touching an entity keeps its first 30px free for the crow's-foot marks.
                var segLen = Dist(a, b);
                var trim = Math.Min(30, segLen / 3);
                if (seg == 0) a = (a.X + (b.X - a.X) / segLen * trim, a.Y + (b.Y - a.Y) / segLen * trim);
                if (seg + 1 == pts.Count - 1) b = (b.X + (a.X - b.X) / segLen * trim, b.Y + (a.Y - b.Y) / segLen * trim);
                var lx = (a.X + b.X) / 2;
                var ly = (a.Y + b.Y) / 2;
                var horizontal = Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y);

                labelSvg.Append(relLinks.Length > 0 ? $"<g class=\"er-rel-label\" data-er-link=\"{relLinks}\">" : "<g class=\"er-rel-label\">");
                var w = 0.0;
                if (r.Label != null)
                {
                    w = LabelW(r.Label);
                    labelSvg.Append($"<rect class=\"er-label-bg\" x=\"{F(lx - w / 2)}\" y=\"{F(ly - 10)}\" width=\"{F(w)}\" height=\"20\" rx=\"5\"/>");
                    labelSvg.Append($"<text class=\"er-edge-label\" x=\"{F(lx)}\" y=\"{F(ly + 4.5)}\" text-anchor=\"middle\" font-size=\"13\" font-weight=\"600\">{Enc(r.Label)}</text>");
                    minX = Math.Min(minX, lx - w / 2); maxX = Math.Max(maxX, lx + w / 2);
                }
                if (type != null)
                {
                    // Above a horizontal line (and above its label); beside a vertical one.
                    var tw = type.Length * 7.2 + 14;
                    var (tx, tyc) = horizontal
                        ? (lx, ly - (r.Label != null ? 10 + 3 : 3) - 9)
                        : (lx + (r.Label != null ? w / 2 : 0) + 6 + tw / 2, ly);
                    labelSvg.Append($"<rect class=\"er-type-bg\" x=\"{F(tx - tw / 2)}\" y=\"{F(tyc - 9)}\" width=\"{F(tw)}\" height=\"18\" rx=\"9\"/>");
                    labelSvg.Append($"<text class=\"er-type\" x=\"{F(tx)}\" y=\"{F(tyc + 4)}\" text-anchor=\"middle\" font-size=\"12\" font-weight=\"700\">{type}</text>");
                    minX = Math.Min(minX, tx - tw / 2); maxX = Math.Max(maxX, tx + tw / 2);
                    minY = Math.Min(minY, tyc - 9); maxY = Math.Max(maxY, tyc + 9);
                }
                labelSvg.Append("</g>");
            }
        }

        var nodeSvg = new StringBuilder();
        for (var i = 0; i < d.Entities.Count; i++)
        {
            var e = d.Entities[i];
            var (x, y) = boxes[i];
            var headStyle = e.Color != null ? $" style=\"fill:{Enc(e.Color)};fill-opacity:.22\"" : "";
            var borderStyle = e.Color != null ? $" style=\"stroke:{Enc(e.Color)}\"" : "";
            const double r = 8;

            nodeSvg.Append("<g class=\"er-entity\">");
            nodeSvg.Append($"<rect class=\"er-entity-body\" x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(e.W)}\" height=\"{F(e.H)}\" rx=\"{F(r)}\"/>");
            if (e.Attrs.Count > 0)
            {
                nodeSvg.Append($"<path class=\"er-entity-head\"{headStyle} d=\"M{F(x)},{F(y + HeaderH)} V{F(y + r)} Q{F(x)},{F(y)} {F(x + r)},{F(y)} H{F(x + e.W - r)} Q{F(x + e.W)},{F(y)} {F(x + e.W)},{F(y + r)} V{F(y + HeaderH)} Z\"/>");
                nodeSvg.Append($"<line class=\"er-entity-sep\"{borderStyle} x1=\"{F(x)}\" y1=\"{F(y + HeaderH)}\" x2=\"{F(x + e.W)}\" y2=\"{F(y + HeaderH)}\"/>");
            }
            else
            {
                nodeSvg.Append($"<rect class=\"er-entity-head\"{headStyle} x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(e.W)}\" height=\"{F(e.H)}\" rx=\"{F(r)}\"/>");
            }
            nodeSvg.Append($"<rect class=\"er-entity-border\"{borderStyle} x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(e.W)}\" height=\"{F(e.H)}\" rx=\"{F(r)}\"/>");

            var headH = e.Attrs.Count > 0 ? HeaderH : e.H;
            nodeSvg.Append($"<text class=\"er-entity-name\" x=\"{F(x + e.W / 2)}\" y=\"{F(y + headH / 2 + 5.5)}\" text-anchor=\"middle\" font-size=\"15\" font-weight=\"700\">{Enc(e.Name)}</text>");

            for (var k = 0; k < e.Attrs.Count; k++)
            {
                var a = e.Attrs[k];
                var rowY = y + HeaderH + BodyPad + k * RowH;
                var ty = rowY + RowH / 2 + 4.5;
                var links = a.Links;
                if (links.Length > 0)
                {
                    nodeSvg.Append($"<g class=\"er-row er-row--link\" data-er-link=\"{links}\" tabindex=\"0\">");
                    nodeSvg.Append($"<title>{Enc(LinkTitle(d, e, a))}</title>");
                    nodeSvg.Append($"<rect class=\"er-row-bg\" x=\"{F(x + 3)}\" y=\"{F(rowY)}\" width=\"{F(e.W - 6)}\" height=\"{F(RowH)}\" rx=\"4\" fill=\"transparent\"/>");
                }
                if (a.Keys.Length > 0)
                    nodeSvg.Append($"<text class=\"er-key\" x=\"{F(x + PadX)}\" y=\"{F(ty)}\" font-size=\"11\" font-weight=\"700\">{a.Keys}</text>");
                var cls = a.Pk ? "er-attr er-attr--pk" : "er-attr";
                var deco = a.Pk ? " text-decoration=\"underline\" font-weight=\"600\"" : "";
                nodeSvg.Append($"<text class=\"{cls}\" x=\"{F(x + PadX + e.KeyColW)}\" y=\"{F(ty)}\" font-size=\"13.5\"{deco}>{Enc(a.Name)}</text>");
                if (a.Type != null)
                    nodeSvg.Append($"<text class=\"er-attr-type\" x=\"{F(x + e.W - PadX)}\" y=\"{F(ty)}\" text-anchor=\"end\" font-size=\"12\">{Enc(a.Type)}</text>");
                if (links.Length > 0) nodeSvg.Append("</g>");
            }
            nodeSvg.Append("</g>");
        }

        minX -= InkPad; maxX += InkPad; minY -= InkPad; maxY += InkPad;
        var width = maxX - minX;
        var height = maxY - minY;

        var aria = d.Title ?? "ER diagram";
        var svg = new StringBuilder();
        svg.Append($"<svg class=\"er-svg\" data-er=\"{id}\" viewBox=\"{F(minX)} {F(minY)} {F(width)} {F(height)}\" style=\"max-width:{F(width)}px\" role=\"img\" aria-label=\"{Enc(aria)}\" xmlns=\"http://www.w3.org/2000/svg\">");
        svg.Append(edgeSvg).Append(nodeSvg).Append(labelSvg).Append("</svg>");

        var html = new StringBuilder();
        html.Append("<figure class=\"post-er\">");
        if (d.Title != null)
            html.Append($"<div class=\"post-graph-title\">{Enc(d.Title)}</div>");
        html.Append(svg);
        foreach (var warning in d.Warnings)
            html.Append($"<div class=\"post-graph-warning\">{Enc(warning)}</div>");
        var hasLinks = d.Entities.Any(e => e.Attrs.Any(a => a.FkLink != null));
        if (d.Notes.Count > 0 || hasLinks)
        {
            html.Append("<figcaption>");
            foreach (var note in d.Notes)
                html.Append($"<span class=\"post-graph-note\">{Enc(note)}</span>");
            if (hasLinks)
                html.Append("<span class=\"er-hint\">Najeď na klíč (nebo na něj klepni) a zvýrazní se, kam odkazuje.</span>");
            html.Append("</figcaption>");
        }
        html.Append("</figure>");
        return html.ToString();
    }

    // Relationship type from the maxima at both ends: 1:1, 1:N (N:1 reads the same) or N:M.
    private static string? RelType(Rel r) =>
        r.FromCard == null || r.ToCard == null ? null
        : (r.FromCard.Many, r.ToCard.Many) switch
        {
            (false, false) => "1:1",
            (true, true) => "N:M",
            _ => "1:N",
        };

    // Link keys of the FK → PK pairs a relationship line carries (either direction).
    private static string RelLinks(Diagram d, Rel r)
    {
        var keys = new List<string>();
        foreach (var (owner, other) in new[] { (r.From, r.To), (r.To, r.From) })
            foreach (var a in d.Entities[owner].Attrs)
                if (a.Target is var (te, _) && te == other && a.FkLink != null)
                    keys.Add(a.FkLink);
        return string.Join(" ", keys.Distinct());
    }

    private static string LinkTitle(Diagram d, Entity owner, Attr a)
    {
        var parts = new List<string>();
        if (a.Target is var (te, ta))
            parts.Add($"Cizí klíč → {d.Entities[te].Name}.{d.Entities[te].Attrs[ta].Name}");
        if (a.PkLink != null)
        {
            var refs = d.Entities.SelectMany(e => e.Attrs
                    .Where(x => x.FkLink == a.PkLink && x != a)
                    .Select(x => $"{e.Name}.{x.Name}"))
                .ToList();
            if (refs.Count > 0) parts.Add($"Primární klíč, odkazuje na něj: {string.Join(", ", refs)}");
        }
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Crow's-foot marks where a line meets an entity: the maximum next to the box (a bar for
    /// "one", a fork for "many"), the minimum further out (a bar for "one", a circle for "zero").
    /// </summary>
    private static void AppendMark(StringBuilder sb, (double X, double Y) end, (double X, double Y) prev, Card? card)
    {
        if (card == null) return;
        var len = Dist(end, prev);
        if (len < 0.01) return;
        var ux = (prev.X - end.X) / len;
        var uy = (prev.Y - end.Y) / len;
        (double X, double Y) Pt(double along, double side) => (end.X + ux * along - uy * side, end.Y + uy * along + ux * side);
        void Line((double X, double Y) a, (double X, double Y) b) =>
            sb.Append($"<line class=\"er-mark\" x1=\"{F(a.X)}\" y1=\"{F(a.Y)}\" x2=\"{F(b.X)}\" y2=\"{F(b.Y)}\"/>");

        if (card.Many)
        {
            Line(Pt(14, 0), Pt(0, -8));
            Line(Pt(14, 0), Pt(0, 8));
        }
        else
        {
            Line(Pt(9, -7), Pt(9, 7));
        }

        if (card.Min == 1)
        {
            var at = card.Many ? 20 : 16;
            Line(Pt(at, -7), Pt(at, 7));
        }
        else if (card.Min == 0)
        {
            var c = Pt(card.Many ? 24 : 21, 0);
            sb.Append($"<circle class=\"er-mark-circle\" cx=\"{F(c.X)}\" cy=\"{F(c.Y)}\" r=\"4.5\"/>");
        }
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static List<(double X, double Y)> Dedupe(List<(double X, double Y)> pts)
    {
        var result = new List<(double X, double Y)>();
        foreach (var p in pts)
            if (result.Count == 0 || Dist(result[^1], p) > 0.01) result.Add(p);
        return result;
    }

    // Polyline with small rounded corners.
    private static string PathD(List<(double X, double Y)> p, double radius = 8)
    {
        var sb = new StringBuilder($"M{F(p[0].X)},{F(p[0].Y)}");
        for (var i = 1; i < p.Count - 1; i++)
        {
            var a = p[i - 1];
            var b = p[i];
            var c = p[i + 1];
            var l1 = Dist(a, b);
            var l2 = Dist(b, c);
            var r = Math.Min(radius, Math.Min(l1, l2) / 2);
            if (r < 0.5)
            {
                sb.Append($" L{F(b.X)},{F(b.Y)}");
                continue;
            }
            var p1 = (X: b.X + (a.X - b.X) / l1 * r, Y: b.Y + (a.Y - b.Y) / l1 * r);
            var p2 = (X: b.X + (c.X - b.X) / l2 * r, Y: b.Y + (c.Y - b.Y) / l2 * r);
            sb.Append($" L{F(p1.X)},{F(p1.Y)} Q{F(b.X)},{F(b.Y)} {F(p2.X)},{F(p2.Y)}");
        }
        if (p.Count > 1) sb.Append($" L{F(p[^1].X)},{F(p[^1].Y)}");
        return sb.ToString();
    }
}
