namespace HIS2_HubCenterApi.ArmHubAuth
{
    public static class ArmHubAuthDefaults
    {
        // 日後瀏覽器使用者 JWT 另立 scheme（例如 "ArmUserJwt"），再加進 ConnectPolicy 即可
        public const string KeyScheme = "ArmHubKey";
        public const string ConnectPolicy = "ArmHub.Connect";

        public const string RoleClaim = "arm:role";
        public const string SystemClaim = "arm:system";

        public const string PublisherRole = "Publisher";
        public const string SubscriberRole = "Subscriber";

        public const string HubPath = "/armhub";
        public const string AccessTokenQuery = "access_token";
    }
}
