using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Notifications.Application;

namespace LogicMaple.Api;

internal sealed class StudyWorker(IServiceScopeFactory scopes, ILogger<StudyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var inbox = scope.ServiceProvider.GetRequiredService<NoticePublisher>();
                await scope.ServiceProvider.GetRequiredService<StudyReminders>().Send(
                    (member, course, key, ct) => inbox.PublishAsync(new(member, "study-reminder", course.ToString(), key), ct), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Study reminder deferred ({Type})", ex.GetType().Name);
            }
        }
    }
}
