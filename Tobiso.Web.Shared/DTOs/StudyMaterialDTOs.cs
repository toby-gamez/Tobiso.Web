using Tobiso.Web.Domain.Entities;

namespace Tobiso.Web.Shared.DTOs;

/// <summary>A material as a reader of a post sees it.</summary>
public record StudyMaterialItem(int Id, string Title, string? Description, string Url, StudyMaterialVisibility Visibility);

/// <summary>
/// "Další studijní materiály" for one post. <see cref="LockedCount"/> = class-only materials the viewer
/// can't see (their titles and links are never sent), so the page can say how to get to them.
/// </summary>
public record PostStudyMaterials(List<StudyMaterialItem> Items, int LockedCount);

/// <summary>Full material for the admin list and editor.</summary>
public record StudyMaterialDto(int Id, string Title, string? Description, string Url, StudyMaterialVisibility Visibility,
    int OrderIndex, DateTime CreatedAt, List<int> PostIds, List<int> CategoryIds, List<int> ClassIds);

public record SaveStudyMaterialRequest(string Title, string? Description, string Url, StudyMaterialVisibility Visibility,
    int OrderIndex, List<int>? PostIds, List<int>? CategoryIds, List<int>? ClassIds);
