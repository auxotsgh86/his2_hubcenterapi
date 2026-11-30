
using Microsoft.AspNetCore.SignalR;
using System.Collections.Concurrent;

namespace HIS2_HubCenterApi.PubLib
{
    public class ChatHubLib:Hub
    {
        private static readonly Dictionary<string, string> TaskCallbacks = new();
        private static readonly ConcurrentDictionary<string, string> _connections = new();
        public override Task OnConnectedAsync()
        {
            var connectionId = Context.ConnectionId;
            _connections.TryAdd(connectionId, connectionId); // 可換成使用者ID
            Console.WriteLine($"✅ Connected: {connectionId}, Total: {_connections.Count}");
            return base.OnConnectedAsync();
        }



        public async Task SendMessageAll(string user, string message)
        {
            Console.WriteLine($"收到訊息: {user} 說 {message} 要推播出去");
            await Clients.All.SendAsync("ReceiveMessage", user, message);
        }

        public async Task SendMessageOther(string user, string message)
        {
            Console.WriteLine($"收到訊息: {user} 說 {message}");
            //await Clients.All.SendAsync("ReceiveMessage", user, message);
            await Clients.Others.SendAsync("ReceiveMessage", user, message);
        }

        public async Task StartConversation(string conversationId, string message, string regno)
        {
            // 保存此對話的回調
            TaskCallbacks[conversationId] = Context.ConnectionId;
            Console.WriteLine($"收到訊息: {conversationId} 說 {message} Regno==>{regno}");
            // 向所其他用戶廣播訊息（或者您可以定向發送給特定的用戶）
            await Clients.Others.SendAsync("ReceiveConversation", conversationId, message, regno);
        }

        public async Task StartConversationWithMsg(string conversationId, string message, string regno, string msgSN)
        {
            // 保存此對話的回調
            TaskCallbacks[conversationId] = Context.ConnectionId;
            Console.WriteLine($"收到訊息: {conversationId} 說 {message} Regno==>{regno}");
            // 向所其他用戶廣播訊息（或者您可以定向發送給特定的用戶）
            await Clients.Others.SendAsync("ReceiveWithMsg", conversationId, message, regno, msgSN);
        }


        public async Task ReplyToConversation(string conversationId, string replyMessage)
        {
            if (TaskCallbacks.TryGetValue(conversationId, out var callerConnectionId))
            {
                // 發送回覆訊息給原始用戶
                await Clients.Client(callerConnectionId).SendAsync("ReceiveReply", replyMessage);
            }
        }
    }
}
