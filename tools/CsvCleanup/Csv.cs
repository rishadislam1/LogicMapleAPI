using System.Text;

namespace LogicMaple.Tools.CsvCleanup;

public sealed record CsvRecord(int Line, IReadOnlyList<string> Fields);

public sealed class CsvFormatException(int line, string message) : Exception(message)
{
    public int Line { get; } = line;
}

/// <summary>Strict RFC 4180 reader and writer. Anything ambiguous is rejected, never guessed.</summary>
public static class Csv
{
    public static string Decode(byte[] bytes)
    {
        var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            throw new CsvFormatException(1, "The file is not valid UTF-8. Save it as UTF-8 and try again.");
        }
    }

    public static List<CsvRecord> Parse(string text)
    {
        var records = new List<CsvRecord>();
        var fields = new List<string>();
        var field = new StringBuilder();
        int line = 1, start = 1;
        bool quoted = false, closed = false;

        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
            closed = false;
        }

        void EndRecord()
        {
            // A blank line is not a record.
            if (fields.Count > 0 || field.Length > 0 || closed)
            {
                EndField();
                records.Add(new(start, fields.ToArray()));
                fields.Clear();
            }
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\0') throw new CsvFormatException(line, "The file contains a NUL character.");
            if (quoted)
            {
                if (c != '"')
                {
                    if (c == '\n') line++;
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                    closed = true;
                }
            }
            else if (c == ',') EndField();
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRecord();
                line++;
                start = line;
            }
            else if (closed) throw new CsvFormatException(line, "Text follows a closing quote.");
            else if (c != '"') field.Append(c);
            else if (field.Length > 0) throw new CsvFormatException(line, "A quote appears inside an unquoted field.");
            else quoted = true;
        }

        if (quoted) throw new CsvFormatException(start, "A quoted field is never closed.");
        EndRecord();
        return records;
    }

    public static string Write(IEnumerable<IReadOnlyList<string>> rows)
    {
        var output = new StringBuilder();
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Count; i++)
            {
                if (i > 0) output.Append(',');
                var value = row[i];
                // A lone empty field is quoted so it does not read back as a blank line.
                if (value.AsSpan().IndexOfAny(",\"\r\n") >= 0 || row.Count == 1 && value.Length == 0)
                    output.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
                else
                    output.Append(value);
            }
            output.Append("\r\n");
        }
        return output.ToString();
    }
}
