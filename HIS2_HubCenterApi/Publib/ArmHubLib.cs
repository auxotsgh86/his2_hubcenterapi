using HIS2_HubCenterApi.ArmHubAuth;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace HIS2_HubCenterApi.PubLib
{
    /// <summary>
    /// ARM 權限快取失效專用 Hub（路徑：/armhub）
    ///
    /// 連線端：
    /// - ARM 中心：ArmNotificationService
    ///     InvokeAsync("SendToAll", eventName, payload)
    ///     InvokeAsync("SendToGroup", groupName, eventName, payload)
    /// - 各子系統：ArmNotificationObserver
    ///     On&lt;PermissionCacheInvalidatedEvent&gt;("PermissionCacheInvalidated", handler)
    ///     連線成功後 InvokeAsync("JoinSystemGroup", systemId)
    ///
    /// Group 命名慣例：sys:{systemId}，例如 sys:HIS2_MRA
    /// </summary>
    /// <remarks>
    /// 連線驗證由 ArmHub.Connect policy 處理（見 Program.cs）；方法層級的角色與 Group 檢查在此。
    /// </remarks>
    public class ArmHubLib : Hub
    {
        private const string AnonymousName = "(anonymous)";

        private static readonly ConcurrentDictionary<string, byte> _connections = new();

        private readonly ILogger<ArmHubLib> _logger;
        private readonly IOptionsMonitor<ArmHubOptions> _options;

        public ArmHubLib(ILogger<ArmHubLib> logger, IOptionsMonitor<ArmHubOptions> options)
        {
            _logger = logger;
            _options = options;
        }

        public override Task OnConnectedAsync()
        {
            _connections.TryAdd(Context.ConnectionId, 0);

            if (IsAnonymous)
            {
                _logger.LogWarning(
                    "ArmHub 匿名連線（過渡期允許）。ConnectionId={ConnectionId}, RemoteIp={RemoteIp}, Total={Total}",
                    Context.ConnectionId, RemoteIp, _connections.Count);
            }
            else
            {
                _logger.LogInformation(
                    "ArmHub 連線。Client={Client}, Role={Role}, SystemId={SystemId}, ConnectionId={ConnectionId}, RemoteIp={RemoteIp}, Total={Total}",
                    ClientName, CallerRole, CallerSystemId, Context.ConnectionId, RemoteIp, _connections.Count);
            }

            return base.OnConnectedAsync();
        }

        public override Task OnDisconnectedAsync(Exception? exception)
        {
            _connections.TryRemove(Context.ConnectionId, out _);
            _logger.LogInformation(
                "ArmHub 斷線。Client={Client}, ConnectionId={ConnectionId}, Total={Total}",
                ClientName, Context.ConnectionId, _connections.Count);
            return base.OnDisconnectedAsync(exception);
        }

        /// <summary>
        /// 廣播給除了呼叫端（通常是 ARM）以外的所有長連線。僅限 Publisher。
        /// </summary>
        public async Task SendToAll(string eventName, object payload)
        {
            EnsurePublisher(nameof(SendToAll));

            if (string.IsNullOrWhiteSpace(eventName))
            {
                throw new HubException("eventName 不可為空");
            }

            _logger.LogInformation(
                "ArmHub SendToAll。Client={Client}, Event={Event}",
                ClientName, eventName);
            await Clients.Others.SendAsync(eventName, payload);
        }

        /// <summary>
        /// 只廣播給指定 Group（例如 sys:HIS2_MRA）。僅限 Publisher。
        /// </summary>
        public async Task SendToGroup(string groupName, string eventName, object payload)
        {
            EnsurePublisher(nameof(SendToGroup));

            if (string.IsNullOrWhiteSpace(groupName))
            {
                throw new HubException("groupName 不可為空");
            }

            if (string.IsNullOrWhiteSpace(eventName))
            {
                throw new HubException("eventName 不可為空");
            }

            _logger.LogInformation(
                "ArmHub SendToGroup。Client={Client}, Group={Group}, Event={Event}",
                ClientName, groupName, eventName);
            await Clients.Group(groupName).SendAsync(eventName, payload);
        }

        /// <summary>
        /// 子系統連線後呼叫，把自己加入對應 System 的 Group。只能加入自己的 SystemId。
        /// </summary>
        public async Task JoinSystemGroup(string systemId)
        {
            if (string.IsNullOrWhiteSpace(systemId))
            {
                throw new HubException("systemId 不可為空");
            }

            var groupName = BuildGroupName(ResolveOwnSystemId(nameof(JoinSystemGroup), systemId));
            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
            _logger.LogInformation(
                "ArmHub 加入 Group。Client={Client}, ConnectionId={ConnectionId}, Group={Group}",
                ClientName, Context.ConnectionId, groupName);
        }

        /// <summary>
        /// 離開 System Group（可選；斷線時 SignalR 會自動清理 Group 成員）。只能離開自己的 SystemId。
        /// </summary>
        public async Task LeaveSystemGroup(string systemId)
        {
            if (string.IsNullOrWhiteSpace(systemId))
            {
                return;
            }

            var groupName = BuildGroupName(ResolveOwnSystemId(nameof(LeaveSystemGroup), systemId));
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
            _logger.LogInformation(
                "ArmHub 離開 Group。Client={Client}, ConnectionId={ConnectionId}, Group={Group}",
                ClientName, Context.ConnectionId, groupName);
        }

        private bool IsAnonymous
            => Context.User?.Identities.Any(i => i.IsAuthenticated) != true;

        private string ClientName
            => IsAnonymous ? AnonymousName : Context.User?.Identity?.Name ?? AnonymousName;

        private string? CallerRole
            => Context.User?.FindFirst(ArmHubAuthDefaults.RoleClaim)?.Value;

        private string? CallerSystemId
            => Context.User?.FindFirst(ArmHubAuthDefaults.SystemClaim)?.Value;

        private System.Net.IPAddress? RemoteIp
            => Context.GetHttpContext()?.Connection.RemoteIpAddress;

        private void EnsurePublisher(string method)
        {
            if (IsAnonymous)
            {
                EnsureAnonymousAllowed(method);
                return;
            }

            if (CallerRole != ArmHubAuthDefaults.PublisherRole)
            {
                _logger.LogWarning(
                    "ArmHub 權限不足：非 Publisher 呼叫 {Method}。Client={Client}, Role={Role}, RemoteIp={RemoteIp}",
                    method, ClientName, CallerRole, RemoteIp);
                throw new HubException($"權限不足：僅 Publisher 可呼叫 {method}");
            }
        }

        private string ResolveOwnSystemId(string method, string systemId)
        {
            if (IsAnonymous)
            {
                EnsureAnonymousAllowed(method);
                return systemId.Trim();
            }

            if (!string.Equals(CallerSystemId, systemId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "ArmHub 權限不足：{Method} 指定非本身系統。Client={Client}, OwnSystemId={OwnSystemId}, RequestedSystemId={RequestedSystemId}, RemoteIp={RemoteIp}",
                    method, ClientName, CallerSystemId, systemId, RemoteIp);
                throw new HubException("權限不足：只能操作本身系統的 Group");
            }

            // Group 名稱分大小寫，一律用設定中的 SystemId 才會與 SendToGroup 的目標一致
            return CallerSystemId!;
        }

        // 連線建立後才改為 RequireAuthentication=true 時，既有匿名連線在此被擋
        private void EnsureAnonymousAllowed(string method)
        {
            if (_options.CurrentValue.RequireAuthentication)
            {
                _logger.LogWarning(
                    "ArmHub 拒絕匿名呼叫 {Method}。ConnectionId={ConnectionId}, RemoteIp={RemoteIp}",
                    method, Context.ConnectionId, RemoteIp);
                throw new HubException("未驗證的連線");
            }

            _logger.LogWarning(
                "ArmHub 匿名呼叫 {Method}（過渡期允許）。ConnectionId={ConnectionId}, RemoteIp={RemoteIp}",
                method, Context.ConnectionId, RemoteIp);
        }

        private static string BuildGroupName(string systemId)
            => $"sys:{systemId.Trim()}";
    }
}
