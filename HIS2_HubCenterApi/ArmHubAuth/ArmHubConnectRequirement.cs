using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace HIS2_HubCenterApi.ArmHubAuth
{
    public sealed class ArmHubConnectRequirement : IAuthorizationRequirement
    {
    }

    /// <summary>
    /// 已驗證：放行。帶了金鑰但無效：拒絕。未帶金鑰：依 ArmHub:RequireAuthentication 決定。
    /// </summary>
    public sealed class ArmHubConnectHandler : AuthorizationHandler<ArmHubConnectRequirement>
    {
        private readonly IOptionsMonitor<ArmHubOptions> _options;
        private readonly ILogger<ArmHubConnectHandler> _logger;

        public ArmHubConnectHandler(IOptionsMonitor<ArmHubOptions> options, ILogger<ArmHubConnectHandler> logger)
        {
            _options = options;
            _logger = logger;
        }

        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context,
            ArmHubConnectRequirement requirement)
        {
            if (context.User.Identities.Any(i => i.IsAuthenticated))
            {
                context.Succeed(requirement);
                return Task.CompletedTask;
            }

            var httpContext = context.Resource as HttpContext;

            // 帶錯金鑰時驗證只會回 Fail，不會自動拒絕，必須在此擋下
            if (httpContext is not null && ArmHubKeyAuthenticationHandler.ReadToken(httpContext.Request) is not null)
            {
                return Task.CompletedTask;
            }

            if (_options.CurrentValue.RequireAuthentication)
            {
                _logger.LogWarning(
                    "ArmHub 拒絕匿名連線（RequireAuthentication=true）。RemoteIp={RemoteIp}",
                    httpContext?.Connection.RemoteIpAddress);
                return Task.CompletedTask;
            }

            context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }
}
