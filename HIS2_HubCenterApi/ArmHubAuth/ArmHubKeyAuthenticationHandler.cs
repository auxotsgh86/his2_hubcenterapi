using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HIS2_HubCenterApi.ArmHubAuth
{
    /// <summary>
    /// 以服務金鑰驗證 /armhub 連線端。未帶金鑰回 NoResult，由 ArmHubConnectHandler 決定是否放行匿名。
    /// </summary>
    public class ArmHubKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        private const string BearerPrefix = "Bearer ";

        private readonly IOptionsMonitor<ArmHubOptions> _armHubOptions;

        public ArmHubKeyAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder,
            IOptionsMonitor<ArmHubOptions> armHubOptions)
            : base(options, logger, encoder)
        {
            _armHubOptions = armHubOptions;
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var token = ReadToken(Request);
            if (token is null)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var client = FindClient(token, _armHubOptions.CurrentValue.Clients);
            if (client is null)
            {
                Logger.LogWarning(
                    "ArmHub 金鑰驗證失敗。RemoteIp={RemoteIp}, Path={Path}",
                    Context.Connection.RemoteIpAddress,
                    Request.Path);
                return Task.FromResult(AuthenticateResult.Fail("Invalid ArmHub key."));
            }

            var identity = new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.Name, client.Name),
                    new Claim(ArmHubAuthDefaults.RoleClaim, client.Role),
                    new Claim(ArmHubAuthDefaults.SystemClaim, client.SystemId),
                },
                Scheme.Name);

            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }

        /// <summary>
        /// negotiate 用 Authorization: Bearer；瀏覽器 WebSocket 無法帶 header，改用 access_token 查詢字串。
        /// </summary>
        internal static string? ReadToken(HttpRequest request)
        {
            var authorization = request.Headers.Authorization.ToString();
            if (authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var headerToken = authorization[BearerPrefix.Length..].Trim();
                return headerToken.Length == 0 ? null : headerToken;
            }

            if (request.Path.StartsWithSegments(ArmHubAuthDefaults.HubPath))
            {
                var queryToken = request.Query[ArmHubAuthDefaults.AccessTokenQuery].ToString();
                return string.IsNullOrWhiteSpace(queryToken) ? null : queryToken;
            }

            return null;
        }

        private static ArmHubClientOptions? FindClient(string token, IEnumerable<ArmHubClientOptions> clients)
        {
            var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));

            // 比對完所有項目才回傳，避免以回應時間推測命中位置
            ArmHubClientOptions? match = null;
            foreach (var client in clients)
            {
                var expectedHash = Convert.FromHexString(client.KeyHash);
                if (CryptographicOperations.FixedTimeEquals(presentedHash, expectedHash) && match is null)
                {
                    match = client;
                }
            }

            return match;
        }
    }
}
