namespace LogicMaple.Modules.Ingestion.Domain;

public enum Permission { Unknown, Granted, Revoked }

public static class Vocabulary
{
    public static readonly string[] Categories =
        ["institutions", "programmes", "admissions", "fees", "scholarships", "visa", "deadlines", "language", "fx"];
    public static readonly string[] Methods = ["api", "bulk-file", "permitted-page", "manual-import"];
}

// Rights and retrieval terms of one immutable source revision.
public sealed record SourceTerms(string Licence, string LicenceUrl, string Attribution, string[] AllowedUrls,
    int RequestsPerMinute, int Concurrency, string Method, string[] Languages, string[] Fields,
    string[] Categories, int[] Cycles, int RefreshHours, string EvidenceUrl, string EvidenceHash,
    bool RetainSnapshots = false, bool AllowBrowser = false, bool AllowAiExtraction = false)
{
    public bool Valid() =>
        Text(Licence, 200) && SafeUrl(LicenceUrl) && Text(Attribution, 500) &&
        List(AllowedUrls, 20, url => SafeUrl(url) && new Uri(url).Query.Length == 0) &&
        RequestsPerMinute is >= 1 and <= 60 && Concurrency is >= 1 and <= 4 && Vocabulary.Methods.Contains(Method) &&
        List(Languages, 20, l => l is { Length: 2 } && l.All(char.IsAsciiLetterLower)) &&
        List(Fields, 50, f => Text(f, 64)) &&
        List(Categories, Vocabulary.Categories.Length, Vocabulary.Categories.Contains) &&
        Cycles is { Length: > 0 and <= 10 } && Cycles.Distinct().Count() == Cycles.Length &&
        Cycles.All(c => c is >= 2000 and <= 2100) && RefreshHours is >= 1 and <= 8760 &&
        SafeUrl(EvidenceUrl) && Sha256(EvidenceHash) && (!AllowBrowser || Method == "permitted-page") &&
        (!AllowAiExtraction || RetainSnapshots);

    public bool Allows(string url)
    {
        if (!SafeUrl(url)) return false;
        var target = new Uri(url);
        // An encoded separator could hide a path that leaves the allowed prefix.
        if (target.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            target.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase)) return false;
        return AllowedUrls.Select(prefix => new Uri(prefix)).Any(prefix =>
            target.IdnHost == prefix.IdnHost &&
            (target.AbsolutePath == prefix.AbsolutePath ||
             target.AbsolutePath.StartsWith(prefix.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal)));
    }

    // Public HTTPS names only. Address and DNS checks at fetch time belong to the collector.
    public static bool SafeUrl(string? url) =>
        url is { Length: <= 2048 } && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') &&
        !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
        !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);

    public static bool Sha256(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);
    public static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;

    private static bool List(string[]? items, int max, Func<string, bool> valid) =>
        items is { Length: > 0 } && items.Length <= max && items.Distinct().Count() == items.Length && items.All(valid);
}

// Current rights state of a source. History lives in immutable revisions and decisions.
public sealed class Source
{
    public Guid Id { get; private set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Publisher { get; private set; } = "";
    public string Destination { get; private set; } = "";
    public Guid? InstitutionId { get; private set; }
    public Permission Permission { get; private set; }
    public bool Paused { get; private set; }
    public int LatestRevision { get; private set; }
    public int? ApprovedRevision { get; private set; }
    public int RejectedRevision { get; private set; }
    public int RevokedThrough { get; private set; }
    public DateOnly? ReviewBy { get; private set; }
    public DateTimeOffset? NextRun { get; private set; }
    public uint Version { get; private set; }

    private Source() { }

    public static Source? Register(Guid id, string code, string name, string publisher, string destination, Guid? institution) =>
        code is { Length: >= 3 and <= 64 } && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
        SourceTerms.Text(name, 200) && SourceTerms.Text(publisher, 200) &&
        destination is { Length: 2 } && destination.All(char.IsAsciiLetterUpper) && institution != Guid.Empty
            ? new() { Id = id, Code = code, Name = name.Trim(), Publisher = publisher.Trim(), Destination = destination, InstitutionId = institution }
            : null;

    public bool Verified(DateOnly today) =>
        Permission == Permission.Granted && !Paused && ApprovedRevision != null && ReviewBy >= today;

    public string State(DateOnly today) => Permission switch
    {
        Permission.Revoked when LatestRevision == RevokedThrough => "revoked",
        _ when Paused => "paused",
        Permission.Granted => ReviewBy >= today ? "verified" : "expired",
        _ => LatestRevision > 0 && RejectedRevision == LatestRevision ? "rejected" : "pending"
    };

    public int Revise() => ++LatestRevision;

    public bool Approve(int revision, DateOnly reviewBy, DateOnly today)
    {
        if (revision != LatestRevision || revision <= RevokedThrough || revision == RejectedRevision ||
            reviewBy <= today || reviewBy > today.AddDays(366)) return false;
        (Permission, ApprovedRevision, ReviewBy, NextRun) = (Permission.Granted, revision, reviewBy, null);
        return true;
    }

    public bool Reject(int revision)
    {
        if (revision != LatestRevision || revision == ApprovedRevision || revision == RejectedRevision) return false;
        RejectedRevision = revision;
        return true;
    }

    public bool Revoke()
    {
        if (RevokedThrough == LatestRevision) return false;
        (Permission, ApprovedRevision, ReviewBy, NextRun, RevokedThrough) =
            (Permission.Revoked, null, null, null, LatestRevision);
        return true;
    }

    public bool Pause()
    {
        if (Paused) return false;
        (Paused, NextRun) = (true, null);
        return true;
    }

    // Resuming never restores a schedule. An operator has to request one again.
    public bool Resume()
    {
        if (!Paused) return false;
        Paused = false;
        return true;
    }

    public string? CollectionRefusal(SourceTerms? approved, DateOnly today)
    {
        if (Permission == Permission.Revoked) return "revoked";
        if (Paused) return "paused";
        if (Permission != Permission.Granted || approved == null) return "unknown-permission";
        if (!Verified(today)) return "expired";
        return approved.Method == "manual-import" ? "manual-only" : null;
    }

    public string? Schedule(SourceTerms? approved, DateTimeOffset now)
    {
        var refusal = CollectionRefusal(approved, DateOnly.FromDateTime(now.UtcDateTime));
        if (refusal == null) NextRun = now;
        return refusal;
    }

    public void Unschedule() => NextRun = null;
}
