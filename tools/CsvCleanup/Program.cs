using System.Text;
using LogicMaple.Tools.CsvCleanup;

Console.OutputEncoding = new UTF8Encoding(false);
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    Timeout = TimeSpan.FromSeconds(20)
};
var licence = new Licence(http, Licence.DefaultFile);
try
{
    string? problem;
    switch (args)
    {
        case ["activate", "--server", var server, "--code", var code]:
            problem = licence.Activate(server, code, Environment.MachineName);
            break;
        case ["activate", "--server", var server, "--code", var code, "--name", var name]:
            problem = licence.Activate(server, code, name);
            break;
        case ["status"]:
            problem = licence.Check();
            break;
        case ["deactivate"]:
            problem = licence.Deactivate();
            break;
        default:
            return Cli.Run(args, Console.Out, Console.Error, licence.Check);
    }
    if (problem == null)
    {
        Console.WriteLine("OK");
        return Cli.Ok;
    }
    Console.Error.WriteLine(problem);
    return Cli.NotLicensed;
}
catch (Exception problem) when (problem is ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(problem.Message);
    return Cli.Usage;
}
