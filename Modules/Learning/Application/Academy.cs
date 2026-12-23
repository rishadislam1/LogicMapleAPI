using LogicMaple.Modules.Learning.Domain;

namespace LogicMaple.Modules.Learning.Application;

public sealed record TeacherProfile(Guid Id, string Name, string Bio, bool Active, int Revision);
public sealed record AcademyActor(Guid Id, bool Admin, bool Instructor);
public sealed record CourseAsset(Guid Id, string Label, string Kind);
public interface ICourseMedia
{
    Task<Guid[]> Owned(Guid member, CancellationToken ct);
    Task<int?> Purchased(Guid member, Guid product, CancellationToken ct);
    Task<CourseAsset[]> Choices(Guid product, CancellationToken ct);
    Task<bool> HasAccess(Guid member, Guid product, CancellationToken ct);
}
public sealed record CourseChange(int Expected, string Action, CourseDraft Draft, DateTimeOffset? Release, string Feedback);
public sealed record CourseVersion(Guid Id, string Title, int Revision, string State, DateTimeOffset Written, DateTimeOffset? Release, string Feedback);
public sealed record CourseWorkspace(bool Admin, TeacherProfile[] Teachers, CourseVersion[] Versions);
public sealed record CourseOutline(string Title, string[] Lessons);
public sealed record CourseOffer(Guid Id, int Edition, string Teacher, string Bio, string Title, string Summary, string Subject,
    string Language, string Level, string[] Outcomes, string[] Prerequisites, CourseFaq[] Faq, CoursePrice[] Prices,
    Guid? Preview, CourseOutline[] Outline, Guid[] Includes, int Minutes, int Rank);
public sealed record WishlistChange(Guid Id, bool Save);
public sealed class StaleCourse : Exception;
