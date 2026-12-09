using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tobiso.Api.Infrastructure.Data;
using Tobiso.Web.Api.Services;
using Tobiso.Web.Domain.Entities;
using Tobiso.Web.Shared.DTOs;

namespace Tobiso.Web.Tests;

public class StudyMaterialServiceTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly DbContextOptions<TobisoDbContext> _options;

    private sealed class Factory(DbContextOptions<TobisoDbContext> o) : IDbContextFactory<TobisoDbContext>
    {
        public TobisoDbContext CreateDbContext() => new(o);
    }

    // Seeded ids
    private int _parentCat, _childCat, _otherCat, _postInChild, _postElsewhere, _classA, _classB;
    private int _memberA, _pendingA, _memberB, _outsider;

    public StudyMaterialServiceTests()
    {
        _conn.Open();
        _options = new DbContextOptionsBuilder<TobisoDbContext>().UseSqlite(_conn).Options;
        using var db = new TobisoDbContext(_options);
        db.Database.EnsureCreated();

        var parent = new Category { Name = "Matematika", Slug = "matematika" };
        db.Categories.Add(parent);
        db.SaveChanges();
        var child = new Category { Name = "Zlomky", Slug = "zlomky", ParentId = parent.Id };
        var other = new Category { Name = "Dějepis", Slug = "dejepis" };
        db.Categories.AddRange(child, other);
        db.SaveChanges();

        var p1 = new Post { Title = "Sčítání zlomků", FilePath = "scitani", CategoryId = child.Id };
        var p2 = new Post { Title = "Pravěk", FilePath = "pravek", CategoryId = other.Id };
        var classA = new SchoolClass { Name = "8.A" };
        var classB = new SchoolClass { Name = "8.B" };
        var users = Enumerable.Range(0, 4).Select(i => new AppUser { Email = $"u{i}@x.cz", DisplayName = $"u{i}" }).ToList();
        db.AddRange(p1, p2, classA, classB);
        db.Users.AddRange(users);
        db.SaveChanges();

        db.ClassMemberships.AddRange(
            new ClassMembership { UserId = users[0].Id, ClassId = classA.Id, Status = ClassMembershipStatus.Approved },
            new ClassMembership { UserId = users[1].Id, ClassId = classA.Id, Status = ClassMembershipStatus.Pending },
            new ClassMembership { UserId = users[2].Id, ClassId = classB.Id, Status = ClassMembershipStatus.Approved });
        db.SaveChanges();

        (_parentCat, _childCat, _otherCat) = (parent.Id, child.Id, other.Id);
        (_postInChild, _postElsewhere) = (p1.Id, p2.Id);
        (_classA, _classB) = (classA.Id, classB.Id);
        (_memberA, _pendingA, _memberB, _outsider) = (users[0].Id, users[1].Id, users[2].Id, users[3].Id);
    }

    public void Dispose() => _conn.Dispose();

    private StudyMaterialService Service() => new(new Factory(_options));

    private static SaveStudyMaterialRequest Req(string title, StudyMaterialVisibility vis = StudyMaterialVisibility.Public,
        List<int>? posts = null, List<int>? cats = null, List<int>? classes = null, int order = 0) =>
        new(title, null, $"https://files.tobiso.com/{title}.pdf", vis, order, posts, cats, classes);

    [Fact]
    public async Task CategoryOfAncestor_AndDirectPost_BothReachThePost()
    {
        var svc = Service();
        await svc.CreateAsync(Req("direct", posts: [_postInChild, _postElsewhere], order: 2));
        await svc.CreateAsync(Req("parent-cat", cats: [_parentCat], order: 1));
        await svc.CreateAsync(Req("other-cat", cats: [_otherCat]));

        var r = await svc.GetForPostAsync(_postInChild, null);
        Assert.Equal(["parent-cat", "direct"], r.Items.Select(i => i.Title));
        Assert.Equal(0, r.LockedCount);

        var other = await svc.GetForPostAsync(_postElsewhere, null);
        Assert.Equal(["other-cat", "direct"], other.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task ClassOnly_VisibleOnlyToApprovedMembersOfMatchingClass()
    {
        var svc = Service();
        await svc.CreateAsync(Req("public", posts: [_postInChild]));
        await svc.CreateAsync(Req("all-classes", StudyMaterialVisibility.Classes, posts: [_postInChild]));
        await svc.CreateAsync(Req("only-a", StudyMaterialVisibility.Classes, cats: [_childCat], classes: [_classA]));

        // "titles|locked" so the whole expectation compares as one value
        async Task<string> For(int? user)
        {
            var r = await svc.GetForPostAsync(_postInChild, user);
            return string.Join(",", r.Items.Select(i => i.Title).Order()) + "|" + r.LockedCount;
        }

        Assert.Equal("public|2", await For(null));
        Assert.Equal("public|2", await For(_outsider));
        Assert.Equal("public|2", await For(_pendingA));
        Assert.Equal("all-classes,only-a,public|0", await For(_memberA));
        Assert.Equal("all-classes,public|1", await For(_memberB));
    }

    [Fact]
    public async Task Update_ReplacesLinks_AndPublicDropsClassRestriction()
    {
        var svc = Service();
        var created = await svc.CreateAsync(Req("m", StudyMaterialVisibility.Classes, posts: [_postInChild], classes: [_classA]));
        Assert.Equal([_classA], created.ClassIds);

        Assert.True(await svc.UpdateAsync(created.Id, Req("m2", StudyMaterialVisibility.Public, cats: [_otherCat], classes: [_classB])));
        var updated = await svc.GetByIdAsync(created.Id);
        Assert.NotNull(updated);
        Assert.Equal("m2", updated.Title);
        Assert.Empty(updated.PostIds);
        Assert.Equal([_otherCat], updated.CategoryIds);
        Assert.Empty(updated.ClassIds);

        Assert.True(await svc.DeleteAsync(created.Id));
        Assert.Empty(await svc.GetAllAsync());
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("/relative/path")]
    [InlineData("")]
    public async Task RejectsNonHttpUrls(string url)
    {
        var req = Req("x") with { Url = url };
        await Assert.ThrowsAsync<ArgumentException>(() => Service().CreateAsync(req));
    }
}
