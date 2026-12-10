using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.EntityFrameworkCore;

namespace InsgramApp;

/// <summary>
/// The user is logged in inside the Instagram app, so there is nothing to log in to here.
/// The rest of the app asks for an account, and this gives it one that stands for this phone.
/// </summary>
public sealed class PhoneLoginService(IDbContextFactory<ApplicationDbContext> contextFactory) : IInstagramLoginService, IPreparation
{
    private const string AccountKey = "phone";

    public async Task RunAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        if (await context.InstagramAuthSessions.AnyAsync(s => s.AccountKey == AccountKey))
            return;

        context.InstagramAuthSessions.Add(new InstagramAuthSession
        {
            AccountKey = AccountKey, Username = AccountKey, IsLoggedIn = true, RememberSession = true, LastLoginAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    public Task<InstagramLoginResult> LoginAsync(LoginRequest request, LoginAssistant assistant, CancellationToken cancellationToken = default) =>
        Task.FromResult(new InstagramLoginResult { Status = InstagramLoginStatus.Error, Error = "On the phone, log in inside the Instagram app." });

    public Task<bool> ValidateSessionAsync(string accountKey, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<InstagramProfileInfo?> GetProfileInfoAsync(string accountKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<InstagramProfileInfo?>(null);

    public Task LogoutAsync(string accountKey, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<InstagramAuthSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<InstagramAuthSessionDto>>([new() { AccountKey = AccountKey, Username = AccountKey, IsLoggedIn = true }]);

    public async Task<InstagramAuthSessionDto?> GetSessionAsync(string accountKey, CancellationToken cancellationToken = default) =>
        (await GetSessionsAsync(cancellationToken)).FirstOrDefault(s => s.AccountKey == accountKey);
}
