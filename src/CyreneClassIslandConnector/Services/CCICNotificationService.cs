using System.Text.Json.Nodes;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using ClassIsland.Shared.Models.Notification;
using NotificationRequest = ClassIsland.Core.Models.Notification.NotificationRequest;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// CCIC 提醒提供方。所有经由昔连请求的提醒都会挂在这个提供方下。
/// <para>
/// ClassIsland 的 <c>AddNotificationProvider</c> 只把提供方注册为 <see cref="Microsoft.Extensions.Hosting.IHostedService"/>，
/// 容器里没有具体类型的注册项，因此这里用静态引用把唯一实例暴露给 <see cref="CCICNotificationService"/>。
/// </para>
/// </summary>
[NotificationProviderInfo("7C5E1A2B-93D4-4F18-9B62-0D3A5F8E4C11", "昔连",
    "\ue561", "由 Cyrene 系列程序（昔时、随机点名器等）通过昔连请求播放的提醒。")]
public class CCICNotificationProvider : NotificationProviderBase
{
    /// <summary>当前提供方实例（由宿主在启动时创建，全局唯一）。</summary>
    public static CCICNotificationProvider? Instance { get; private set; }

    public CCICNotificationProvider()
    {
        Instance = this;
    }
}

/// <summary>
/// 通知播放服务：负责解析参数、构建提醒、串行播放并对外发布事件。
/// </summary>
public class CCICNotificationService
{
    private readonly SemaphoreSlim _playLock = new(1, 1);
    private readonly LinkedList<JsonObject> _history = new();
    private int _sequence;

    public CCICNotificationService()
    {
    }

    /// <summary>当前是否正在播放昔连发起的提醒。</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>最近一条通知的简短描述，用于 Dock 组件展示。</summary>
    public string LastSummary { get; private set; } = "";

    /// <summary>通知播放完毕时触发（携带 notificationId 与来源）。</summary>
    public event EventHandler<CCICNotificationCompletedEventArgs>? NotificationCompleted;

    /// <summary>
    /// 播放一条通知。<paramref name="waitForFinish"/> 为 true 时会等待播放结束再返回。
    /// </summary>
    public async Task<JsonObject> NotifyAsync(CCICNotificationRequest request, bool waitForFinish)
    {
        var id = $"n{Interlocked.Increment(ref _sequence)}-{DateTime.Now:HHmmss}";
        var titleSeconds = Clamp(request.TitleDuration, 1, 60, 5);
        var contentSeconds = Clamp(request.ContentDuration, 1, 120, 20);
        var speech = request.Speech;

        // Avalonia 的 IconSource / Brush 都带 UI 线程亲和性，必须在 UI 线程创建，
        // 否则宿主会抛 "Call from invalid thread"，通知直接发不出去。
        var notification = await Dispatcher.UIThread.InvokeAsync(() => new NotificationRequest
        {
            MaskContent = NotificationContent.CreateTwoIconsMask(
                string.IsNullOrWhiteSpace(request.Title) ? "昔连" : request.Title,
                leftIcon: "\ue7c3",
                rightIcon: "\ue224",
                factory: content =>
                {
                    content.Duration = TimeSpan.FromSeconds(titleSeconds);
                    content.IsSpeechEnabled = false;
                    if (request.Emphasize)
                    {
                        content.Color = new SolidColorBrush(Color.Parse("#F58FBF"));
                    }
                }),
            OverlayContent = CreateOverlayContent(request.Content ?? "", contentSeconds, speech),
            RequestNotificationSettings = new NotificationSettings
            {
                IsSettingsEnabled = true,
                IsNotificationEnabled = true,
                IsSpeechEnabled = speech,
                IsNotificationTopmostEnabled = request.Topmost || request.Emphasize,
                IsNotificationEffectEnabled = true,
                IsNotificationSoundEnabled = false
            }
        });

        LastSummary = $"{request.Source} → {request.Title}";
        AddHistory(id, request);

        if (!waitForFinish)
        {
            _ = PlayAsync(notification, id, request);
            return new JsonObject
            {
                ["notificationId"] = id,
                ["accepted"] = true,
                ["titleDuration"] = titleSeconds,
                ["contentDuration"] = contentSeconds
            };
        }

        await _playLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await PlayCoreAsync(notification, id, request).ConfigureAwait(false);
        }
        finally
        {
            _playLock.Release();
        }

        return new JsonObject
        {
            ["notificationId"] = id,
            ["accepted"] = true,
            ["finished"] = true,
            ["titleDuration"] = titleSeconds,
            ["contentDuration"] = contentSeconds
        };
    }

    /// <summary>
    /// 构建提醒正文：普通正文用简单文本模板；超过 <see cref="CCICNotificationText.RollingThreshold"/> 时
    /// 改用滚动文本模板，避免单行省略号把长名单截掉。
    /// </summary>
    private static NotificationContent CreateOverlayContent(string text, int contentSeconds, bool speech)
    {
        var duration = TimeSpan.FromSeconds(contentSeconds);
        var speechContent = StripDecorations(text);
        void Configure(NotificationContent content)
        {
            content.Duration = duration;
            content.IsSpeechEnabled = speech;
            content.SpeechContent = speechContent;
        }

        return CCICNotificationText.ShouldRoll(text)
            ? NotificationContent.CreateRollingTextContent(text, duration, CCICNotificationText.RollingRepeatCount, Configure)
            : NotificationContent.CreateSimpleTextContent(text, Configure);
    }

    /// <summary>取消正在播放的昔连提醒。</summary>
    public void CancelCurrent()
    {
        Current?.Cancel();
    }

    private NotificationRequest? Current { get; set; }

    private async Task PlayAsync(NotificationRequest notification, string id, CCICNotificationRequest request)
    {
        await _playLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await PlayCoreAsync(notification, id, request).ConfigureAwait(false);
        }
        finally
        {
            _playLock.Release();
        }
    }

    private async Task PlayCoreAsync(NotificationRequest notification, string id, CCICNotificationRequest request)
    {
        IsPlaying = true;
        Current = notification;
        try
        {
            var provider = CCICNotificationProvider.Instance;
            if (provider == null)
            {
                System.Diagnostics.Debug.WriteLine("[CCIC] 提醒提供方尚未就绪，跳过本次播放。");
                return;
            }

            await provider.ShowNotificationAsync(notification).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 播放提醒失败：{ex}");
        }
        finally
        {
            IsPlaying = false;
            Current = null;
            NotificationCompleted?.Invoke(this, new CCICNotificationCompletedEventArgs
            {
                NotificationId = id,
                Source = request.Source,
                FinishedAt = DateTime.Now
            });
        }
    }

    private void AddHistory(string id, CCICNotificationRequest request)
    {
        _history.AddFirst(new JsonObject
        {
            ["id"] = id,
            ["source"] = request.Source,
            ["title"] = request.Title,
            ["content"] = request.Content,
            ["time"] = DateTime.Now.ToString("HH:mm:ss"),
            ["emphasize"] = request.Emphasize,
            ["speech"] = request.Speech
        });

        while (_history.Count > 20)
        {
            _history.RemoveLast();
        }
    }

    /// <summary>最近通知记录（最新在前）。</summary>
    public JsonArray GetHistory()
    {
        var array = new JsonArray();
        foreach (var node in _history)
        {
            array.Add(node.DeepClone());
        }

        return array;
    }

    private static int Clamp(int value, int min, int max, int fallback)
    {
        if (value <= 0)
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
    }

    /// <summary>语音朗读时去掉装饰性符号，避免念出"♪"。</summary>
    internal static string StripDecorations(string text)
    {
        return text
            .Replace("♪", "")
            .Replace("~", "")
            .Replace("～", "")
            .Trim();
    }
}

/// <summary>通知请求参数。</summary>
public class CCICNotificationRequest
{
    public string Title { get; set; } = "抽取结果";
    public int TitleDuration { get; set; } = 5;
    public string Content { get; set; } = "";
    public int ContentDuration { get; set; } = 20;
    public bool Speech { get; set; }
    public bool Emphasize { get; set; }
    public bool Topmost { get; set; }
    public string Source { get; set; } = "unknown";
}

/// <summary>通知播放完成事件参数。</summary>
public class CCICNotificationCompletedEventArgs : EventArgs
{
    public string NotificationId { get; init; } = "";
    public string Source { get; init; } = "";
    public DateTime FinishedAt { get; init; }
}
