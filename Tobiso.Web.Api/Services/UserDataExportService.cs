using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tobiso.Api.Infrastructure.Data;
using Tobiso.Web.Shared.DTOs;

namespace Tobiso.Web.Api.Services;

public interface IUserDataExportService
{
    /// <summary>Builds a machine-readable JSON export of everything stored about the user, or null if the user doesn't exist.</summary>
    Task<byte[]?> ExportAsync(int userId);
}

public class UserDataExportService(TobisoDbContext db) : IUserDataExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Never includes the password hash. Covers every table keyed to the user (GDPR art. 15/20).
    public async Task<byte[]?> ExportAsync(int userId)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return null;

        var bookmarks = await db.UserBookmarks.AsNoTracking()
            .Where(b => b.UserId == userId)
            .Select(b => new { b.PostId, PostTitle = b.Post.Title, b.CreatedAt })
            .ToListAsync();

        var notes = await db.UserNotes.AsNoTracking()
            .Where(n => n.UserId == userId)
            .Select(n => new { n.PostId, PostTitle = n.Post.Title, n.Content, n.CreatedAt, n.UpdatedAt })
            .ToListAsync();

        var readPosts = await db.UserReadPosts.AsNoTracking()
            .Where(r => r.UserId == userId)
            .Select(r => new { r.PostId, PostTitle = r.Post.Title, r.ScrollPercent, r.FirstReadAt, r.LastReadAt })
            .ToListAsync();

        var attempts = await db.QuestionAttempts.AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => new { a.QuestionId, a.LastCorrect, a.TimesCorrect, a.TimesWrong, a.FirstAttemptedAt, a.LastAttemptedAt })
            .ToListAsync();

        var credits = await db.AiCreditTransactions.AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderBy(c => c.CreatedAt)
            .Select(c => new { c.Delta, c.Reason, c.CreatedAt })
            .ToListAsync();

        var chats = await db.AiChatSessions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.CreatedAt)
            .Select(s => new
            {
                s.Id, s.Title, s.PostId, s.CreatedAt, s.UpdatedAt,
                Messages = s.Messages.OrderBy(m => m.CreatedAt)
                    .Select(m => new { m.Role, m.Content, m.CreditsUsed, m.CreatedAt })
            })
            .ToListAsync();

        var classMembership = await db.ClassMemberships.AsNoTracking()
            .Where(m => m.UserId == userId)
            .Select(m => new
            {
                ClassName = m.Class.Name, Status = m.Status.ToString(), m.RequestedAt, m.DecidedAt,
                Groups = m.Groups.Select(g => g.Group.Name),
                DutyRosterName = m.DutyPerson != null ? m.DutyPerson.Name : null,
                m.TimetableGroups
            })
            .FirstOrDefaultAsync();

        var events = await db.Events.AsNoTracking()
            .Where(e => e.CreatedByUserId == userId)
            .OrderBy(e => e.StartDate)
            .Select(e => new
            {
                e.Title, e.Description, e.StartDate, e.EndDate, Type = e.Type.ToString(), Scope = e.Scope.ToString(),
                ClassName = e.Class != null ? e.Class.Name : null, GroupName = e.Group != null ? e.Group.Name : null,
                e.CreatedAt, e.UpdatedAt
            })
            .ToListAsync();

        // Feedback isn't linked to an account; match it by the email the user signed up with.
        var feedback = await db.Feedbacks.AsNoTracking()
            .Where(f => f.Email == user.Email)
            .OrderBy(f => f.CreatedAt)
            .Select(f => new { f.Name, f.Email, f.Title, f.Message, f.Platform, Type = f.Type.ToString(), Status = f.Status.ToString(), f.CreatedAt })
            .ToListAsync();

        var gameState = await db.UserGameStates.AsNoTracking()
            .Where(g => g.UserId == userId)
            .Select(g => new { g.Revision, g.UpdatedAt, g.Json })
            .FirstOrDefaultAsync();

        var pointsLedger = await db.PointsLedger.AsNoTracking()
            .Where(e => e.UserId == userId).OrderBy(e => e.Id)
            .Select(e => new { e.Delta, e.Kind, e.CreatedAt }).ToListAsync();

        var activityDays = (await db.UserActivityDays.AsNoTracking()
                .Where(a => a.UserId == userId).OrderBy(a => a.Date)
                .Select(a => a.Date).ToListAsync())
            .Select(d => d.ToString("yyyy-MM-dd")).ToList();

        var export = new
        {
            ExportedAt = DateTime.UtcNow,
            Account = new
            {
                user.Email, user.DisplayName, user.AvatarUrl,
                SignInMethods = new { Password = !string.IsNullOrEmpty(user.PasswordHash), Google = user.GoogleId != null },
                user.Credits, user.PointsBalance, user.CreatedAt, user.LastLoginAt, user.LastDailyBonusAt, user.LastReadBonusAt,
                user.TermsAcceptedAt, user.TermsVersion
            },
            Bookmarks = bookmarks,
            Notes = notes,
            ReadPosts = readPosts,
            QuestionAttempts = attempts,
            CreditTransactions = credits,
            AiChats = chats,
            ClassMembership = classMembership,
            CalendarEvents = events,
            PointsLedger = pointsLedger,
            ActivityDays = activityDays,
            Feedback = feedback,
            GameState = gameState == null ? null : new
            {
                gameState.Revision, gameState.UpdatedAt, State = JsonNode.Parse(gameState.Json)
            }
        };

        return JsonSerializer.SerializeToUtf8Bytes(export, JsonOptions);
    }
}
