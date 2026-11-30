using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace HIS2_HubCenterApi.Tests;

public class ArmHubAuthTests
{
    private const string PublisherKey = "test-publisher-key-0123456789";
    private const string SubscriberKey = "test-subscriber-key-0123456789";
    private const string WrongKey = "test-wrong-key-0123456789";
    private const string EventName = "PermissionCacheInvalidated";
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task NoKey_WhenRequired_ConnectionRejected()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        await using var connection = app.CreateConnection(key: null);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task WrongKey_WhenNotRequired_ConnectionRejected()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: false);
        await using var connection = app.CreateConnection(WrongKey);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task NoKey_WhenNotRequired_AnonymousSendToAllStillDeliveredWithWarning()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: false);
        await using var publisher = app.CreateConnection(key: null);
        await using var subscriber = app.CreateConnection(key: null);
        var received = ListenForUserIds(subscriber);

        await subscriber.StartAsync();
        await publisher.StartAsync();
        await publisher.InvokeAsync("SendToAll", EventName, new { UserIds = new[] { "A001", "A002" } });

        Assert.Equal("A001,A002", await received.WaitAsync(ReceiveTimeout));
        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("匿名連線"));
        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("匿名呼叫 SendToAll"));
    }

    [Fact]
    public async Task Publisher_SendToAll_WhenRequired_SubscriberReceives()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        await using var publisher = app.CreateConnection(PublisherKey);
        await using var subscriber = app.CreateConnection(SubscriberKey);
        var received = ListenForUserIds(subscriber);

        await subscriber.StartAsync();
        await publisher.StartAsync();
        await publisher.InvokeAsync("SendToAll", EventName, new { UserIds = new[] { "A001" } });

        Assert.Equal("A001", await received.WaitAsync(ReceiveTimeout));
    }

    [Fact]
    public async Task Subscriber_SendToAll_ThrowsAndLogsWarning()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        await using var subscriber = app.CreateConnection(SubscriberKey);
        await subscriber.StartAsync();

        await Assert.ThrowsAsync<HubException>(
            () => subscriber.InvokeAsync("SendToAll", EventName, new { UserIds = new[] { "A001" } }));
        await Assert.ThrowsAsync<HubException>(
            () => subscriber.InvokeAsync("SendToGroup", "sys:HIS2_MRA", EventName, new { UserIds = new[] { "A001" } }));

        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("非 Publisher") && l.Contains("HIS2_MRA"));
    }

    [Fact]
    public async Task Subscriber_CanJoinOwnGroupOnly()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        await using var publisher = app.CreateConnection(PublisherKey);
        await using var subscriber = app.CreateConnection(SubscriberKey);
        var received = ListenForUserIds(subscriber);
        await subscriber.StartAsync();
        await publisher.StartAsync();

        await Assert.ThrowsAsync<HubException>(() => subscriber.InvokeAsync("JoinSystemGroup", "HIS2_OTHER"));
        await Assert.ThrowsAsync<HubException>(() => subscriber.InvokeAsync("LeaveSystemGroup", "HIS2_OTHER"));

        await subscriber.InvokeAsync("JoinSystemGroup", "HIS2_MRA");
        await publisher.InvokeAsync("SendToGroup", "sys:HIS2_MRA", EventName, new { UserIds = new[] { "B001" } });

        Assert.Equal("B001", await received.WaitAsync(ReceiveTimeout));
    }

    [Fact]
    public async Task Subscriber_JoinWithDifferentCase_UsesConfiguredSystemIdForGroup()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        await using var publisher = app.CreateConnection(PublisherKey);
        await using var subscriber = app.CreateConnection(SubscriberKey);
        var received = ListenForUserIds(subscriber);
        await subscriber.StartAsync();
        await publisher.StartAsync();

        await subscriber.InvokeAsync("JoinSystemGroup", " his2_mra ");
        await publisher.InvokeAsync("SendToGroup", "sys:HIS2_MRA", EventName, new { UserIds = new[] { "C001" } });

        Assert.Equal("C001", await received.WaitAsync(ReceiveTimeout));
    }

    [Fact]
    public async Task AccessTokenQueryString_IsAccepted()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        using var client = app.CreateHttpClient();

        var ok = await client.PostAsync($"/armhub/negotiate?negotiateVersion=1&access_token={SubscriberKey}", null);
        var rejected = await client.PostAsync($"/armhub/negotiate?negotiateVersion=1&access_token={WrongKey}", null);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    // ArmHubKey 若變成預設 scheme，帶錯 Bearer 打其他 Hub 時會記「金鑰驗證失敗」
    [Fact]
    public async Task OtherHubs_Unaffected_AndArmHubSchemeNotDefault()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: true);
        using var client = app.CreateHttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", WrongKey);

        var notify = await client.PostAsync("/notifyhub/negotiate?negotiateVersion=1", null);
        var sys = await client.PostAsync("/syshub/negotiate?negotiateVersion=1", null);
        var arm = await client.PostAsync("/armhub/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, notify.StatusCode);
        Assert.Equal(HttpStatusCode.OK, sys.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, arm.StatusCode);
        await app.WaitForLogAsync(l => l.Contains("金鑰驗證失敗"));
        Assert.Single(app.Logs, l => l.Contains("金鑰驗證失敗"));
    }

    [Fact]
    public async Task Keys_AreNeverLogged()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: false);
        using var client = app.CreateHttpClient();
        await client.PostAsync($"/armhub/negotiate?negotiateVersion=1&access_token={WrongKey}", null);
        await client.PostAsync($"/armhub/negotiate?negotiateVersion=1&access_token={SubscriberKey}", null);

        await using (var bad = app.CreateConnection(WrongKey))
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => bad.StartAsync());
        }

        await using (var subscriber = app.CreateConnection(SubscriberKey))
        {
            await subscriber.StartAsync();
            await Assert.ThrowsAsync<HubException>(() => subscriber.InvokeAsync("JoinSystemGroup", "HIS2_OTHER"));
        }

        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("金鑰驗證失敗"));
        await app.WaitForLogAsync(l => l.Contains("HIS2_OTHER"));
        Assert.DoesNotContain(app.RawOutput, l => l.Contains(WrongKey) || l.Contains(SubscriberKey) || l.Contains(PublisherKey));
        Assert.DoesNotContain(app.RawOutput, l => l.Contains(Hash(SubscriberKey)) || l.Contains(Hash(PublisherKey)));
    }

    [Fact]
    public async Task RequiredWithoutClients_FailsToStart()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ArmHubApp.StartAsync(requireAuthentication: true, registerClients: false));

        Assert.Contains("OptionsValidationException", ex.Message);
        Assert.Contains("ArmHub:RequireAuthentication=true", ex.Message);
    }

    [Fact]
    public async Task StartupLog_ShowsRegisteredClients()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: false);

        await app.WaitForLogAsync(l => l.StartsWith("Information") && l.Contains("已登錄 2 個連線端")
            && l.Contains("ARM(Publisher, HIS2_ARM_V2)") && l.Contains("HIS2_MRA(Subscriber, HIS2_MRA)"));
        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("未強制驗證"));
    }

    [Fact]
    public async Task NoClients_WhenNotRequired_StartsWithWarning()
    {
        await using var app = await ArmHubApp.StartAsync(requireAuthentication: false, registerClients: false);

        await app.WaitForLogAsync(l => l.StartsWith("Warning") && l.Contains("尚未登錄任何連線端金鑰"));
    }

    private static Task<string> ListenForUserIds(HubConnection connection)
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<PermissionCacheInvalidatedEvent>(EventName, e => received.TrySetResult(string.Join(",", e.UserIds)));
        return received.Task;
    }

    private sealed record PermissionCacheInvalidatedEvent(string[] UserIds);

    private static string Hash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>
    /// 以真實程序啟動 HubCenter（隨機 port），設定經命令列覆寫，log 以 JSON console 格式擷取。
    /// </summary>
    private sealed class ArmHubApp : IAsyncDisposable
    {
        private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

        private readonly Process _process;
        private readonly ConcurrentQueue<string> _logs = new();
        private readonly ConcurrentQueue<string> _rawOutput = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private ArmHubApp(Process process, Uri baseAddress)
        {
            _process = process;
            BaseAddress = baseAddress;
        }

        public Uri BaseAddress { get; }

        public IReadOnlyCollection<string> Logs => _logs;

        public IReadOnlyCollection<string> RawOutput => _rawOutput;

        public static async Task<ArmHubApp> StartAsync(bool requireAuthentication, bool registerClients = true)
        {
            var port = GetFreePort();
            var baseAddress = new Uri($"http://127.0.0.1:{port}/");
            var serverDir = GetServerDirectory();

            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = serverDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            var args = new List<string>
            {
                Path.Combine(serverDir, "HIS2_HubCenterApi.dll"),
                "--urls", baseAddress.ToString().TrimEnd('/'),
                "--Logging:Console:FormatterName=json",
                $"--ArmHub:RequireAuthentication={requireAuthentication}",
            };
            if (registerClients)
            {
                args.AddRange(new[]
                {
                    "--ArmHub:Clients:0:Name=ARM",
                    "--ArmHub:Clients:0:Role=Publisher",
                    "--ArmHub:Clients:0:SystemId=HIS2_ARM_V2",
                    $"--ArmHub:Clients:0:KeyHash={Hash(PublisherKey)}",
                    "--ArmHub:Clients:1:Name=HIS2_MRA",
                    "--ArmHub:Clients:1:Role=Subscriber",
                    "--ArmHub:Clients:1:SystemId=HIS2_MRA",
                    $"--ArmHub:Clients:1:KeyHash={Hash(SubscriberKey)}",
                });
            }

            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            var app = new ArmHubApp(process, baseAddress);
            process.OutputDataReceived += (_, e) => app.OnOutput(e.Data);
            process.ErrorDataReceived += (_, e) => app.OnOutput(e.Data);

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = new CancellationTokenSource(StartupTimeout);
            // WaitForExitAsync 會等重導向的輸出讀完，提前結束時錯誤訊息才完整
            var exited = process.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(app._started.Task, exited) != app._started.Task)
            {
                var output = string.Join(Environment.NewLine, app._rawOutput);
                await app.DisposeAsync();
                throw exited.IsCompletedSuccessfully
                    ? new InvalidOperationException("HubCenter 程序提前結束：" + output)
                    : new TimeoutException("HubCenter 啟動逾時：" + output);
            }

            return app;
        }

        public HttpClient CreateHttpClient() => new() { BaseAddress = BaseAddress };

        public HubConnection CreateConnection(string? key)
            => new HubConnectionBuilder()
                .WithUrl(new Uri(BaseAddress, "armhub"), options =>
                {
                    if (key is not null)
                    {
                        options.AccessTokenProvider = () => Task.FromResult<string?>(key);
                    }
                })
                .Build();

        public async Task WaitForLogAsync(Func<string, bool> predicate)
        {
            var deadline = DateTime.UtcNow + ReceiveTimeout;
            while (!_logs.Any(predicate))
            {
                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail("等不到預期的 log。目前 log：" + Environment.NewLine + string.Join(Environment.NewLine, _logs));
                }

                await Task.Delay(50);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync();
                }
            }
            catch (InvalidOperationException)
            {
            }

            _process.Dispose();
        }

        private void OnOutput(string? line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            _rawOutput.Enqueue(line);

            try
            {
                using var doc = JsonDocument.Parse(line);
                var level = doc.RootElement.GetProperty("LogLevel").GetString();
                var message = doc.RootElement.GetProperty("Message").GetString();
                _logs.Enqueue($"{level}: {message}");

                if (message?.StartsWith("Now listening on") == true)
                {
                    _started.TrySetResult();
                }
            }
            catch (JsonException)
            {
            }
            catch (KeyNotFoundException)
            {
            }
        }

        private static int GetFreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        // tests\bin\{Configuration}\net8.0 -> HIS2_HubCenterApi\bin\{Configuration}\net8.0
        private static string GetServerDirectory()
        {
            var testDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var configuration = testDir.Parent!.Name;
            var repoRoot = testDir.Parent!.Parent!.Parent!.Parent!.FullName;
            return Path.Combine(repoRoot, "HIS2_HubCenterApi", "bin", configuration, testDir.Name);
        }
    }
}
