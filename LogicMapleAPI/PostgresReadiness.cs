using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class PostgresReadiness(NpgsqlDataSource? database = null) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (database is null)
            return HealthCheckResult.Unhealthy();

        try
        {
            await using var command = database.CreateCommand(
                "SELECT 1 FROM local_ops.probe, directory.countries, directory.country_changes, directory.page_epoch LIMIT 0");
            command.CommandTimeout = 2;
            await command.ExecuteNonQueryAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
