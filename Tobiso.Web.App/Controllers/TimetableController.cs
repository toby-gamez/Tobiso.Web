using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Tobiso.Api.Authentication;
using Tobiso.Web.Api.Services;

namespace Tobiso.Web.App.Controllers;

// The class timetable from the school's public Bakaláři page, as the web calendar's "Rozvrh" view shows it.
// For the mobile app; like the web, only for signed-in users. Classes come from GET api/classes (bakalariClass set).
[ApiController]
[Route("api/timetable")]
[Authorize(Policy = AuthPolicies.AnyUser)]
public class TimetableController(ITimetableService timetableService, IClassService classService) : ControllerBase
{
    // GET /api/timetable?classId=3&week=actual|next|permanent
    [HttpGet]
    public async Task<IActionResult> GetWeek([FromQuery] int classId, [FromQuery] string? week, CancellationToken ct)
    {
        var which = week?.ToLowerInvariant() switch
        {
            "next" => TimetableWeek.Next,
            "permanent" => TimetableWeek.Permanent,
            _ => TimetableWeek.Actual
        };
        var code = (await classService.GetAllAsync()).FirstOrDefault(c => c.Id == classId)?.BakalariClass;
        if (code == null) return NotFound();

        try
        {
            return Ok(await timetableService.GetWeekAsync(code, which, ct));
        }
        catch (InvalidOperationException ex)
        {
            // The messages are Czech and meant for users ("Rozvrh se nepodařilo načíst z Bakalářů.").
            return StatusCode(StatusCodes.Status502BadGateway, new { message = ex.Message });
        }
    }
}
