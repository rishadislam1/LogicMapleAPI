namespace LogicMaple.Modules.Admissions.Domain;

public sealed record CalendarRound(string Title, string Country, int Cycle, string Round, string Status,
    DateOnly? Opens, DateOnly? Closes, TimeOnly? Hour, int? OffsetMinutes, string Zone,
    string Wording, Uri Source, DateOnly CheckedOn, string? Excerpt, string? Licence, string Action)
{
    public DateTimeOffset? Validate(DateOnly today)
    {
        if (new[] { Title, Round, Zone, Wording, Action }.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 500) ||
            Country is not { Length: 2 } || Country.Any(c => !char.IsAsciiLetterUpper(c)) ||
            Source is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } || Source.AbsoluteUri.Length > 2048 ||
            CheckedOn > today || CheckedOn.Year < 2000 || Cycle is < 2000 or > 2200 ||
            Status is not ("confirmed" or "estimated" or "unannounced" or "cancelled") ||
            (Status == "unannounced") != (Closes is null) || Opens > Closes ||
            Closes is { } day && day.Year != Cycle || Hour != null && Closes == null ||
            Hour == null && OffsetMinutes != null || OffsetMinutes is < -840 or > 840 ||
            Excerpt?.Length > 500 || Licence?.Length > 500 ||
            !string.IsNullOrEmpty(Excerpt) && string.IsNullOrWhiteSpace(Licence) ||
            !TimeZoneInfo.TryConvertIanaIdToWindowsId(Zone, out _))
            throw new ArgumentException("Check cycle (closing year), dates, source, licence and IANA zone.");
        return Hour is { } time && Closes is { } date
            ? Deadline.Fixed(date.ToDateTime(time), Zone, OffsetMinutes is int m ? TimeSpan.FromMinutes(m) : null, Wording).CutoffUtc
            : null;
    }
}
