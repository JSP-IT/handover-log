using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace HandoverLog.Auth;

/// <summary>
/// Re-checks the signed-in account of every open page each minute, so that deactivating a user, changing their
/// password or role, or deleting them ends their open sessions too, not just new requests.
/// </summary>
public sealed class RevalidatingAuthStateProvider(ILoggerFactory loggerFactory, AccountService accounts)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
        authenticationState.User.Identity?.IsAuthenticated != true
        || await accounts.ValidateAsync(authenticationState.User, cancellationToken) is not null;
}
