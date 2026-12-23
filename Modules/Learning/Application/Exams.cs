using LogicMaple.Modules.Learning.Domain;

namespace LogicMaple.Modules.Learning.Application;

public sealed record ExamTarget(Guid Product, int Edition, Guid Lesson);
public sealed record PublishExam(ExamTarget Target, ExamBank Bank);
public sealed record ExamChange(ExamTarget Target, string Action, int Number, int Revision, string[][] Answers, string Assignment);
public sealed record ExamItem(string Prompt, string Kind, string[] Choices, string? Explanation);
public sealed record ExamView(int Limit, int Minutes, int Pass, string Rubric, int Number, int Revision,
    DateTimeOffset? Until, string State, ExamItem[] Questions, string[][] Answers, string Assignment, int? Score, string Feedback);
public sealed record MarkExam(ExamTarget Target, Guid Member, int Number, bool Accept, string Feedback);
public sealed record ReviewItem(ExamTarget Target, Guid Member, int Number, string Assignment, string Rubric);
public sealed record CertificateAction(Guid Product, int Edition, Guid Member, string Action);
public sealed record CertificateView(Guid Token, string Title, int Edition, DateTimeOffset Issued, bool Shared, bool Revoked);
public sealed record Verification(string Status, string? Title, DateTimeOffset? Issued);
public sealed record Candidate(Guid Member, Guid Product, string Title, int Edition, CertificateView? Certificate);
public sealed record ExamDesk(bool Admin, PublishExam[] Banks, ReviewItem[] Reviews, Candidate[] Candidates);
