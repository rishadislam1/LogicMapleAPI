using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Publishing.Domain;

public sealed record HubChannel(Guid Id, string Name, bool Visible);
public sealed record HubVideo(Guid Id, Guid Channel, string Title, string Category, string Topic,
    int Seconds, DateOnly Released, Guid Poster, Guid? Asset, string? Youtube, bool Visible, bool Rights, bool Broken, Guid? Stream = null);
public sealed record HubPlaylist(Guid Id, string Name, bool Visible, Guid[] Videos);
public sealed record HubCatalogue(HubChannel[] Channels, HubVideo[] Videos, HubPlaylist[] Playlists)
{
    public void Validate()
    {
        if (Channels is not { Length: <= 200 } || Videos is not { Length: <= 500 } || Playlists is not { Length: <= 200 })
            throw new ArgumentException("Catalogue limits exceeded");
        var ids = new HashSet<Guid>();
        static bool Invalid(string? value) => string.IsNullOrWhiteSpace(value) || value.Length > 140 || value.Any(char.IsControl);
        bool Duplicate(Guid id) => id == Guid.Empty || !ids.Add(id);
        foreach (var channel in Channels)
            if (channel == null || Duplicate(channel.Id) || Invalid(channel.Name)) throw new ArgumentException("Invalid channel");
        foreach (var video in Videos)
            if (video == null || Duplicate(video.Id) || !Channels.Any(x => x.Id == video.Channel) ||
                Invalid(video.Title) || Invalid(video.Category) || Invalid(video.Topic) || video.Seconds is < 1 or > 86400 ||
                video.Released == default || video.Poster == Guid.Empty || video.Asset == Guid.Empty ||
                video.Stream == Guid.Empty ||
                (video.Asset.HasValue ? 1 : 0) + (video.Stream.HasValue ? 1 : 0) + (video.Youtube != null ? 1 : 0) != 1 ||
                video.Youtube != null && !Regex.IsMatch(video.Youtube, @"\A[A-Za-z0-9_-]{11}\z"))
                throw new ArgumentException("Invalid video or source");
        foreach (var list in Playlists)
            if (list == null || Duplicate(list.Id) || Invalid(list.Name) || list.Videos is not { Length: <= 500 } ||
                list.Videos.Distinct().Count() != list.Videos.Length || list.Videos.Any(id => !Videos.Any(x => x.Id == id)))
                throw new ArgumentException("Invalid playlist");
    }

    public HubCatalogue Public(DateOnly today)
    {
        var channels = Channels.Where(c => c.Visible).ToArray();
        var videos = Videos.Where(v => v.Visible && v.Rights && !v.Broken && v.Released <= today &&
            channels.Any(c => c.Id == v.Channel)).ToArray();
        var ids = videos.Select(v => v.Id).ToHashSet();
        return new(channels, videos, Playlists.Where(p => p.Visible)
            .Select(p => p with { Videos = p.Videos.Where(ids.Contains).ToArray() }).ToArray());
    }
}

public sealed record HubReaction(Guid Video, string Value);
public sealed record HubPreferences(bool HistoryEnabled, Guid[] History, Guid[] Later, Guid[] Following, HubReaction[] Reactions)
{
    public HubPreferences Change(string action, Guid id, HubCatalogue catalogue)
    {
        static Guid[] Toggle(Guid[] values, Guid key) => values.Contains(key)
            ? values.Where(x => x != key).ToArray() : [key, .. values.Take(499)];
        if (action is "enable" or "disable") return this with
        {
            HistoryEnabled = action == "enable",
            History = action == "disable" ? [] : History
        };
        if (action == "follow" && catalogue.Channels.Any(x => x.Id == id))
            return this with { Following = Toggle(Following, id) };
        if (!catalogue.Videos.Any(x => x.Id == id)) throw new KeyNotFoundException();
        return action switch
        {
            "later" => this with { Later = Toggle(Later, id) },
            "watch" when HistoryEnabled => this with { History = [id, .. History.Where(x => x != id).Take(99)] },
            "watch" => this,
            "like" or "dislike" or "undo" => this with
            {
                Reactions = Reactions.Where(x => x.Video != id).Take(499)
                    .Concat(action == "undo" ? [] : new[] { new HubReaction(id, action) }).ToArray()
            },
            _ => throw new ArgumentException("Invalid action")
        };
    }
}
