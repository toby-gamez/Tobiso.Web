using System.Text.Json.Serialization;

namespace Tobiso.Web.Domain.Entities;

[JsonConverter(typeof(JsonStringEnumConverter<ClassMembershipStatus>))]
public enum ClassMembershipStatus { Pending, Approved, Rejected }

/// <summary>A user's request to join a class. One per user - joining another class replaces it.</summary>
public class ClassMembership
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public int ClassId { get; set; }
    public SchoolClass Class { get; set; } = null!;
    public ClassMembershipStatus Status { get; set; } = ClassMembershipStatus.Pending;
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }

    /// <summary>An approved member asked to switch group; the change applies once an admin approves it.</summary>
    public bool GroupChangePending { get; set; }
    /// <summary>The requested group (null = leave the current group). Deliberately not a FK; validated on approval.</summary>
    public int? PendingGroupId { get; set; }

    /// <summary>Which name on the class's duty roster this member is. Deliberately not a cascading FK; DutyService clears it.</summary>
    public int? DutyPersonId { get; set; }
    public DutyPerson? DutyPerson { get; set; }

    /// <summary>
    /// The member's groups in the class's Bakaláři timetable ("1,D2"), picked by the student in the calendar.
    /// Separate from <see cref="Groups"/>: Bakaláři split a class several ways (languages, PRA, ...).
    /// </summary>
    public string? TimetableGroups { get; set; }

    public ICollection<ClassMembershipGroup> Groups { get; set; } = [];
}

public class ClassMembershipGroup
{
    public int MembershipId { get; set; }
    public ClassMembership Membership { get; set; } = null!;
    public int GroupId { get; set; }
    public ClassGroup Group { get; set; } = null!;
}
