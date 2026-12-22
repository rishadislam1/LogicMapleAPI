using System.Text.Json;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

public sealed class ReadingStore(PublishingDb db, TimeProvider clock)
{
    static ReadingState View(Guid owner, ReadingRow? row) => new(owner, row?.Revision ?? 0,
        row == null ? new ReadingLibrary(0, []) : JsonSerializer.Deserialize<ReadingLibrary>(row.Payload)!);

    public async Task<ReadingState> Get(Guid owner, CancellationToken ct) =>
        View(owner, await db.Set<ReadingRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Owner == owner, ct));

    public async Task<ReadingState> Save(Guid owner, ReadingChange command, CancellationToken ct)
    {
        var row = await db.Set<ReadingRow>().SingleOrDefaultAsync(x => x.Owner == owner, ct);
        var state = command.Execute(View(owner, row), clock.GetUtcNow());
        var payload = JsonSerializer.Serialize(state.Library);
        if (payload.Length > 4000000) throw new ArgumentException("Library full");
        var next = new ReadingRow(owner, state.Revision, payload);
        if (row == null) db.Add(next);
        else db.Entry(row).CurrentValues.SetValues(next);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new RevisionConflict(); }
        return state;
    }

    // Only the original LogicMaple-authored CSV tutorial has redistribution clearance.
    public async Task<string> Download(Guid page, CancellationToken ct)
    {
        var seed = Guid.Parse("27000000-0000-4000-8000-000000000000");
        var payload = await db.Set<TutorialRow>().Where(x => x.Id == seed && x.Revision == 1)
            .Select(x => x.Live).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        var lesson = JsonSerializer.Deserialize<Tutorial>(payload)!.Release().Parts
            .SelectMany(p => p.Chapters).SelectMany(c => c.Pages).SingleOrDefault(p => p.Id == page)
            ?? throw new KeyNotFoundException();
        return string.Join("\n\n", lesson.Title, lesson.Text, lesson.Example, lesson.Glossary, lesson.Exercise,
            lesson.Checkpoint, lesson.Answer, lesson.Download);
    }
}
