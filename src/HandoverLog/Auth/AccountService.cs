using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Auth;

public enum LoginOutcome
{
    Success,
    Invalid,
    Locked,
}

public enum SsoLinkOutcome
{
    Success,

    /// <summary>A user has the email address, but the provider has not verified it, so it cannot be linked.</summary>
    EmailUnverified,

    /// <summary>The user with the email address is linked to another single sign-on account.</summary>
    EmailLinkedToOther,

    /// <summary>The user is deactivated in the app.</summary>
    Inactive,

    /// <summary>The email address belongs to a fictitious user of the demo data, which no one can sign in as.</summary>
    DemoUser,
}

public sealed record SsoLinkResult(SsoLinkOutcome Outcome, User? User);

/// <summary>Passwords, sign-in with lockout, and the claims of the sign-in cookie.</summary>
public sealed class AccountService(IDbContextFactory<HandoverDbContext> dbFactory, TimeProvider time)
{
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 200;
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public const string StampClaim = "hl:stamp";
    public const string LocaleClaim = "hl:locale";

    private static readonly PasswordHasher<User> Hasher = new();

    // Verifying against a fixed hash for unknown emails takes as long as for real accounts.
    private static readonly string DummyHash = Hasher.HashPassword(new User { Name = "", Email = "" }, "not-a-real-password");

    public static bool IsValidPassword(string? password) =>
        password is not null && password.Length is >= MinPasswordLength and <= MaxPasswordLength;

    public static string HashPassword(User user, string password)
    {
        if (!IsValidPassword(password))
        {
            throw new ArgumentException("The password does not meet the requirements.", nameof(password));
        }
        return Hasher.HashPassword(user, password);
    }

    public static void SetPassword(User user, string password)
    {
        user.PasswordHash = HashPassword(user, password);
        user.SecurityStamp = NewToken();
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
    }

    public async Task<(LoginOutcome Outcome, User? User)> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var normalized = NormalizeEmail(email);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalized, ct);

        if (user is null || !user.IsActive || !user.HasPassword)
        {
            Hasher.VerifyHashedPassword(new User { Name = "", Email = "" }, DummyHash, password);
            return (LoginOutcome.Invalid, null);
        }
        if (user.LockedUntilUtc > now)
        {
            return (LoginOutcome.Locked, null);
        }

        var result = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            user.FailedLogins++;
            if (user.FailedLogins >= MaxFailedLogins)
            {
                user.FailedLogins = 0;
                user.LockedUntilUtc = now + LockoutDuration;
            }
            await db.SaveChangesAsync(ct);
            return (LoginOutcome.Invalid, null);
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, password);
        }
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
        user.LastLoginUtc = now;
        await db.SaveChangesAsync(ct);
        return (LoginOutcome.Success, user);
    }

    public static ClaimsPrincipal Principal(User user)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Name, user.Name),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim(StampClaim, user.SecurityStamp),
                new Claim(LocaleClaim, user.Locale),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>The current account, or null if it no longer exists, is inactive or its sessions were ended.</summary>
    public async Task<User?> ValidateAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            return null;
        }
        var stamp = principal.FindFirstValue(StampClaim);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        return user is { IsActive: true } && user.SecurityStamp == stamp && !await Suite.BackchannelLogout.HasEndedAsync(db, principal, ct) ? user : null;
    }

    public async Task<User?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
    }

    /// <summary>Whether the page that creates the first administrator is open, and whether it asks for the <see cref="SetupCode"/>.</summary>
    public async Task<SetupState> SetupStateAsync(bool isolated, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await SetupStateAsync(db, isolated, ct);
    }

    /// <summary>
    /// Creates the first administrator. In isolated mode, when everybody has used single sign-on, gives a person who has the
    /// email address a password and the administrator's role instead; that needs the right setup code. Returns null when the
    /// setup is closed or the code is missing.
    /// </summary>
    public async Task<User?> CreateFirstAdminAsync(string name, string email, string password, string locale, bool isolated, bool codeGiven,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var state = await SetupStateAsync(db, isolated, ct);
        if (state == SetupState.Done || (state == SetupState.Code && !codeGiven))
        {
            return null;
        }
        email = NormalizeEmail(email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);
        if (user is { IsDemo: true })
        {
            // A fictitious person of the example data is nobody's account.
            return null;
        }
        if (user is null)
        {
            user = new User { Name = name.Trim(), Email = email, Locale = Localization.Text.Normalize(locale) };
            db.Users.Add(user);
        }
        (user.Role, user.IsActive, user.LastLoginUtc) = (UserRole.Admin, true, time.GetUtcNow().UtcDateTime);
        SetPassword(user, password);
        await db.SaveChangesAsync(ct);
        if (state == SetupState.Code)
        {
            Audit.Add(db, Actor.For(user), time.GetUtcNow().UtcDateTime, AuditActions.UserSaved, target: $"user:{user.Id.ToString(CultureInfo.InvariantCulture)}");
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return user;
    }

    private static async Task<SetupState> SetupStateAsync(HandoverDbContext db, bool isolated, CancellationToken ct) =>
        !await db.Users.AnyAsync(ct) ? SetupState.First
        : isolated && !await db.Users.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive && !u.IsDemo && u.PasswordHash != "", ct) ? SetupState.Code
        : SetupState.Done;

    /// <summary>Changes the password if the current one is right. Ends the user's other sessions.</summary>
    public async Task<User?> ChangePasswordAsync(int userId, string current, string next, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);
        if (user is null || !user.HasPassword || Hasher.VerifyHashedPassword(user, user.PasswordHash, current) == PasswordVerificationResult.Failed)
        {
            return null;
        }
        SetPassword(user, next);
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>Saves the language a person has chosen; null when there is no such user.</summary>
    public async Task<User?> SetLanguageAsync(int userId, string language, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FindAsync([userId], ct);
        if (user is not null)
        {
            user.Locale = Localization.Text.Normalize(language);
            await db.SaveChangesAsync(ct);
        }
        return user;
    }

    /// <summary>
    /// Finds or creates the local user of a single sign-on identity and brings their name, email address and role up
    /// to date: (1) the user linked to the subject; (2) otherwise the user with the email address, if the provider
    /// has verified it and it is not a demo user, which then gets linked; (3) otherwise a new user without a password.
    /// The provider decides the role, so the last-administrator rule does not apply. A deactivated user stays
    /// deactivated.
    /// </summary>
    public async Task<SsoLinkResult> LinkSingleSignOnAsync(string subject, string email, bool emailVerified, string? name, UserRole role,
        string locale, bool signIn, CancellationToken ct = default)
    {
        try
        {
            return await LinkOnceAsync(subject, email, emailVerified, name, role, locale, signIn, ct);
        }
        catch (DbUpdateException)
        {
            // The dashboard asks for several things at once, so a new person's first requests may all try to add the
            // user. The others find the user that the first one added.
            return await LinkOnceAsync(subject, email, emailVerified, name, role, locale, signIn, ct);
        }
    }

    private async Task<SsoLinkResult> LinkOnceAsync(string subject, string email, bool emailVerified, string? name, UserRole role,
        string locale, bool signIn, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        email = NormalizeEmail(email);
        ArgumentException.ThrowIfNullOrEmpty(email);
        name = string.IsNullOrWhiteSpace(name) ? email : name.Trim();
        if (name.Length > 100)
        {
            name = name[..100];
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.OidcSubject == subject, ct);
        if (user is not null)
        {
            // Take a changed address only if no other user has it.
            if (user.Email != email && !await db.Users.AnyAsync(u => u.Email == email && u.Id != user.Id, ct))
            {
                user.Email = email;
            }
        }
        else
        {
            // A request at the same moment may have added or linked this very person since the question above.
            user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);
            if (user is null)
            {
                user = new User { Name = name, Email = email, OidcSubject = subject, Role = role, Locale = Localization.Text.Normalize(locale), CreatedUtc = now };
                db.Users.Add(user);
            }
            else if (user.IsDemo)
            {
                return new(SsoLinkOutcome.DemoUser, null);
            }
            else if (user.OidcSubject is not null && user.OidcSubject != subject)
            {
                return new(SsoLinkOutcome.EmailLinkedToOther, null);
            }
            else if (user.OidcSubject is null && !emailVerified)
            {
                return new(SsoLinkOutcome.EmailUnverified, null);
            }
            else
            {
                user.OidcSubject = subject;
            }
        }

        if (!user.IsActive)
        {
            return new(SsoLinkOutcome.Inactive, null);
        }
        if (user.Role != role)
        {
            // Like a role change by an administrator, this ends the user's other sessions.
            user.Role = role;
            user.SecurityStamp = NewToken();
        }
        user.Name = name;
        if (signIn)
        {
            user.LastLoginUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return new(SsoLinkOutcome.Success, user);
    }

    public async Task SetEmailNotificationsAsync(int userId, bool enabled, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailNotifications, enabled), ct);
    }

    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    /// <summary>A random URL-safe token with 256 bits of entropy.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
