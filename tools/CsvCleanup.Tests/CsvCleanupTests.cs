using System.Text;
using LogicMaple.Tools.CsvCleanup;
using Xunit;

namespace LogicMaple.Tools.CsvCleanup.Tests;

public sealed class CsvCleanupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lm csv ü ").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string At(string name) => Path.Combine(_folder, name);

    private string Input(string text, string name = "in.csv")
    {
        File.WriteAllText(At(name), text, new UTF8Encoding(false));
        return At(name);
    }

    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = Cli.Run(args, output, error, () => null);
        return (code, output.ToString(), error.ToString());
    }

    private static string Sample => Path.Combine(AppContext.BaseDirectory, "samples", "customers.csv");

    [Fact]
    public void SampleIsDeterministicCountedAndLeavesTheOriginal()
    {
        var before = File.ReadAllBytes(Sample);
        var first = Run(Sample, "--key", "email", "--ignore-case", "--output", At("a.csv"), "--report", At("a.json"));
        var second = Run(Sample, "--key", "email", "--ignore-case", "--output", At("b.csv"), "--report", At("b.json"));

        Assert.Equal(Cli.Ok, first.Code);
        Assert.Equal(first.Output, second.Output);
        Assert.Equal(File.ReadAllBytes(At("a.csv")), File.ReadAllBytes(At("b.csv")));
        Assert.Equal(first.Output, File.ReadAllText(At("a.json")));
        Assert.Equal(before, File.ReadAllBytes(Sample));
        Assert.Contains("\"inputRows\": 4", first.Output);
        Assert.Contains("\"outputRows\": 3", first.Output);
        Assert.Contains("\"duplicatesRemoved\": 1", first.Output);
        Assert.Contains("\"neutralizedCells\": 1", first.Output);
        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), File.ReadAllBytes(At("a.csv"))[..3]);
        Assert.Equal(
            "name,email,city,note\r\nAda Example,ada@example.test,Dhaka,\"Likes quoted, commas\"\r\n" +
            "Bo Sample,bo@example.test,München,\"'=HYPERLINK(\"\"x\"\")\"\r\nChi Demo,chi@example.test,ঢাকা,-42\r\n",
            File.ReadAllText(At("a.csv")));
    }

    [Fact]
    public void MapsRenamesKeysAndPreviewsWithoutWriting()
    {
        var input = Input("\uFEFFid,Name,extra\n1,\"a,b\",x\n2,\"a,b\",y\n3,,z\n4,,w\n");
        var result = Run(input, "--map", "Name=Full name", "--map", "id=ID", "--key", "Full name", "--dry-run");

        Assert.Equal(Cli.Ok, result.Code);
        Assert.Contains("\"duplicateOfLine\": 2", result.Output);
        Assert.Contains("\"emptyKeyRows\": 2", result.Output);
        Assert.Contains("\"outputRows\": 3", result.Output);
        Assert.Single(Directory.GetFiles(_folder));

        var kept = Run(input, "--map", "Name=Full name", "--keep-duplicates", "--output", At("o.csv"));
        Assert.Equal(Cli.Ok, kept.Code);
        Assert.StartsWith("Full name\r\n\"a,b\"\r\n\"a,b\"\r\n\"\"\r\n\"\"\r\n", File.ReadAllText(At("o.csv")));
        Assert.Equal(4, Csv.Parse(File.ReadAllText(At("o.csv")).TrimStart('\uFEFF')).Count - 1);
    }

    [Theory]
    [InlineData("a,b\n\"open,1\n")]
    [InlineData("a,b\nx\"y,1\n")]
    [InlineData("a,b\n\"x\"y,1\n")]
    [InlineData("a,b\n1\n")]
    [InlineData("a,b\n1,2,3\n")]
    [InlineData("a,a\n1,2\n")]
    [InlineData("a,\n1,2\n")]
    [InlineData("a,b\n1,\0\n")]
    [InlineData("")]
    public void MalformedInputWritesNothing(string text)
    {
        var result = Run(Input(text), "--output", At("out.csv"), "--report", At("out.json"));

        Assert.Equal(Cli.InvalidInput, result.Code);
        Assert.Contains("\"status\": \"invalid\"", result.Output);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void InvalidUtf8AndUnknownColumnsAreRejected()
    {
        File.WriteAllBytes(At("bad.csv"), [(byte)'a', (byte)'\n', 0xFF, (byte)'\n']);
        Assert.Equal(Cli.InvalidInput, Run(At("bad.csv"), "--dry-run").Code);
        Assert.Equal(Cli.InvalidInput, Run(Input("a\n1\n"), "--key", "missing", "--dry-run").Code);
        Assert.Equal(Cli.InvalidInput, Run(Input("a\n1\n"), "--map", "missing=b", "--dry-run").Code);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+cmd|x", "'+cmd|x")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("＝1", "'＝1")]
    [InlineData("-42.5", "-42.5")]
    [InlineData("+8801700000000", "+8801700000000")]
    [InlineData("plain", "plain")]
    public void FormulasAreNeutralized(string value, string expected) =>
        Assert.Equal(expected, Cleaner.Neutralize(value));

    [Fact]
    public void NothingIsOverwritten()
    {
        var input = Input("a\n1\n");
        File.WriteAllText(At("keep.csv"), "keep");

        Assert.Equal(Cli.UnsafeTarget, Run(input, "--output", At("keep.csv")).Code);
        Assert.Equal(Cli.UnsafeTarget, Run(input, "--output", input).Code);
        Assert.Equal(Cli.UnsafeTarget, Run(input, "--output", At("new.csv"), "--report", At("keep.csv")).Code);
        Assert.Equal(Cli.UnsafeTarget, Run(input, "--output", At("same"), "--report", At("same")).Code);
        Assert.Equal("keep", File.ReadAllText(At("keep.csv")));
        Assert.Equal("a\n1\n", File.ReadAllText(input));
        Assert.False(File.Exists(At("new.csv")));
        Assert.Throws<IOException>(() => SafeExport.Write((At("keep.csv"), stream => stream.WriteByte(1))));
        Assert.Equal("keep", File.ReadAllText(At("keep.csv")));
    }

    [Fact]
    public void FailedWriteLeavesNoPartialOrTemporaryFile()
    {
        Assert.Throws<IOException>(() => SafeExport.Write(
            (At("first.csv"), stream => stream.WriteByte(1)),
            (At("second.json"), stream =>
            {
                stream.WriteByte(1);
                throw new IOException("disk full");
            }
        )));
        Assert.Empty(Directory.GetFiles(_folder));

        var input = Input("a\n1\n");
        var missing = Path.Combine(_folder, "missing", "out.csv");
        Assert.Equal(Cli.IoFailure, Run(input, "--output", At("ok.csv"), "--report", missing).Code);
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal(Cli.IoFailure, Run(At("absent.csv"), "--dry-run").Code);
    }

    [Theory]
    [InlineData]
    [InlineData("in.csv")]
    [InlineData("in.csv", "--dry-run", "--output", "x.csv")]
    [InlineData("in.csv", "--map", "a", "--dry-run")]
    [InlineData("in.csv", "--output")]
    public void BadArgumentsAreUsageErrors(params string[] args) => Assert.Equal(Cli.Usage, Run(args).Code);
}
