namespace HIS2_HubCenterApi.ArmHubAuth
{
    public class ArmHubOptions
    {
        public const string SectionName = "ArmHub";

        /// <summary>
        /// false：過渡期，允許匿名連線但記 Warning；true：只接受有效金鑰。
        /// </summary>
        public bool RequireAuthentication { get; set; }

        public List<ArmHubClientOptions> Clients { get; set; } = new();

        public static bool IsValid(ArmHubOptions options)
            => options.Clients.All(c =>
                !string.IsNullOrWhiteSpace(c.Name)
                && !string.IsNullOrWhiteSpace(c.SystemId)
                && (c.Role == ArmHubAuthDefaults.PublisherRole || c.Role == ArmHubAuthDefaults.SubscriberRole)
                && c.KeyHash is { Length: 64 }
                && c.KeyHash.All(Uri.IsHexDigit));

        public static bool HasClientsWhenRequired(ArmHubOptions options)
            => !options.RequireAuthentication || options.Clients.Count > 0;
    }

    public class ArmHubClientOptions
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>Publisher 或 Subscriber。</summary>
        public string Role { get; set; } = string.Empty;

        public string SystemId { get; set; } = string.Empty;

        /// <summary>金鑰 UTF-8 位元組的 SHA-256，64 字元 hex。</summary>
        public string KeyHash { get; set; } = string.Empty;
    }
}
