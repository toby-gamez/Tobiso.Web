using Microsoft.EntityFrameworkCore;
using Tobiso.Api.Infrastructure.Data;
using Tobiso.Web.Domain.Entities;
using Tobiso.Web.Shared.DTOs;

namespace Tobiso.Web.Api.Services;

public interface IStudyMaterialService
{
    /// <summary>
    /// Materials for a post: attached directly or through its category or any ancestor category.
    /// Class-only materials are returned only to approved members of a matching class; the rest are counted in LockedCount.
    /// </summary>
    Task<PostStudyMaterials> GetForPostAsync(int postId, int? userId);

    // Admin
    Task<List<StudyMaterialDto>> GetAllAsync();
    Task<StudyMaterialDto?> GetByIdAsync(int id);
    Task<StudyMaterialDto> CreateAsync(SaveStudyMaterialRequest request);
    Task<bool> UpdateAsync(int id, SaveStudyMaterialRequest request);
    Task<bool> DeleteAsync(int id);
}

public class StudyMaterialService : IStudyMaterialService
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 1000;
    public const int MaxUrlLength = 1000;

    // Own short-lived DbContext per call: the post page loads this alongside many other services.
    private readonly IDbContextFactory<TobisoDbContext> _dbFactory;

    public StudyMaterialService(IDbContextFactory<TobisoDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task<PostStudyMaterials> GetForPostAsync(int postId, int? userId)
    {
        await using var db = _dbFactory.CreateDbContext();

        var categoryId = await db.Posts.Where(p => p.Id == postId).Select(p => p.CategoryId).FirstOrDefaultAsync();
        var categoryIds = new List<int>();
        if (categoryId != null)
        {
            var parents = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.ParentId);
            int? current = categoryId;
            while (current is int id && !categoryIds.Contains(id))
            {
                categoryIds.Add(id);
                current = parents.TryGetValue(id, out var parent) ? parent : null;
            }
        }

        var materials = await db.StudyMaterials.AsNoTracking()
            .Where(m => m.Posts.Any(p => p.PostId == postId) ||
                        m.Categories.Any(c => categoryIds.Contains(c.CategoryId)))
            .OrderBy(m => m.OrderIndex).ThenBy(m => m.Title)
            .Select(m => new
            {
                Item = new StudyMaterialItem(m.Id, m.Title, m.Description, m.Url, m.Visibility),
                ClassIds = m.Classes.Select(c => c.ClassId).ToList()
            })
            .ToListAsync();

        if (materials.Count == 0) return new PostStudyMaterials([], 0);

        // Only an approved membership counts, exactly like class events in the calendar.
        int? viewerClassId = null;
        if (userId != null && materials.Any(m => m.Item.Visibility == StudyMaterialVisibility.Classes))
        {
            viewerClassId = await db.ClassMemberships.AsNoTracking()
                .Where(m => m.UserId == userId && m.Status == ClassMembershipStatus.Approved)
                .Select(m => (int?)m.ClassId)
                .FirstOrDefaultAsync();
        }

        var visible = new List<StudyMaterialItem>();
        var locked = 0;
        foreach (var m in materials)
        {
            if (CanSee(m.Item.Visibility, m.ClassIds, viewerClassId)) visible.Add(m.Item);
            else locked++;
        }
        return new PostStudyMaterials(visible, locked);
    }

    public static bool CanSee(StudyMaterialVisibility visibility, IReadOnlyCollection<int> classIds, int? viewerClassId) =>
        visibility == StudyMaterialVisibility.Public ||
        (viewerClassId is int classId && (classIds.Count == 0 || classIds.Contains(classId)));

    public async Task<List<StudyMaterialDto>> GetAllAsync()
    {
        await using var db = _dbFactory.CreateDbContext();
        return await Project(db.StudyMaterials.AsNoTracking().OrderBy(m => m.OrderIndex).ThenBy(m => m.Title))
            .ToListAsync();
    }

    public async Task<StudyMaterialDto?> GetByIdAsync(int id)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await Project(db.StudyMaterials.AsNoTracking().Where(m => m.Id == id)).FirstOrDefaultAsync();
    }

    public async Task<StudyMaterialDto> CreateAsync(SaveStudyMaterialRequest request)
    {
        Validate(request);
        await using var db = _dbFactory.CreateDbContext();
        var material = new StudyMaterial();
        await ApplyAsync(db, material, request);
        db.StudyMaterials.Add(material);
        await db.SaveChangesAsync();
        return (await Project(db.StudyMaterials.AsNoTracking().Where(m => m.Id == material.Id)).FirstAsync());
    }

    public async Task<bool> UpdateAsync(int id, SaveStudyMaterialRequest request)
    {
        Validate(request);
        await using var db = _dbFactory.CreateDbContext();
        var material = await db.StudyMaterials
            .Include(m => m.Posts).Include(m => m.Categories).Include(m => m.Classes)
            .FirstOrDefaultAsync(m => m.Id == id);
        if (material == null) return false;

        material.Posts.Clear();
        material.Categories.Clear();
        material.Classes.Clear();
        await ApplyAsync(db, material, request);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.StudyMaterials.Where(m => m.Id == id).ExecuteDeleteAsync() > 0;
    }

    private static IQueryable<StudyMaterialDto> Project(IQueryable<StudyMaterial> query) =>
        query.Select(m => new StudyMaterialDto(
            m.Id, m.Title, m.Description, m.Url, m.Visibility, m.OrderIndex, m.CreatedAt,
            m.Posts.Select(p => p.PostId).ToList(),
            m.Categories.Select(c => c.CategoryId).ToList(),
            m.Classes.Select(c => c.ClassId).ToList()));

    // Unknown ids are dropped rather than failing the whole save (e.g. a post deleted meanwhile).
    private static async Task ApplyAsync(TobisoDbContext db, StudyMaterial material, SaveStudyMaterialRequest request)
    {
        material.Title = request.Title.Trim();
        material.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        material.Url = request.Url.Trim();
        material.Visibility = request.Visibility;
        material.OrderIndex = request.OrderIndex;

        var postIds = (request.PostIds ?? []).Distinct().ToList();
        var categoryIds = (request.CategoryIds ?? []).Distinct().ToList();
        // Class restriction only means something for class-only materials.
        var classIds = request.Visibility == StudyMaterialVisibility.Classes
            ? (request.ClassIds ?? []).Distinct().ToList()
            : [];

        foreach (var id in await db.Posts.Where(p => postIds.Contains(p.Id)).Select(p => p.Id).ToListAsync())
            material.Posts.Add(new StudyMaterialPost { PostId = id });
        foreach (var id in await db.Categories.Where(c => categoryIds.Contains(c.Id)).Select(c => c.Id).ToListAsync())
            material.Categories.Add(new StudyMaterialCategory { CategoryId = id });
        foreach (var id in await db.SchoolClasses.Where(c => classIds.Contains(c.Id)).Select(c => c.Id).ToListAsync())
            material.Classes.Add(new StudyMaterialClass { ClassId = id });
    }

    private static void Validate(SaveStudyMaterialRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("Název je povinný.");
        if (request.Title.Trim().Length > MaxTitleLength)
            throw new ArgumentException($"Název může mít nejvýše {MaxTitleLength} znaků.");
        if (request.Description?.Trim().Length > MaxDescriptionLength)
            throw new ArgumentException($"Popis může mít nejvýše {MaxDescriptionLength} znaků.");
        if (!IsValidUrl(request.Url))
            throw new ArgumentException("Odkaz musí být adresa začínající http:// nebo https://.");
    }

    // Only http(s): the link is rendered as an href, so javascript: and friends must never get through.
    public static bool IsValidUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        url = url.Trim();
        return url.Length <= MaxUrlLength &&
               Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }
}
