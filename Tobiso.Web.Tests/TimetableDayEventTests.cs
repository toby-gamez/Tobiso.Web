using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Tobiso.Web.Api.Services;

namespace Tobiso.Web.Tests;

public class TimetableDayEventTests
{
    // Cut from the public timetable of 3B (21.–23. 12. 2026), plus one supervision entry.
    private const string Data = """
        {"Hours": [], "Days": [{"DayAbbrev": "po", "Date": "21.12.", "DayOff": false, "DayOffName": "", "Absences": [{"HourIndex": 3, "Start": 480, "Duration": 210, "Caption": "spor", "CssX": "11.59%", "CssWidth": "33.33%", "TooltipDetails": "{\"removedinfo\":\"sportovní akce\",\"day\":\"21.12.2026 (pondělí)\",\"time\":\"8:00 - 11:30\",\"isSupervision\":false}", "Begin": "08:00:00", "End": "11:30:00", "StudentAbsenceKind": "", "IsSupervision": false}, {"Caption": "doz", "IsSupervision": true, "Begin": "07:00:00", "End": "07:30:00"}], "Hours": []}, {"DayAbbrev": "út", "Date": "22.12.", "DayOff": false, "DayOffName": "", "Absences": [{"HourIndex": 3, "Start": 480, "Duration": 210, "Caption": "kult", "CssX": "11.59%", "CssWidth": "33.33%", "TooltipDetails": "{\"removedinfo\":\"kultura\",\"day\":\"22.12.2026 (úterý)\",\"time\":\"8:00 - 11:30\",\"isSupervision\":false}", "Begin": "08:00:00", "End": "11:30:00", "StudentAbsenceKind": "", "IsSupervision": false}], "Hours": []}, {"DayAbbrev": "st", "Date": "23.12.", "DayOff": true, "DayOffName": "vánoční prázdniny", "Absences": [], "Hours": []}]}
        """;

    private sealed class Page : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<script>const timetableData = {Data};</script>")
            });
    }

    [Fact]
    public async Task SchoolEventsComeFromDayAbsences()
    {
        var service = new TimetableService(new HttpClient(new Page()), new MemoryCache(new MemoryCacheOptions()),
            new ConfigurationBuilder().Build());

        var week = await service.GetWeekAsync("3B", TimetableWeek.Next);

        Assert.Equal(["sportovní akce", "kultura"], week.Days.SelectMany(d => d.Events).Select(e => e.Name));
        var sport = Assert.Single(week.Days[0].Events);
        Assert.Equal("spor", sport.ShortName);
        Assert.Equal(new TimeSpan(8, 0, 0), sport.Start.TimeOfDay);
        Assert.Equal(new TimeSpan(11, 30, 0), sport.End.TimeOfDay);
        Assert.True(week.Days[2].DayOff);
        Assert.Empty(week.Days[2].Events);
    }
}
