using System.Net;
using System.Text;
using LogicMaple.Tools.CsvCleanup;
using Xunit;

namespace LogicMaple.Tools.CsvCleanup.Tests;

public sealed class LicenceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lm licence ").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Server : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public bool Down;
        public readonly List<string> Bodies = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down) throw new HttpRequestException("down");
            Bodies.Add(request.RequestUri!.AbsolutePath + " " + request.Content!.ReadAsStringAsync(ct).Result);
            return new(Status) { Content = new StringContent("{\"token\":\"device-token\",\"tool\":\"csv-cleanup\",\"seats\":1}", Encoding.UTF8, "application/json") };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Send(request, ct));
    }

    [Fact]
    public void ExportNeedsAConfirmedLicenceAndOutagesGrantNothing()
    {
        var server = new Server();
        var licence = new Licence(new HttpClient(server), Path.Combine(_folder, "licence.json"));
        var input = Path.Combine(_folder, "in.csv");
        File.WriteAllText(input, "a\n1\n");
        int Export(string name, params string[] extra) => Cli.Run([input, .. extra.Length > 0 ? extra : ["--output", Path.Combine(_folder, name)]],
            TextWriter.Null, TextWriter.Null, licence.Check);

        Assert.Equal(Cli.NotLicensed, Export("none.csv"));
        Assert.Equal(Cli.Ok, Export("", "--dry-run"));
        Assert.Null(licence.Activate("https://licences.example.test", "0123456789ABCDEF", "Test"));
        Assert.Null(licence.Check());
        Assert.Equal(Cli.Ok, Export("yes.csv"));
        Assert.Contains("/v1/licensing/device/check", server.Bodies[^1]);

        server.Down = true;
        Assert.Equal(Cli.NotLicensed, Export("down.csv"));
        server.Down = false;
        server.Status = HttpStatusCode.Forbidden;
        Assert.Equal(Cli.NotLicensed, Export("refunded.csv"));
        Assert.NotNull(licence.Deactivate());
        server.Status = HttpStatusCode.OK;
        Assert.Null(licence.Deactivate());
        Assert.NotNull(licence.Check());
        Assert.Equal(["in.csv", "yes.csv"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void PlainHttpIsOnlyAcceptedOnThisComputer()
    {
        var licence = new Licence(new HttpClient(new Server()), Path.Combine(_folder, "licence.json"));
        Assert.Throws<ArgumentException>(() => licence.Activate("http://licences.example.test", "0123456789ABCDEF", "Test"));
        Assert.Null(licence.Activate("http://127.0.0.1:5000", "0123456789ABCDEF", "Test"));
    }
}
