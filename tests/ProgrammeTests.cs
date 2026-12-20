using System;
using System.Linq;
using LogicMaple.Contracts;
using LogicMaple.Modules.Admissions.Domain;
using Xunit;

namespace LogicMaple.Tests;

public sealed class ProgrammeTests
{
    private static readonly Guid Institution = Guid.NewGuid();
    private static readonly ApplicantCategory NonEu = new("non-eu", "Non-EU");
    private static readonly ApplicantCategory Eu = new("eu", "EU");
    private static readonly Evidence Source = new(new("https://university.example.test/admissions"), new(2026, 1, 1));

    private static ProgrammeVersion Programme(Guid department, RuleKind rule, decimal minimum, decimal fee,
        params Intake[] intakes) => new(new UniversityProgrammeId(Guid.NewGuid()), Institution, department, 1,
        "Synthetic integrated programme", 2026, DegreeLevel.Integrated, Modality.OnCampus, 60, "en",
        new(300, "ECTS"), new("061", "Computing"), Source, [],
        [new("Tuition", fee, "EUR", "academic-year", NonEu, Source),
         new("Registration", 25, "EUR", "once", Eu, Source)],
        [new(rule, new(department, NonEu.Code), minimum,
             rule == RuleKind.Ielts ? "IELTS" : "TOEFL iBT", "Department policy", Source,
             rule == RuleKind.Ielts ? new(null, null, 6, null) : null)], [], intakes);

    private static ApplicationRound Call(string name, Deadline deadline, ApplicantCategory category) =>
        new(Guid.NewGuid(), name, category, Source.OfficialSource, deadline, Source);

    [Fact]
    public void DepartmentsKeepConflictingEnglishRulesAndNonEuFeesSeparate()
    {
        var engineering = Programme(Guid.NewGuid(), RuleKind.Ielts, 7m, 14000m);
        var science = Programme(Guid.NewGuid(), RuleKind.Toefl, 92m, 9200m);
        var engineeringScope = new ApplicantScope(engineering.DepartmentId, NonEu.Code);
        var scienceScope = new ApplicantScope(science.DepartmentId, NonEu.Code);

        var english = Assert.Single(engineering.RulesFor(engineeringScope));
        Assert.Equal(RuleKind.Ielts, english.Kind);
        Assert.Equal(6m, english.Bands!.Writing);
        Assert.Equal(RuleKind.Toefl, Assert.Single(science.RulesFor(scienceScope)).Kind);
        Assert.Empty(engineering.RulesFor(scienceScope));
        Assert.Empty(science.RulesFor(scienceScope with { Category = Eu.Code }));
        Assert.Equal(14000m, Assert.Single(engineering.FeesFor(NonEu.Code)).Amount);
        Assert.Equal(9200m, Assert.Single(science.FeesFor(NonEu.Code)).Amount);
        Assert.Empty(science.FeesFor("unknown"));
    }

    [Fact]
    public void MultipleCallsAndRollingDeadlinesIgnoreSupersededIntake()
    {
        var deadline = Deadline.Fixed(new(2026, 6, 1, 17, 0, 0), "Europe/Paris", null, "1 June at 17:00");
        var first = Call("First call", deadline, NonEu);
        var rolling = Call("Rolling call", Deadline.RollingUntilClosed("Until places fill"), NonEu);
        var current = new Intake(Guid.NewGuid(), "Current", [first, rolling, Call("EU call", deadline, Eu)]);
        var prior = new Intake(Guid.NewGuid(), "Previous", [rolling with { Id = Guid.NewGuid() }], current.Id);

        var version = Programme(Guid.NewGuid(), RuleKind.Ielts, 6.5m, 11000m, current, prior);
        Assert.Equal(2, version.Intakes.Count);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 15, 0, 0, TimeSpan.Zero), deadline.CutoffUtc);
        Assert.Equal(2, current.OpenCalls(NonEu.Code, deadline.CutoffUtc!.Value).Count());
        Assert.Equal(rolling.Id, Assert.Single(current.OpenCalls(NonEu.Code, deadline.CutoffUtc.Value.AddSeconds(1))).Id);
        Assert.Null(rolling.Deadline.CutoffUtc);
        Assert.Empty(prior.OpenCalls(NonEu.Code, deadline.CutoffUtc.Value));
        Assert.Throws<ArgumentException>(() => Programme(Guid.NewGuid(), RuleKind.Ielts, 6m, 1m, prior));
    }

    [Fact]
    public void RejectsUnresolvableDeadlinesAndInvalidBands()
    {
        Assert.Throws<ArgumentException>(() => Deadline.Fixed(new(2026, 3, 29, 2, 30, 0), "Europe/Paris", null, "Gap"));
        Assert.Throws<ArgumentException>(() => Deadline.Fixed(new(2026, 10, 25, 2, 30, 0), "Europe/Paris", null, "Ambiguous"));
        var resolved = Deadline.Fixed(new(2026, 10, 25, 2, 30, 0), "Europe/Paris", TimeSpan.FromHours(1), "02:30 CET");
        Assert.Equal(1, resolved.CutoffUtc!.Value.Hour);
        Assert.Throws<ArgumentException>(() => Programme(Guid.NewGuid(), RuleKind.Ielts, 7.3m, 5000m));
        Assert.Throws<ArgumentException>(() => Programme(Guid.NewGuid(), RuleKind.Ielts, 6m, -1m));
    }
}
