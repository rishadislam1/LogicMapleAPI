using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogicMaple.Contracts;
using LogicMaple.Modules.Directory.Domain;
using Xunit;

namespace LogicMaple.Tests;

public sealed class BoundaryTests
{
    private static bool Allowed(string layer, string reference) =>
        reference is "System.Runtime" or "System.Collections" or "System.Linq" or "System.Threading"
            or "System.Threading.Tasks" or "System.Memory" or "System.Private.CoreLib"
        || (layer == "Application" && reference == "Directory.Domain");

    [Theory]
    [InlineData("Domain")]
    [InlineData("Application")]
    public void InnerLayersCannotReferenceAdapters(string layer)
    {
        var assembly = layer == "Domain" ? typeof(Country).Assembly
            : typeof(LogicMaple.Modules.Directory.Application.Countries).Assembly;
        Assert.All(assembly.GetReferencedAssemblies(), dependency =>
            Assert.True(Allowed(layer, dependency.Name!), dependency.Name));

        // Catch unused package, framework and project references as well.
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        var path = Path.Combine(root, "Modules", "Directory", layer, $"Directory.{layer}.csproj");
        var project = XDocument.Load(path);
        Assert.Equal("Microsoft.NET.Sdk", project.Root!.Attribute("Sdk")!.Value);
        foreach (var item in project.Descendants().Where(e => e.Name.LocalName.EndsWith("Reference", StringComparison.Ordinal)))
        {
            Assert.Equal("Application", layer);
            Assert.Equal("ProjectReference", item.Name.LocalName);
            Assert.Equal("../Domain/Directory.Domain.csproj", item.Attribute("Include")!.Value);
        }
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore")]
    [InlineData("System.Net.Http")]
    [InlineData("Microsoft.AspNetCore.Http")]
    [InlineData("StackExchange.Redis")]
    [InlineData("Npgsql")]
    [InlineData("Directory.Infrastructure")]
    [InlineData("Directory.Application")]
    public void DomainRejectsForbiddenDependencies(string dependency) => Assert.False(Allowed("Domain", dependency));

    [Fact]
    public void IdentitiesDoNotAlias()
    {
        var value = Guid.NewGuid();
        object[] ids = [new UniversityProgrammeId(value), new LearningCourseId(value),
            new LicensedToolId(value), new StudioProjectId(value)];
        Assert.Equal(4, ids.Distinct().Count());
    }
}
