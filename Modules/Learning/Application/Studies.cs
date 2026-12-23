using LogicMaple.Modules.Learning.Domain;

namespace LogicMaple.Modules.Learning.Application;

public sealed record StudyCommand(int Revision, int Edition, string Action, Guid? Lesson, string? Note,
    DateTimeOffset? Due, string? Zone);
public sealed record StudyCard(Guid Id, string Title, int Edition, int Latest, int Revision, int Completed,
    int Total, Guid Resume, DateTimeOffset? Due, string Zone);
public sealed record StudyView(StudyCard Card, CourseDraft Course, Guid[] Finished, Dictionary<Guid, string> Notes);
public sealed record ClassReport(Guid Product, string Title, int Edition, int Learners, int Finished, decimal Average, int[] Progress);
