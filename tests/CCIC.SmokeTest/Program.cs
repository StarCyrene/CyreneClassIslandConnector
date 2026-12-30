using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using CyreneClassIslandConnector.Services;
using CyreneClassIslandConnector.Services.Transport;

namespace CCIC.SmokeTest;

/// <summary>
/// 昔连协议冒烟测试：验证 WebSocket 握手、帧编解码、请求应答与广播。
/// </summary>
internal static class Program
{
    private static int _failures;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("昔连协议冒烟测试开始……");

        RunNotificationTextTests();

        await using var server = WebSocketServer.BindWithFallback(13093, 3, out var port, out var failed);
        server.TextMessageReceived += async (session, text) =>
        {
            var node = JsonNode.Parse(text);
            var id = node?["id"]?.GetValue<string>();
            var method = node?["method"]?.GetValue<string>();
            var reply = new JsonObject
            {
                ["type"] = "response",
                ["id"] = id,
                ["ok"] = true,
                ["result"] = new JsonObject { ["method"] = method, ["echo"] = method }
            };
            await session.SendTextAsync(reply.ToJsonString());
        };
        server.SessionOpened += async session =>
        {
            await session.SendTextAsync(new JsonObject { ["type"] = "welcome", ["protocol"] = 1 }.ToJsonString());
        };
        server.Start();

        Console.WriteLine($"服务端已监听 127.0.0.1:{port}（被占用跳过：{string.Join(",", failed)}）");

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ccic"), CancellationToken.None);
        Pass("握手成功");

        var welcome = await ReceiveAsync(client);
        Check(welcome?["type"]?.GetValue<string>() == "welcome", "收到 welcome 帧");

        await SendAsync(client, new JsonObject
        {
            ["type"] = "hello",
            ["client"] = "smoketest",
            ["protocol"] = 1
        });
        var hello = await ReceiveAsync(client);
        Check(hello?["type"]?.GetValue<string>() == "response", "hello 得到响应");

        await SendAsync(client, new JsonObject { ["type"] = "request", ["id"] = "42", ["method"] = "getCurrent" });
        var reply = await ReceiveAsync(client);
        Check(reply?["id"]?.GetValue<string>() == "42", "请求 id 原样返回");
        Check(reply?["result"]?["method"]?.GetValue<string>() == "getCurrent", "方法名正确路由");

        // 中文与长文本（跨 126 字节长度分支）
        var longText = new string('昔', 400);
        await SendAsync(client, new JsonObject
        {
            ["type"] = "request",
            ["id"] = "43",
            ["method"] = "notify",
            ["params"] = new JsonObject { ["content"] = longText }
        });
        var big = await ReceiveAsync(client);
        Check(big?["id"]?.GetValue<string>() == "43", "长帧（>125 字节）正常收发");

        // 服务端广播
        await server.BroadcastAsync(new JsonObject { ["type"] = "event", ["event"] = "lessonStateChanged" }.ToJsonString());
        var evt = await ReceiveAsync(client);
        Check(evt?["type"]?.GetValue<string>() == "event", "收到服务端广播事件");

        await client.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        Pass("客户端正常关闭");

        await RunGrpcTestAsync();

        Console.WriteLine(_failures == 0 ? "全部通过♪" : $"失败 {_failures} 项");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// 验证提醒正文什么时候改用滚动文本（不依赖 ClassIsland / Avalonia）。
    /// </summary>
    private static void RunNotificationTextTests()
    {
        Check(!CCICNotificationText.ShouldRoll("恭喜 张三 被抽中啦♪"), "短正文仍用简单文本");
        Check(!CCICNotificationText.ShouldRoll(new string('字', 26)), "26 个全角字尚不滚动");
        Check(CCICNotificationText.ShouldRoll(new string('字', 27)), "超过 26 个全角字改用滚动文本");
        Check(Math.Abs(CCICNotificationText.DisplayUnits("ABC, DEF") - 4d) < 0.001, "半角字母与空格按半个全角字计");
        Check(CCICNotificationText.ShouldRoll("恭喜 " + string.Join(", ", Enumerable.Repeat("张三", 10)) + " 被抽中啦♪"), "十人长名单自动滚动");
        Check(!CCICNotificationText.ShouldRoll(""), "空文本不滚动");
        Check(!CCICNotificationText.ShouldRoll(null), "null 文本不滚动");
    }

    /// <summary>
    /// 验证 Grpc.Core 原生服务端能在本机启动并完成一次调用。
    /// </summary>
    private static async Task RunGrpcTestAsync()
    {
        global::Grpc.Core.Server? server = null;
        try
        {
            server = new global::Grpc.Core.Server
            {
                Services = { CyreneClassIslandConnector.Grpc.CCIC.BindService(new TestCcicService()) },
                Ports = { new global::Grpc.Core.ServerPort("127.0.0.1", 24093, global::Grpc.Core.ServerCredentials.Insecure) }
            };
            server.Start();
            Pass("gRPC 服务端已在 127.0.0.1:24093 启动");
        }
        catch (Exception ex)
        {
            Check(false, $"gRPC 服务端启动失败：{ex.Message}");
            return;
        }

        var channel = new global::Grpc.Core.Channel("127.0.0.1", 24093, global::Grpc.Core.ChannelCredentials.Insecure);
        try
        {
            var client = new CyreneClassIslandConnector.Grpc.CCIC.CCICClient(channel);
            var reply = await client.PingAsync(
                new CyreneClassIslandConnector.Grpc.PingRequest { Client = "smoke" },
                deadline: DateTime.UtcNow.AddSeconds(10));
            Check(reply.Server == "ccic", "gRPC Ping 调用成功");
            Check(reply.Protocol == 1, "gRPC 协议版本正确");
        }
        catch (Exception ex)
        {
            Check(false, $"gRPC 调用失败：{ex.Message}");
        }
        finally
        {
            await channel.ShutdownAsync();
            await server.ShutdownAsync();
        }
    }

    private sealed class TestCcicService : CyreneClassIslandConnector.Grpc.CCIC.CCICBase
    {
        public override Task<CyreneClassIslandConnector.Grpc.PingReply> Ping(
            CyreneClassIslandConnector.Grpc.PingRequest request,
            global::Grpc.Core.ServerCallContext context)
        {
            return Task.FromResult(new CyreneClassIslandConnector.Grpc.PingReply
            {
                Server = "ccic",
                Protocol = 1,
                ServerTime = DateTime.Now.ToString("HH:mm:ss"),
                State = "none",
                InstanceId = "smoke"
            });
        }
    }

    private static async Task SendAsync(ClientWebSocket client, JsonObject payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        await client.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static async Task<JsonNode?> ReceiveAsync(ClientWebSocket client)
    {
        var buffer = new byte[16 * 1024];
        var builder = new MemoryStream();
        while (true)
        {
            var result = await client.ReceiveAsync(buffer, CancellationToken.None);
            builder.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        var text = Encoding.UTF8.GetString(builder.ToArray());
        return JsonNode.Parse(text);
    }

    private static void Pass(string message) => Console.WriteLine($"  ✓ {message}");

    private static void Check(bool condition, string message)
    {
        if (condition)
        {
            Pass(message);
            return;
        }

        _failures++;
        Console.WriteLine($"  ✗ {message}");
    }
}
