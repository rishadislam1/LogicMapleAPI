using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace LogicMaple.Api;

/// <summary>Metrics and traces leave the process only when an OTLP collector is named.</summary>
internal static class Telemetry
{
    public static void Add(WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) return;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("logicmaple-api"))
            .WithMetrics(metrics => metrics.AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel",
                "Microsoft.AspNetCore.RateLimiting", "System.Net.Http", "System.Runtime", "Npgsql"))
            // Query strings are redacted by the instrumentation. Database spans keep parameter placeholders, not values.
            .WithTracing(tracing => tracing.AddSource("Npgsql").AddAspNetCoreInstrumentation(o =>
                o.Filter = context => context.Request.Path != "/health" && context.Request.Path != "/ready"))
            .UseOtlpExporter();
    }
}
