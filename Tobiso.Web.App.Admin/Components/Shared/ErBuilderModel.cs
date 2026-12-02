using System.Text;
using System.Text.RegularExpressions;

namespace Tobiso.Web.App.Admin.Components.Shared;

// Form state of the ER diagram builder (ErBuilder.razor) and its conversion to the
// [erN] ... [/erN] text block that Tobiso.Web.Shared.Graphs.ErRenderer draws.

public sealed class ErAttrModel
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Pk { get; set; }
    public bool Fk { get; set; }
}

public sealed class ErEntityModel
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public List<ErAttrModel> Attrs { get; set; } = [];
}

public sealed class ErRelModel
{
    public string From { get; set; } = "";
    public string FromCard { get; set; } = "1";
    public string To { get; set; } = "";
    public string ToCard { get; set; } = "0..N";
    public string Label { get; set; } = "";
    public bool Dashed { get; set; }
}

public sealed class ErBuilderModel
{
    public static readonly (string Value, string Label)[] Cards =
    [
        ("1", "právě 1"), ("0..1", "0 nebo 1"), ("1..N", "1 a více"), ("0..N", "0 a více"),
    ];

    public string BlockName { get; set; } = "er1";
    public string Title { get; set; } = "";
    public bool Down { get; set; }
    public List<ErEntityModel> Entities { get; set; } = [];
    public List<ErRelModel> Rels { get; set; } = [];
    public List<GraphNoteRow> Notes { get; set; } = [];

    /// <summary>Next unused short id: a, b, c … z, then e27, e28 …</summary>
    public string NewId()
    {
        for (var c = 'a'; c <= 'z'; c++)
            if (Entities.All(n => n.Id != c.ToString())) return c.ToString();
        var i = 27;
        while (Entities.Any(n => n.Id == $"e{i}")) i++;
        return $"e{i}";
    }

    public ErEntityModel AddEntity(string name = "", params (string Name, string Type, bool Pk, bool Fk)[] attrs)
    {
        var entity = new ErEntityModel
        {
            Id = NewId(),
            Name = name,
            Attrs = attrs.Select(a => new ErAttrModel { Name = a.Name, Type = a.Type, Pk = a.Pk, Fk = a.Fk }).ToList(),
        };
        Entities.Add(entity);
        return entity;
    }

    public void RemoveEntity(ErEntityModel entity)
    {
        Entities.Remove(entity);
        Rels.RemoveAll(r => r.From == entity.Id || r.To == entity.Id);
    }

    // An attribute line is "- name: type PK FK": ":" in the name would split it early.
    private static string AttrName(string s) => GraphBuilderModel.OneLine(s).Replace(':', ' ').Trim();

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(BlockName).Append("]\n");

        if (!string.IsNullOrWhiteSpace(Title)) sb.Append("title: ").Append(GraphBuilderModel.OneLine(Title)).Append('\n');
        if (Down) sb.Append("direction: down\n");

        var emitted = new HashSet<string>();
        foreach (var entity in Entities)
        {
            var name = GraphBuilderModel.OneLine(entity.Name);
            if (name.Length == 0) continue;
            emitted.Add(entity.Id);
            sb.Append("entity")
              .Append(GraphBuilderModel.Args(("id", entity.Id), ("color", entity.Color)))
              .Append(": ").Append(name).Append('\n');
            foreach (var attr in entity.Attrs)
            {
                var attrName = AttrName(attr.Name);
                if (attrName.Length == 0) continue;
                sb.Append("- ").Append(attrName);
                var type = GraphBuilderModel.OneLine(attr.Type);
                if (type.Length > 0) sb.Append(": ").Append(type);
                if (attr.Pk) sb.Append(" PK");
                if (attr.Fk) sb.Append(" FK");
                sb.Append('\n');
            }
        }

        foreach (var rel in Rels)
        {
            if (!emitted.Contains(rel.From) || !emitted.Contains(rel.To)) continue;
            sb.Append(rel.From).Append(' ').Append(rel.FromCard)
              .Append(rel.Dashed ? " .. " : " -- ")
              .Append(rel.ToCard).Append(' ').Append(rel.To);
            var label = GraphBuilderModel.ArgText(rel.Label);
            if (label.Length > 0) sb.Append(" (").Append(label).Append(')');
            sb.Append('\n');
        }

        foreach (var note in Notes.Select(n => GraphBuilderModel.OneLine(n.Text)).Where(n => n.Length > 0))
            sb.Append("note: ").Append(note).Append('\n');

        sb.Append("[/").Append(BlockName).Append(']');
        return sb.ToString();
    }

    public static string NextBlockName(string? content)
    {
        var used = Regex.Matches(content ?? "", @"\[er(\d+)\]", RegexOptions.IgnoreCase)
            .Select(m => int.TryParse(m.Groups[1].Value, out var n) ? n : 0);
        return $"er{used.DefaultIfEmpty(0).Max() + 1}";
    }

    public static ErBuilderModel Template(string kind)
    {
        var m = new ErBuilderModel();
        switch (kind)
        {
            case "school":
            {
                m.Title = "Žáci a třídy";
                var t = m.AddEntity("Třída", ("id_tridy", "INT", true, false), ("nazev", "CHAR(3)", false, false));
                var z = m.AddEntity("Žák", ("id_zaka", "INT", true, false), ("jmeno", "VARCHAR(50)", false, false),
                    ("prijmeni", "VARCHAR(50)", false, false), ("id_tridy", "INT", false, true));
                m.Rels = [new() { From = t.Id, FromCard = "1", To = z.Id, ToCard = "0..N", Label = "má" }];
                break;
            }
            case "mn":
            {
                m.Title = "Vztah M:N přes spojovací tabulku";
                var s = m.AddEntity("Student", ("id_studenta", "INT", true, false), ("jmeno", "VARCHAR(50)", false, false));
                var z = m.AddEntity("Zápis", ("id_studenta", "INT", true, true), ("id_kurzu", "INT", true, true), ("datum", "DATE", false, false));
                var k = m.AddEntity("Kurz", ("id_kurzu", "INT", true, false), ("nazev", "VARCHAR(80)", false, false));
                m.Rels =
                [
                    new() { From = s.Id, FromCard = "1", To = z.Id, ToCard = "0..N", Label = "zapisuje se" },
                    new() { From = k.Id, FromCard = "1", To = z.Id, ToCard = "0..N", Label = "má zápisy" },
                ];
                m.Notes = [new GraphNoteRow { Text = "Student se může zapsat do více kurzů a kurz má více studentů." }];
                break;
            }
            default:
            {
                var a = m.AddEntity("", ("id", "INT", true, false));
                var b = m.AddEntity("", ("id", "INT", true, false));
                m.Rels = [new() { From = a.Id, FromCard = "1", To = b.Id, ToCard = "0..N" }];
                break;
            }
        }
        return m;
    }
}
