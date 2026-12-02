using Tobiso.Web.Shared.Graphs;

namespace Tobiso.Web.Tests;

public class ErRendererTests
{
    private const string School = """
        [er1]
        title: Žáci a třídy
        entity(id: t): Třída
        - id_tridy: INT PK
        - nazev: CHAR(3)
        entity(id: z, color: BLUE): Žák
        - id_zaka: INT PK
        - jmeno: VARCHAR(50)
        - id_tridy: INT FK
        t 1 -- 0..N z (má)
        [/er1]
        """;

    [Fact]
    public void Renders_EntitiesAttributesAndRelationship()
    {
        var html = ErRenderer.RenderPreview(School);
        Assert.StartsWith("<figure class=\"post-er\">", html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Žáci a třídy"), html);
        Assert.Equal(2, CountOf(html, "class=\"er-entity\""));
        Assert.Equal(1, CountOf(html, "class=\"er-edge\""));
        Assert.Equal(2, CountOf(html, "er-attr er-attr--pk"));
        Assert.Contains(">FK<", html);
        Assert.Contains(">VARCHAR(50)<", html);
        Assert.Contains($">{System.Net.WebUtility.HtmlEncode("má")}<", html);
        Assert.DoesNotContain("post-graph-warning", html);
    }

    [Fact]
    public void CrowsFootMarks_MatchCardinalities()
    {
        // "1" = two bars; "0..N" = fork (2 lines) + circle.
        var html = ErRenderer.RenderPreview(School);
        Assert.Equal(4, CountOf(html, "class=\"er-mark\""));
        Assert.Equal(1, CountOf(html, "class=\"er-mark-circle\""));
    }

    [Fact]
    public void ExtractAndRestore_RoundTrips_AndKeepsDashesOutOfText()
    {
        var rendered = new List<string>();
        var text = ErRenderer.ExtractBlocks($"před\n\n{School}\n\npo", rendered);
        Assert.Single(rendered);
        Assert.DoesNotContain("--", text);
        Assert.Contains("TOBISOERPLACEHOLDER0X", text);

        var restored = ErRenderer.RestoreBlocks("<p>TOBISOERPLACEHOLDER0X</p>", rendered);
        Assert.StartsWith("<figure class=\"post-er\">", restored);
    }

    [Fact]
    public void MermaidSyntax_CreatesEntitiesAndDashedLines()
    {
        var html = ErRenderer.RenderPreview("""
            [er2]
            CUSTOMER ||--o{ ORDER : places
            ORDER ||--|{ LINE_ITEM : "contains"
            CUSTOMER }|..|{ DELIVERY_ADDRESS : uses
            [/er2]
            """);
        Assert.Equal(4, CountOf(html, "class=\"er-entity\""));
        Assert.Equal(3, CountOf(html, "<path class=\"er-edge"));
        Assert.Equal(1, CountOf(html, "er-edge--dashed"));
        Assert.Contains(">LINE ITEM<", html);
        Assert.Contains(">contains<", html);
        Assert.DoesNotContain("post-graph-warning", html);
    }

    [Fact]
    public void SelfRelationship_AndCycle_DoNotHang()
    {
        var html = ErRenderer.RenderPreview("""
            [er3]
            direction: down
            entity: Zaměstnanec
            - id PK
            - id_nadrizeneho FK
            entity: Oddělení
            Zaměstnanec 0..N -- 0..1 Zaměstnanec (řídí)
            Zaměstnanec N -- 1 Oddělení (pracuje v)
            Oddělení 1 -- 1 Zaměstnanec (vede)
            [/er3]
            """);
        Assert.Equal(2, CountOf(html, "class=\"er-entity\""));
        Assert.Equal(3, CountOf(html, "class=\"er-edge\""));
        Assert.DoesNotContain("NaN", html);
    }

    [Fact]
    public void Warnings_ForBadCardinalityAndDuplicateId()
    {
        var html = ErRenderer.RenderPreview("""
            [er4]
            entity(id: a): A
            entity(id: a): B
            a 1 -- 1..N.. a
            a 1 -- 5..1x a
            [/er4]
            """);
        Assert.Contains("post-graph-warning", html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("vícekrát"), html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Neznámá kardinalita"), html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("nerozumím"), html);
    }

    [Fact]
    public void NoEntities_RendersError()
    {
        var html = ErRenderer.RenderPreview("[er5]\ntitle: prázdný\n[/er5]");
        Assert.Contains("post-graph-error", html);
    }

    [Fact]
    public void OtherBracketTags_AreNotTreatedAsErBlocks()
    {
        var rendered = new List<string>();
        var content = "[error]\nentity: X\n[/error]";
        Assert.Equal(content, ErRenderer.ExtractBlocks(content, rendered));
        Assert.Empty(rendered);
    }

    [Fact]
    public void ForeignKey_SameName_LinksToPrimaryKey_AndRelationship()
    {
        var html = ErRenderer.RenderPreview(School);
        // Třída.id_tridy (PK) and Žák.id_tridy (FK) share one key, and so does the line between them.
        Assert.Equal(2, CountOf(html, "class=\"er-row er-row--link\" data-er-link=\"k0\""));
        Assert.Contains("<g class=\"er-rel\" data-er-link=\"k0\">", html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Cizí klíč → Třída.id_tridy"), html);
        Assert.Contains("er-hint", html);
    }

    [Fact]
    public void ForeignKey_StemAndExplicitTargets()
    {
        var html = ErRenderer.RenderPreview("""
            [er6]
            entity: Autor
            - id: INT PK
            entity: Vydavatel
            - cislo: INT PK
            entity: Kniha
            - id: INT PK
            - id_autora: INT FK
            - vydal: INT FK(Vydavatel.cislo)
            Autor 1 -- 0..N Kniha
            Vydavatel 1 -- 0..N Kniha
            [/er6]
            """);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Cizí klíč → Autor.id"), html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Cizí klíč → Vydavatel.cislo"), html);
        Assert.Equal(2, CountOf(html, "<g class=\"er-rel\" data-er-link="));
        Assert.DoesNotContain("post-graph-warning", html);
    }

    [Fact]
    public void ForeignKey_UnknownExplicitTarget_Warns_AndNoLinksWithoutFk()
    {
        var html = ErRenderer.RenderPreview("""
            [er7]
            entity: A
            - id PK
            - x FK(Neni)
            [/er7]
            """);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("neznámou entitu"), html);
        Assert.DoesNotContain("data-er-link", html);
        Assert.DoesNotContain("er-hint", html);
    }

    [Fact]
    public void RelationshipTypeBadges_FollowCardinalities()
    {
        var html = ErRenderer.RenderPreview("""
            [er8]
            A 1 -- 0..N B
            B N -- 1 C
            C 0..1 -- 1 D
            D 1..N -- 0..N E
            E -- F
            [/er8]
            """);
        Assert.Equal(2, CountOf(html, ">1:N</text>"));
        Assert.Equal(1, CountOf(html, ">1:1</text>"));
        Assert.Equal(1, CountOf(html, ">N:M</text>"));
        Assert.Equal(4, CountOf(html, "class=\"er-type-bg\""));  // E -- F has no cardinality
    }

    [Fact]
    public void RelationshipTypeBadges_CanBeTurnedOff()
    {
        var html = ErRenderer.RenderPreview("[er9]\ntypes: off\nA 1 -- N B\n[/er9]");
        Assert.DoesNotContain("er-type", html);
    }

    private static int CountOf(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
