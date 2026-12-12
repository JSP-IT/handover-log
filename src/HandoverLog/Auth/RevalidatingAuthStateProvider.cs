using HandoverLog.Suite;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace HandoverLog.Auth;

/// <summary>
/// Re-checks the signed-in account of every open page each minute, so that deactivating a user, changing their
/// password or role, or deleting them ends their open sessions too, not just new requests. An ended session's tokens
/// for calls to other apps are discarded.
/// </summary>
public sealed class RevalidatingAuthStateProvider(ILoggerFactory loggerFactory, AccountService accounts, SuiteTokenStore tokens)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        if (authenticationState.User.Identity?.IsAuthenticated != true
            || await accounts.ValidateAsync(authenticationState.User, cancellationToken) is not null)
        {
            return true;
        }

        tokens.Remove(authenticationState.User);
        return false;
    }
}
