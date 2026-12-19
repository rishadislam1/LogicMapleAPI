namespace LogicMaple.Api;

public static class Program
{
    public static Task Main(string[] args) => CreateApp(args).RunAsync();

    public static WebApplication CreateApp(string[] args, Action<IWebHostBuilder>? configureHost = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureHost?.Invoke(builder.WebHost);
        builder.Services.AddHealthChecks();
        builder.Services.AddOpenApi();
        var app = builder.Build();
        if (app.Environment.IsDevelopment())
            app.MapOpenApi();
        app.MapHealthChecks("/health").WithMetadata(new HttpMethodMetadata(["GET"]));
        return app;
    }
}
