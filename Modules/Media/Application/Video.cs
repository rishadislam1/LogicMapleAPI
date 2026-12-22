using System.Globalization;
using System.Text;

namespace LogicMaple.Modules.Media.Application;

public sealed record Cue(int Start, int End, string Text);
public sealed record VideoChapter(int Second, string Title);
public sealed record OwnedVideo(string Title, int Size, Guid? Product, string Language, int PosterSecond,
    Cue[] Captions, VideoChapter[] Chapters, bool RightsConfirmed)
{
    public void Validate()
    {
        static bool Bad(string? text, int limit) => string.IsNullOrWhiteSpace(text) || text.Length > limit ||
            text.Any(char.IsControl) || text.Contains('<') || text.Contains("-->");
        if (!RightsConfirmed || Bad(Title, 160) || Size is < 12 or > 67108864 || Product == Guid.Empty ||
            Language is not ("en" or "bn") || PosterSecond is < 0 or >= 600 ||
            Captions is not { Length: > 0 and <= 2000 } || Chapters is not { Length: > 0 and <= 100 })
            throw new ArgumentException("Invalid video");
        var end = 0;
        foreach (var cue in Captions)
        {
            if (cue == null || cue.Start < end || cue.End <= cue.Start || cue.End > 600 || Bad(cue.Text, 300))
                throw new ArgumentException("Invalid caption");
            end = cue.End;
        }
        var last = -1;
        foreach (var chapter in Chapters)
        {
            if (chapter == null || chapter.Second <= last || chapter.Second >= 600 || Bad(chapter.Title, 120))
                throw new ArgumentException("Invalid chapter");
            last = chapter.Second;
        }
    }

    public byte[] Vtt()
    {
        static string Stamp(int s) => TimeSpan.FromSeconds(s).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
        return Encoding.UTF8.GetBytes("WEBVTT\n\n" + string.Join("\n\n", Captions.Select(c =>
            $"{Stamp(c.Start)} --> {Stamp(c.End)}\n{c.Text.Replace("&", "&amp;")}")) + "\n");
    }
}
public sealed record VideoStatus(Guid Id, int Offset, int Size, string State, int Attempts);
public sealed record VideoChunk(int Offset, byte[] Bytes);
public sealed record VideoNote(int Second, string Text);
public sealed record WatchState(int Revision, double Seconds, VideoNote[] Notes);
public interface IVideoEncoder
{
    Task<Dictionary<string, byte[]>> Encode(byte[] source, int poster, CancellationToken ct);
}
