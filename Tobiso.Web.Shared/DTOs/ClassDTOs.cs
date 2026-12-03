using Tobiso.Web.Domain.Entities;

namespace Tobiso.Web.Shared.DTOs;

public record ClassGroupDto(int Id, string Name);

public record SchoolClassDto(int Id, string Name, int? GradeId, string? GradeName, List<ClassGroupDto> Groups,
    int ApprovedCount = 0, int PendingCount = 0, string? BakalariClass = null);

/// <summary>The signed-in student's class membership (null when they haven't asked to join one).</summary>
public record MyClassDto(int ClassId, string ClassName, ClassMembershipStatus Status, List<ClassGroupDto> Groups,
    List<ClassGroupDto> AvailableGroups, bool GroupChangePending = false, ClassGroupDto? PendingGroup = null,
    string? BakalariClass = null, string? TimetableGroups = null);

public record JoinClassRequest(int ClassId, List<int>? GroupIds);

public record UpdateMyGroupsRequest(List<int> GroupIds);

public record ClassMemberDto(int MembershipId, int UserId, string DisplayName, string Email, int ClassId,
    string ClassName, ClassMembershipStatus Status, DateTime RequestedAt, DateTime? DecidedAt, List<ClassGroupDto> Groups,
    bool GroupChangePending = false, ClassGroupDto? PendingGroup = null, string? TimetableGroups = null);

/// <summary>Group codes from the Bakaláři timetable, e.g. ["1", "D2"].</summary>
public record UpdateTimetableGroupsRequest(List<string> GroupCodes);

/// <param name="BakalariClass">Code of the class in the public Bakaláři timetable; null or empty unlinks it.</param>
public record SaveClassRequest(string Name, int? GradeId, string? BakalariClass = null);

public record SaveClassGroupRequest(string Name);

/// <summary>
/// Who is looking at the calendar. Null (anonymous / not in a class) sees only global events,
/// exactly as before classes existed.
/// </summary>
public record EventViewer(int UserId, int? ClassId, IReadOnlyCollection<int> GroupIds);
