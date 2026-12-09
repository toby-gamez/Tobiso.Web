using System.Text.Json.Serialization;

namespace Tobiso.Web.Domain.Entities;

[JsonConverter(typeof(JsonStringEnumConverter<StudyMaterialVisibility>))]
public enum StudyMaterialVisibility
{
    /// <summary>Everyone sees it, including anonymous visitors.</summary>
    Public,
    /// <summary>Only students with an approved class membership (optionally only some classes).</summary>
    Classes
}

/// <summary>
/// An extra study material (link to a document, worksheet, presentation, ...) shown under articles
/// in "Další studijní materiály". One material can be attached to many posts and/or whole categories
/// (a category passes it to every post in it and in all its subcategories).
/// </summary>
public class StudyMaterial
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Url { get; set; } = "";
    public StudyMaterialVisibility Visibility { get; set; } = StudyMaterialVisibility.Public;
    public int OrderIndex { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<StudyMaterialPost> Posts { get; set; } = [];
    public ICollection<StudyMaterialCategory> Categories { get; set; } = [];
    /// <summary>For <see cref="StudyMaterialVisibility.Classes"/>: the classes that see it; empty = every class.</summary>
    public ICollection<StudyMaterialClass> Classes { get; set; } = [];
}

public class StudyMaterialPost
{
    public int StudyMaterialId { get; set; }
    public StudyMaterial StudyMaterial { get; set; } = null!;
    public int PostId { get; set; }
    public Post Post { get; set; } = null!;
}

public class StudyMaterialCategory
{
    public int StudyMaterialId { get; set; }
    public StudyMaterial StudyMaterial { get; set; } = null!;
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
}

public class StudyMaterialClass
{
    public int StudyMaterialId { get; set; }
    public StudyMaterial StudyMaterial { get; set; } = null!;
    public int ClassId { get; set; }
    public SchoolClass Class { get; set; } = null!;
}
