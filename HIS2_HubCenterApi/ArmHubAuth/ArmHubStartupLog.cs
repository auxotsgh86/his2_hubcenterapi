using Microsoft.Extensions.Options;

namespace HIS2_HubCenterApi.ArmHubAuth
{
    public static class ArmHubStartupLog
    {
        /// <summary>
        /// 啟動時記錄 ArmHub 驗證狀態，讓部署人員從 log 即可確認金鑰是否登錄（不記 KeyHash）。
        /// </summary>
        public static void LogArmHubStatus(this WebApplication app)
        {
            var options = app.Services.GetRequiredService<IOptions<ArmHubOptions>>().Value;
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HIS2_HubCenterApi.ArmHub");

            if (options.Clients.Count == 0)
            {
                logger.LogWarning(
                    "ArmHub 尚未登錄任何連線端金鑰（ArmHub:Clients 為空），所有連線皆為匿名。請以 tools/New-ArmHubKey.ps1 產生金鑰並登錄");
                return;
            }

            logger.LogInformation(
                "ArmHub 驗證設定：RequireAuthentication={RequireAuthentication}，已登錄 {Count} 個連線端：{Clients}",
                options.RequireAuthentication,
                options.Clients.Count,
                string.Join(", ", options.Clients.Select(c => $"{c.Name}({c.Role}, {c.SystemId})")));

            if (!options.Clients.Any(c => c.Role == ArmHubAuthDefaults.PublisherRole))
            {
                logger.LogWarning("ArmHub 未登錄任何 Publisher，ARM 中心無法以金鑰連線發送通知");
            }

            if (!options.RequireAuthentication)
            {
                logger.LogWarning(
                    "ArmHub 未強制驗證（RequireAuthentication=false），匿名連線仍允許。確認所有連線端皆已帶金鑰後請改為 true");
            }
        }
    }
}
