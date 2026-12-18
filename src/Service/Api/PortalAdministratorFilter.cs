using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Veeam.AC.Service.Users;
using PluginManager.Service.Vspc;

namespace PluginManager.Service.Api;

/// <summary>
/// Restricts plugin API access to enabled VSPC users with the Portal Administrator role.
/// The user is named by the X-User-Uid header added by the VSPC UI proxy. Because any program on this server could send
/// that header, the caller's VSPC sign-in token is also checked with VSPC, and must belong to the same user
/// (PluginManager:RequireVspcSession).
/// </summary>
public sealed class PortalAdministratorFilter : IEndpointFilter
{
    public const string UserUidHeader = "X-User-Uid";
    public const string UserUidItemKey = "VspcUserUid";
    public const string UserNameItemKey = "VspcUserName";

    private readonly VspcUsersAccess _users;
    private readonly IVspcSessionVerifier _sessions;
    private readonly IWebHostEnvironment _environment;
    private readonly PluginManagerOptions _options;
    private readonly ILogger<PortalAdministratorFilter> _logger;

    public PortalAdministratorFilter(
        VspcUsersAccess users,
        IVspcSessionVerifier sessions,
        IWebHostEnvironment environment,
        IOptions<PluginManagerOptions> options,
        ILogger<PortalAdministratorFilter> logger)
    {
        _users = users;
        _sessions = sessions;
        _environment = environment;
        _options = options.Value;
        _logger = logger;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        if (_environment.IsDevelopment() && _options.DisableAuthorizationInDevelopment)
        {
            httpContext.Items[UserUidItemKey] = "development";
            httpContext.Items[UserNameItemKey] = "Development user";
            return await next(context);
        }

        var header = httpContext.Request.Headers[UserUidHeader].ToString();
        if (!Guid.TryParse(header, out var userUid))
        {
            LogDenied(httpContext, header, "missing or invalid user header");
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
        }

        if (_options.RequireVspcSession)
        {
            var token = ReadBearerToken(httpContext.Request.Headers.Authorization.ToString());
            if (token == null)
            {
                // Names only: the values may be secrets. This shows what VSPC passed on if it didn't pass the sign-in.
                LogDenied(httpContext, header,
                    $"no VSPC sign-in token (Authorization: Bearer). Headers received: {string.Join(", ", httpContext.Request.Headers.Keys)}");
                return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
            }

            Guid? sessionUser;
            try
            {
                sessionUser = await _sessions.GetUserUidAsync(token, httpContext.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unable to check the VSPC sign-in of user {UserUid}.", userUid);
                return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "Unable to verify user permissions. Try again later.");
            }

            if (sessionUser != userUid)
            {
                LogDenied(httpContext, header, sessionUser == null
                    ? "VSPC didn't accept the sign-in token"
                    : $"the sign-in token belongs to user {sessionUser}, not to the user in {UserUidHeader}");
                return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
            }
        }

        UserInfo? user;
        try
        {
            user = await _users.GetUserAsync(userUid, httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Unable to verify VSPC user {UserUid}.", userUid);
            return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "Unable to verify user permissions. Try again later.");
        }

        if (user == null || user.Status == UserStatus.Disabled)
        {
            LogDenied(httpContext, header, "unknown or disabled user");
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
        }

        // VSPC "Portal Administrator" maps to the "administrator" role in the Users gRPC API.
        if (user.Role != UserRole.Administrator)
        {
            LogDenied(httpContext, header, $"role '{user.Role}' is not Portal Administrator");
            return ApiResults.Error(StatusCodes.Status403Forbidden, "Only Portal Administrators can use Plugin Manager.");
        }

        httpContext.Items[UserUidItemKey] = userUid.ToString();
        httpContext.Items[UserNameItemKey] = DisplayName(user);
        return await next(context);
    }

    /// <summary>The token in an "Authorization: Bearer ..." header value, or null if there isn't one.</summary>
    public static string? ReadBearerToken(string? authorization)
    {
        const string scheme = "Bearer ";
        if (string.IsNullOrWhiteSpace(authorization) || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var token = authorization[scheme.Length..].Trim();
        return token.Length is > 0 and <= 8192 ? token : null;
    }

    /// <summary>The login VSPC shows in its header (for example SPC\Administrator), or the person's name if there is none.</summary>
    public static string? DisplayName(UserInfo user)
    {
        if (!string.IsNullOrWhiteSpace(user.Name))
        {
            return user.Name;
        }
        var fullName = $"{user.FirstName} {user.LastName}".Trim();
        return fullName.Length > 0 ? fullName : null;
    }

    private void LogDenied(HttpContext httpContext, string userUid, string reason) =>
        _logger.LogWarning(
            "Denied {Method} {Path} for user '{UserUid}' from {ForwardedFor}: {Reason}.",
            httpContext.Request.Method,
            httpContext.Request.Path,
            Sanitize(userUid),
            Sanitize(httpContext.Request.Headers["X-Forwarded-For"].ToString()),
            reason);

    // Header values are client-controlled; strip line breaks and cap length before logging.
    private static string Sanitize(string value)
    {
        var cleaned = value.Replace('\r', ' ').Replace('\n', ' ');
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}
