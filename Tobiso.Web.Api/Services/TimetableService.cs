using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Tobiso.Web.Api.Services;

/// <summary>How a lesson differs from the permanent timetable.</summary>
public enum TimetableChange
{
    None,
    /// <summary>Another teacher stands in ("Suplování").</summary>
    Substitution,
    /// <summary>Lesson moved or swapped here, or added extra ("Přesun z", "Výměna z").</summary>
    Added,
    /// <summary>Something else about the lesson changed (room, group, ...).</summary>
    Changed,
    /// <summary>Lesson taken out of the timetable or moved away.</summary>
    Removed,
    /// <summary>Lesson does not take place (teacher absent, class event, ...).</summary>
    Cancelled
}

/// <summary>One lesson from the school's public Bakaláři timetable.</summary>
public record TimetableLesson(
    DateTime Start,
    DateTime End,
    string SubjectAbbrev,
    string SubjectName,
    string? Teacher,
    string? Room,
    string? Group,
    string? Theme,
    TimetableChange Change = TimetableChange.None,
    string? ChangeInfo = null,
    string? HourCaption = null,
    string? GroupFullName = null,
    string? Cycle = null)
{
    /// <summary>"lichý"/"sudý" for lessons of the permanent timetable that alternate by week; null otherwise.</summary>
    public string? CycleName => Cycle switch { "L" => "lichý týden", "S" => "sudý týden", null => null, _ => Cycle };

    /// <summary>The group codes of the lesson ("1", "D2"); empty when the whole class attends.</summary>
    public IEnumerable<string> GroupCodes =>
        Group?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}

/// <summary>A numbered lesson slot of the school day (e.g. "1", 8:00–8:45).</summary>
public record TimetableHour(string Caption, TimeSpan Begin, TimeSpan End);

/// <summary>One school day; <see cref="DayOffName"/> is set when there is no school.</summary>
public record TimetableDay(DateTime Date, bool DayOff, string? DayOffName, List<TimetableLesson> Lessons, List<TimetableDayEvent> Events);

/// <summary>A school event the class attends instead of (or besides) lessons, e.g. "sportovní akce" 8:00–11:30.</summary>
public record TimetableDayEvent(string Name, string ShortName, DateTime Start, DateTime End);

/// <summary>A whole week of a class's timetable, as Bakaláři show it.</summary>
/// <param name="IsPermanent">The permanent (stálý) timetable: days carry only the weekday, dates are nominal.</param>
public record TimetableWeekData(string ClassCode, List<TimetableHour> Hours, List<TimetableDay> Days, bool IsPermanent = false)
{
    public IEnumerable<TimetableLesson> Lessons => Days.SelectMany(d => d.Lessons);
}

/// <summary>A class as Bakaláři list it: the URL code (e.g. "3B") and its display name (e.g. "1.D").</summary>
public record BakalariClassOption(string Code, string Name);

public enum TimetableWeek { Actual, Next, Permanent }

public interface ITimetableService
{
    /// <summary>Lessons of the week whose subject abbreviation or name contains <paramref name="subject"/> (all when empty). Removed and cancelled lessons are left out.</summary>
    /// <exception cref="InvalidOperationException">The timetable could not be loaded or understood.</exception>
    Task<List<TimetableLesson>> FindLessonsAsync(string classCode, TimetableWeek week, string? subject, CancellationToken ct = default);

    /// <summary>The class's whole week including changes (substitutions, moves, removed lessons) and days off.</summary>
    /// <exception cref="InvalidOperationException">The timetable could not be loaded or understood.</exception>
    Task<TimetableWeekData> GetWeekAsync(string classCode, TimetableWeek week, CancellationToken ct = default);

    /// <summary>The classes offered by the public timetable, in the school's order.</summary>
    /// <exception cref="InvalidOperationException">The list could not be loaded.</exception>
    Task<List<BakalariClassOption>> GetClassesAsync(CancellationToken ct = default);
}

public class TimetableService : ITimetableService
{
    public const int MaxClassCodeLength = 20;

    private static readonly Regex DataRegex = new(@"const\s+timetableData\s*=\s*", RegexOptions.Compiled);
    // "Vyjmuto z rozvrhu (CHE, Zdražilová Hana)", "Přesun na 2.12., 11:35 (ANJ, Grmolenská Kamila)"
    private static readonly Regex RemovedSubjectRegex = new(@"\((\w{1,8}),", RegexOptions.Compiled);
    // "Přesun na 2.12., 11:35 (ANJ, ..." - where a moved-away lesson went.
    private static readonly Regex MovedToRegex = new(@"Přesun na\s*(\d{1,2})\.\s*(\d{1,2})\.,\s*(\d{1,2}):(\d{2})\s*\((\w{1,8}),", RegexOptions.Compiled);
    private static readonly Regex DayMonthRegex = new(@"(\d{1,2})\.\s*(\d{1,2})\.", RegexOptions.Compiled);
    private static readonly Regex ClassSelectRegex = new(@"<select[^>]*id=""selectedClass""[^>]*>(.*?)</select>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex OptionRegex = new(@"<option[^>]*value=""([^""]+)""[^>]*>(.*?)</option>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly string _baseUrl;

    public TimetableService(HttpClient http, IMemoryCache cache, IConfiguration config)
    {
        _http = http;
        _cache = cache;
        _baseUrl = (config["Timetable:BaseUrl"] ?? "https://bakalari.spssol.cz/bakaweb/Timetable/Public").TrimEnd('/');
    }

    /// <summary>Trims a class code and checks it is something we can put into the Bakaláři URL; null when it is not.</summary>
    public static string? CleanClassCode(string? code)
    {
        code = code?.Trim();
        return string.IsNullOrEmpty(code) || code.Length > MaxClassCodeLength || !code.All(char.IsAsciiLetterOrDigit) ? null : code;
    }

    public async Task<List<TimetableLesson>> FindLessonsAsync(string classCode, TimetableWeek week, string? subject, CancellationToken ct = default)
    {
        var data = await GetWeekAsync(classCode, week, ct);
        var lessons = data.Lessons.Where(l => l.Change is not (TimetableChange.Removed or TimetableChange.Cancelled));

        var term = subject?.Trim();
        return string.IsNullOrEmpty(term)
            ? lessons.ToList()
            : lessons.Where(l =>
                l.SubjectAbbrev.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                l.SubjectName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<TimetableWeekData> GetWeekAsync(string classCode, TimetableWeek week, CancellationToken ct = default)
    {
        var code = CleanClassCode(classCode) ?? throw new InvalidOperationException("Chybí nebo je neplatný kód třídy.");

        // The key carries the reference Monday so the cached week never outlives the week switch.
        var key = $"timetable:{code}:{week}:{ReferenceMonday(week):yyyyMMdd}";
        if (_cache.TryGetValue(key, out TimetableWeekData? data) && data is not null) return data;

        data = await LoadAsync(code, week, ct);
        _cache.Set(key, data, TimeSpan.FromMinutes(10));
        return data;
    }

    public async Task<List<BakalariClassOption>> GetClassesAsync(CancellationToken ct = default)
    {
        const string key = "timetable:classes";
        if (_cache.TryGetValue(key, out List<BakalariClassOption>? classes) && classes is not null) return classes;

        // Every class page carries the class picker, even for an unknown code; the bare start page does not.
        var html = await FetchAsync($"{_baseUrl}/Permanent/Class/X", ct);
        var select = ClassSelectRegex.Match(html);
        if (!select.Success) throw new InvalidOperationException("Seznam tříd má neočekávaný formát (Bakaláři se možná změnily).");

        classes = OptionRegex.Matches(select.Groups[1].Value)
            .Select(m => new BakalariClassOption(m.Groups[1].Value.Trim(), WebUtility.HtmlDecode(m.Groups[2].Value).Trim()))
            .Where(c => CleanClassCode(c.Code) != null && c.Name.Length > 0)
            .ToList();
        _cache.Set(key, classes, TimeSpan.FromHours(6));
        return classes;
    }

    private async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            return await _http.GetStringAsync(url, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Rozvrh se nepodařilo načíst z Bakalářů.", ex);
        }
    }

    private async Task<TimetableWeekData> LoadAsync(string classCode, TimetableWeek week, CancellationToken ct)
    {
        var html = await FetchAsync($"{_baseUrl}/{week}/Class/{Uri.EscapeDataString(classCode)}", ct);

        var m = DataRegex.Match(html);
        if (!m.Success) throw new InvalidOperationException("Rozvrh má neočekávaný formát (Bakaláři se možná změnily).");

        try
        {
            // The object is followed by more script, so read exactly one JSON value from where it starts.
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(html[(m.Index + m.Length)..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            return Parse(classCode, doc.RootElement, ReferenceMonday(week), week == TimetableWeek.Permanent);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException("Rozvrh má neočekávaný formát (Bakaláři se možná změnily).", ex);
        }
    }

    private static DateTime ReferenceMonday(TimetableWeek week)
    {
        var today = DateTime.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        // Bakaláři switch the "actual" week on the weekend, so Saturday/Sunday already show Monday ahead.
        if (today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) monday = monday.AddDays(7);
        return week == TimetableWeek.Next ? monday.AddDays(7) : monday;
    }

    private static readonly string[] DayAbbrevs = ["po", "út", "st", "čt", "pá", "so", "ne"];

    private static TimetableWeekData Parse(string classCode, JsonElement root, DateTime monday, bool permanent)
    {
        var hours = new List<TimetableHour>();
        if (root.TryGetProperty("Hours", out var hoursEl) && hoursEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var h in hoursEl.EnumerateArray())
            {
                if (TryTime(Str(h, "BeginTime"), out var b) && TryTime(Str(h, "EndTime"), out var e))
                    hours.Add(new TimetableHour(Str(h, "Caption") ?? "", b, e));
            }
        }

        var days = new List<TimetableDay>();
        foreach (var day in root.GetProperty("Days").EnumerateArray())
        {
            // The permanent timetable has no dates, only "po", "út", ...: put it on the current week.
            DateTime date;
            var dm = DayMonthRegex.Match(day.GetProperty("Date").GetString() ?? "");
            if (dm.Success)
                date = NearestDate(int.Parse(dm.Groups[1].Value), int.Parse(dm.Groups[2].Value), monday);
            else if (Array.IndexOf(DayAbbrevs, Str(day, "DayAbbrev")?.ToLowerInvariant()) is var idx and >= 0)
                date = monday.AddDays(idx);
            else
                continue;

            if (day.GetProperty("DayOff").GetBoolean())
            {
                days.Add(new TimetableDay(date, true, Str(day, "DayOffName"), [], []));
                continue;
            }

            var lessons = new List<TimetableLesson>();
            foreach (var hour in day.GetProperty("Hours").EnumerateArray())
            {
                if (!TryTime(Str(hour, "Begin"), out var begin) || !TryTime(Str(hour, "End"), out var end)) continue;
                var caption = hours.FirstOrDefault(h => h.Begin == begin)?.Caption;

                if (hour.TryGetProperty("Atoms", out var atoms) && atoms.ValueKind == JsonValueKind.Array)
                {
                    foreach (var atom in atoms.EnumerateArray())
                    {
                        var lesson = ParseAtom(atom, date + begin, date + end, caption);
                        if (lesson != null) lessons.Add(lesson);
                    }
                }

                // A whole hour can be struck out without atoms (e.g. the class is away).
                var hourInfo = Str(hour, "InfoAbsent") ?? Str(hour, "InfoRemoved") ?? Str(hour, "HourText");
                if (hourInfo != null && !lessons.Any(l => l.Start == date + begin))
                {
                    lessons.Add(new TimetableLesson(date + begin, date + end, "", Str(hour, "InfoAbsentName") ?? "", null, null, null, null,
                        Str(hour, "InfoRemoved") != null ? TimetableChange.Removed : TimetableChange.Cancelled, hourInfo, caption));
                }
            }

            days.Add(new TimetableDay(date, false, null,
                lessons.OrderBy(l => l.Start).ThenBy(l => l.Change is TimetableChange.Removed or TimetableChange.Cancelled ? 1 : 0)
                    .ThenBy(l => l.Group).ThenBy(l => l.Cycle).ToList(),
                ParseDayEvents(day, date)));
        }

        days = days.OrderBy(d => d.Date).ToList();
        InferMovedGroups(days);
        return new TimetableWeekData(classCode, hours, days, permanent);
    }

    // Bakaláři keep class events apart from the lessons, in the day's "Absences".
    private static List<TimetableDayEvent> ParseDayEvents(JsonElement day, DateTime date)
    {
        var events = new List<TimetableDayEvent>();
        if (!day.TryGetProperty("Absences", out var absences) || absences.ValueKind != JsonValueKind.Array) return events;

        foreach (var a in absences.EnumerateArray())
        {
            // Teachers' supervision duty shares the list; it is nothing for a class.
            if (a.TryGetProperty("IsSupervision", out var s) && s.ValueKind == JsonValueKind.True) continue;
            if (!TryTime(Str(a, "Begin"), out var begin) || !TryTime(Str(a, "End"), out var end)) continue;
            var shortName = Str(a, "Caption") ?? "";
            var name = CollapseSpaces(RemovedInfoFromTooltip(a) ?? shortName);
            if (name.Length > 0) events.Add(new TimetableDayEvent(name, shortName, date + begin, date + end));
        }
        return events.OrderBy(e => e.Start).ToList();
    }

    // A lesson moved away carries no group, so a "Přesun na ..." of group 2 would show to group 1 as well.
    // Take the group from the lesson it was moved to, when that lands in the same week.
    private static void InferMovedGroups(List<TimetableDay> days)
    {
        var all = days.SelectMany(d => d.Lessons).ToList();
        foreach (var day in days)
        {
            for (var i = 0; i < day.Lessons.Count; i++)
            {
                var l = day.Lessons[i];
                if (l.Change != TimetableChange.Removed || l.Group != null || l.ChangeInfo == null) continue;
                var m = MovedToRegex.Match(l.ChangeInfo);
                if (!m.Success) continue;
                var (d, mo, h, mi, abbrev) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                    int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), m.Groups[5].Value);
                var target = all.FirstOrDefault(t => t.Change == TimetableChange.Added && t.SubjectAbbrev == abbrev &&
                    t.Start.Day == d && t.Start.Month == mo && t.Start.Hour == h && t.Start.Minute == mi &&
                    t.Group != null && t.ChangeInfo?.Contains(l.Start.ToString("H:mm")) == true);
                if (target != null) day.Lessons[i] = l with { Group = target.Group, GroupFullName = target.GroupFullName };
            }
        }
    }

    private static TimetableLesson? ParseAtom(JsonElement atom, DateTime start, DateTime end, string? caption)
    {
        var type = Str(atom, "Type");
        var changeInfo = Str(atom, "ChangeInfo")?.Trim();
        var absentInfo = Str(atom, "AbsentInfo") ?? Str(atom, "AtomAbsenceText");
        var abbrev = Str(atom, "SubjectAbbrev");

        if (type != "atom" || string.IsNullOrEmpty(abbrev))
        {
            // "removed" (moved away / taken out) or "absent" (does not take place): only worth showing with a reason.
            var info = changeInfo ?? absentInfo ?? RemovedInfoFromTooltip(atom);
            if (info == null) return null;
            abbrev ??= RemovedSubjectRegex.Match(info) is { Success: true } sm ? sm.Groups[1].Value : "";
            return new TimetableLesson(start, end, abbrev, Str(atom, "SubjectText") ?? "", null, null, null, null,
                type == "removed" ? TimetableChange.Removed : TimetableChange.Cancelled, CollapseSpaces(info), caption);
        }

        var change = ChangeKind(atom, changeInfo, absentInfo);
        return new TimetableLesson(
            start, end, abbrev, Str(atom, "SubjectText") ?? abbrev,
            Str(atom, "TeacherFullname") ?? Str(atom, "Teacher"), Str(atom, "Room"),
            Str(atom, "GroupsNames"), Str(atom, "Theme"),
            change, change == TimetableChange.None ? null : CollapseSpaces(changeInfo ?? absentInfo ?? ""), caption,
            Str(atom, "GroupsFullNames"), Cycle(atom));
    }

    private static string? Cycle(JsonElement atom)
    {
        if (!atom.TryGetProperty("CycleAbbreviations", out var c) || c.ValueKind != JsonValueKind.Array) return null;
        var parts = c.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()).OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(",", parts);
    }

    private static TimetableChange ChangeKind(JsonElement atom, string? changeInfo, string? absentInfo)
    {
        // infoChangeCode is only in the tooltip JSON; the badge char is the fallback (S = suplování, N = nová/přesunutá).
        var code = TooltipValue(atom, "infoChangeCode");
        var badge = Str(atom, "BadgeChar");
        if (absentInfo != null || atom.TryGetProperty("HasAbsent", out var abs) && abs.ValueKind == JsonValueKind.True)
            return TimetableChange.Cancelled;
        return code switch
        {
            "Substitution" => TimetableChange.Substitution,
            "Added" => TimetableChange.Added,
            "NoChange" or null when badge is null or "" && changeInfo == null => TimetableChange.None,
            "NoChange" or null => badge switch
            {
                "S" => TimetableChange.Substitution,
                "N" => TimetableChange.Added,
                _ => TimetableChange.Changed
            },
            _ => TimetableChange.Changed
        };
    }

    private static string? RemovedInfoFromTooltip(JsonElement atom) =>
        TooltipValue(atom, "removedinfo") ?? TooltipValue(atom, "absentinfo") ?? TooltipValue(atom, "AbsentInfo");

    private static string? TooltipValue(JsonElement atom, string name)
    {
        if (Str(atom, "TooltipDetails") is not { } json) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Str(doc.RootElement, name);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string CollapseSpaces(string s) => Regex.Replace(s, @"\s{2,}", " ").Trim();

    private static bool TryTime(string? s, out TimeSpan t) =>
        TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out t);

    // The page has no year: take the one that puts the date closest to the week's Monday.
    private static DateTime NearestDate(int day, int month, DateTime monday) =>
        new[] { monday.Year - 1, monday.Year, monday.Year + 1 }
            .Where(y => day <= DateTime.DaysInMonth(y, month))
            .Select(y => new DateTime(y, month, day))
            .MinBy(d => Math.Abs((d - monday).TotalDays));

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
