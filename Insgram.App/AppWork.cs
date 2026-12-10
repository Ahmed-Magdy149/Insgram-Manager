using Insgram_Manager.Data;
using Insgram_Manager.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace InsgramApp;

/// <summary>Prepares the database and runs the background work. On the website the web server does this.</summary>
public sealed class AppWork(IServiceProvider services, ILogger<AppWork> logger)
{
    private Task<string?>? _start;
    private IHostedService[] _running = [];

    /// <summary>
    /// Returns null when the app is ready, otherwise what to tell the user.
    /// Android can open the window again while the app goes on, so the work starts only once.
    /// </summary>
    public Task<string?> StartAsync()
    {
        var hasFailed = _start is { IsCompletedSuccessfully: true, Result: not null };
        return _start is null || hasFailed ? _start = Task.Run(RunAsync) : _start;
    }

    private async Task<string?> RunAsync()
    {
        try
        {
            if (!await AppInstance.TryTakeAsync())
                return AppInstance.AlreadyOpen;

            await using (var scope = services.CreateAsyncScope())
                await DbInitializer.InitializeAsync(scope.ServiceProvider);

            foreach (var preparation in services.GetServices<IPreparation>())
                await preparation.RunAsync();

            _running = [.. services.GetServices<IHostedService>()];
            foreach (var work in _running)
                await work.StartAsync(CancellationToken.None);

            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The app could not start");
            AppInstance.Release();
            return $"The app could not start. {ex.GetBaseException().Message}";
        }
    }

    /// <summary>Saves the state of running jobs and closes the browser, so the next start can go on from there.</summary>
    public async Task StopAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (var i = _running.Length - 1; i >= 0; i--)
        {
            try
            {
                await _running[i].StopAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Some work did not stop in time");
            }
        }

        foreach (var closing in services.GetServices<IClosing>())
            await closing.RunAsync();
    }
}

/// <summary>Runs once, after the database is ready and before any work.</summary>
public interface IPreparation
{
    Task RunAsync();
}

/// <summary>Runs when the window closes.</summary>
public interface IClosing
{
    Task RunAsync();
}
