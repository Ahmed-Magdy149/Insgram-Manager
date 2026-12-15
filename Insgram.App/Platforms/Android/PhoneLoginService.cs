using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.EntityFrameworkCore;

namespace InsgramApp;

/// <summary>
/// The phone logs in once on Instagram's own page (<see cref="InstagramLoginPage"/>), and keeps that login.
/// Jobs belong to one account that stands for this phone, so a new login does not empty the app.
/// </summary>
public sealed class PhoneLoginService(IDbContextFactory<ApplicationDbContext> contextFactory) : IInstagramLoginService, IPreparation
{
    public const string AccountKey = "phone";

    public Task RunAsync() => RefreshAsync(CancellationToken.None);

    /// <summary>Makes sure that the account of this phone exists and notes the last login.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var isLoggedIn = InstagramWeb.IsLoggedIn;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var session = await context.InstagramAuthSessions.FirstOrDefaultAsync(s => s.AccountKey == AccountKey, cancellationToken);
        if (session is null)
        {
            session = new InstagramAuthSession { AccountKey = AccountKey, Username = AccountKey, RememberSession = true };
            context.InstagramAuthSessions.Add(session);
        }

        // Stays true: the rest of the app finds the account for new jobs by it. Whether instagram.com is logged in is in the cookies.
        session.IsLoggedIn = true;
        session.LastValidatedAt = DateTime.UtcNow;
        if (isLoggedIn && session.LastLoginAt is null)
            session.LastLoginAt = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
    }

    public Task<InstagramLoginResult> LoginAsync(LoginRequest request, LoginAssistant assistant, CancellationToken cancellationToken = default) =>
        Task.FromResult(new InstagramLoginResult { Status = InstagramLoginStatus.Error, Error = "On the phone, log in on \"Instagram login\" in the menu." });

    public Task<bool> ValidateSessionAsync(string accountKey, CancellationToken cancellationToken = default) => Task.FromResult(InstagramWeb.IsLoggedIn);

    public Task<InstagramProfileInfo?> GetProfileInfoAsync(string accountKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<InstagramProfileInfo?>(null);

    public async Task LogoutAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        InstagramWeb.LogOut();
        await RefreshAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<InstagramAuthSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var session = await context.InstagramAuthSessions.AsNoTracking().FirstOrDefaultAsync(s => s.AccountKey == AccountKey, cancellationToken);

        // The account always exists, so jobs can be made before the first login.
        return
        [
            new InstagramAuthSessionDto
            {
                AccountKey = AccountKey,
                Username = session?.Username ?? AccountKey,
                IsLoggedIn = true,
                RememberSession = true,
                LastLoginAt = session?.LastLoginAt
            }
        ];
    }

    public async Task<InstagramAuthSessionDto?> GetSessionAsync(string accountKey, CancellationToken cancellationToken = default) =>
        (await GetSessionsAsync(cancellationToken)).FirstOrDefault(s => s.AccountKey == accountKey);
}
