using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Publishing.Domain;

public sealed record ArticleAuthor(string Name, string Bio);
public sealed record ArticleBlock(string Kind, string Text, string? Label, Uri? Url);
public sealed record ArticleContent(string Language, string Slug, string Title, string Summary, ArticleAuthor Author,
    string Topic, string Tags, string Series, ArticleBlock[] Blocks)
{
    public int ReadMinutes => Math.Max(1, (int)Math.Ceiling(Blocks.Sum(b =>
        b.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length) / 200d));

    public void Validate(bool complete)
    {
        static void Text(string? value, int limit, bool required)
        {
            if (value == null || value.Length > limit || required && string.IsNullOrWhiteSpace(value) ||
                value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) || value.Contains('<') || value.Contains('>'))
                throw new ArgumentException("Use plain text without markup and fill all required fields before review.");
        }
        if (Language is not ("en" or "bn") || Slug == null || Slug.Length > 120 ||
            complete && !Regex.IsMatch(Slug, @"\A[\p{Ll}\p{Lo}\p{Nd}][\p{Ll}\p{Lo}\p{M}\p{Nd}-]*\z") ||
            Author == null || Blocks == null || Blocks.Length > 100 || complete && Blocks.Length == 0)
            throw new ArgumentException("Check the language, lowercase slug, author and blocks.");
        Text(Slug, 120, complete);
        Text(Title, 180, complete);
        Text(Summary, 500, complete);
        Text(Author.Name, 100, complete);
        Text(Author.Bio, 1000, complete);
        Text(Topic, 100, complete);
        Text(Tags, 500, false);
        Text(Series, 150, false);
        foreach (var block in Blocks)
        {
            if (block == null || block.Kind is not ("paragraph" or "heading" or "callout" or "code" or "math" or "table" or "citation" or "related"))
                throw new ArgumentException("Unsupported article block.");
            var link = block.Kind is "citation" or "related";
            if (block.Url != null && (!link || block.Url is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 }
                || block.Url.AbsoluteUri.Length > 2048) || complete && link && block.Url == null)
                throw new ArgumentException("Use HTTPS citations and related links.");
            Text(block.Label ?? "", 250, complete && block.Kind is "table" or "math");
            if (block.Kind == "code")
            {
                if (block.Text == null || block.Text.Length > 12000 || complete && string.IsNullOrWhiteSpace(block.Text))
                    throw new ArgumentException("Check code length.");
            }
            else Text(block.Text, 12000, complete);
            if (complete && block.Kind == "table")
            {
                var rows = block.Text.Trim().Split('\n');
                var columns = rows[0].Split('|');
                if (rows.Length < 2 || columns.Length < 2 || columns.Any(string.IsNullOrWhiteSpace) ||
                    rows.Any(r => r.Split('|').Length != columns.Length))
                    throw new ArgumentException("Use a header and equal-width pipe-separated rows.");
            }
        }
    }
}
