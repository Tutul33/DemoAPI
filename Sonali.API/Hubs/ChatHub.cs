
using Microsoft.AspNetCore.SignalR;
using Sonali.API.Utilities.FileManagement;
using StackExchange.Redis;

namespace Sonali.API.Hubs
{
    public class ChatHub : Hub
    {
        private readonly IFileManager _fileManager;
        private readonly IConnectionMultiplexer _redis;

        private const string OnlineUsersKey =
            "sonali:{presence}:online";

        private const string ConnectionPrefix =
            "sonali:{presence}:connections:";

        private const string UsernameContextKey =
            "Chat.Username";

        private const string AddConnectionScript = @"
            redis.call('SADD', KEYS[1], ARGV[1])
            redis.call('HSET', KEYS[2], ARGV[2], ARGV[3])
            return redis.call('SCARD', KEYS[1])
        ";

        private const string RemoveConnectionScript = @"
            redis.call('SREM', KEYS[1], ARGV[1])
            local count = redis.call('SCARD', KEYS[1])

            if count == 0 then
                redis.call('DEL', KEYS[1])
                redis.call('HDEL', KEYS[2], ARGV[2])
            end

            return count
        ";

        public ChatHub(
            IFileManager fileManager,
            IConnectionMultiplexer redis)
        {
            _fileManager = fileManager;
            _redis = redis;
        }

        public static string GetUserGroup(string username)
        {
            return $"user:{username.Trim().ToLowerInvariant()}";
        }

        private static string NormalizeUsername(string username)
        {
            return username.Trim().ToLowerInvariant();
        }

        private IDatabase Database => _redis.GetDatabase();

        private RedisKey GetConnectionKey(string username)
        {
            return ConnectionPrefix + NormalizeUsername(username);
        }

        private async Task<List<string>> GetOnlineUsersAsync()
        {
            var users = await Database.HashGetAllAsync(OnlineUsersKey);

            return users
                .Select(x => x.Value.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();
        }

        private async Task BroadcastOnlineUsersAsync()
        {
            var users = await GetOnlineUsersAsync();

            await Clients.All.SendAsync("ActiveUsers", users);
        }

        public override async Task OnConnectedAsync()
        {
            var username = Context.GetHttpContext()?
                .Request.Query["username"].ToString();

            if (string.IsNullOrWhiteSpace(username))
            {
                Context.Abort();
                return;
            }

            username = username.Trim();

            var normalizedUsername = NormalizeUsername(username);

            Context.Items[UsernameContextKey] = username;

            // Register this connection in the user's SignalR group.
            await Groups.AddToGroupAsync(
                Context.ConnectionId,
                GetUserGroup(username));

            // Atomically register the connection in Redis.
            await Database.ScriptEvaluateAsync(
                AddConnectionScript,
                new RedisKey[]
                {
                    GetConnectionKey(username),
                    OnlineUsersKey
                },
                new RedisValue[]
                {
                    Context.ConnectionId,
                    normalizedUsername,
                    username
                });

            // Broadcast the complete online-user list.
            await BroadcastOnlineUsersAsync();

            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(
            Exception? exception)
        {
            try
            {
                var username =
                    Context.Items[UsernameContextKey]?.ToString();

                if (!string.IsNullOrWhiteSpace(username))
                {
                    await Database.ScriptEvaluateAsync(
                        RemoveConnectionScript,
                        new RedisKey[]
                        {
                            GetConnectionKey(username),
                            OnlineUsersKey
                        },
                        new RedisValue[]
                        {
                            Context.ConnectionId,
                            NormalizeUsername(username)
                        });

                    // Broadcast updated presence to every API instance.
                    await BroadcastOnlineUsersAsync();
                }
            }
            finally
            {
                await base.OnDisconnectedAsync(exception);
            }
        }
    }
}
