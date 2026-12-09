using BiliCopilot.UI.Controls.Danmaku;
using Xunit.Abstractions;

namespace BiliCopilot.MpvAss.Tests;

/// <summary>
/// Verify snapshot coverage for the ASS document builder: every key danmaku
/// family (rolling, reverse rolling, top, bottom, advanced positioning) plus
/// lane collision, filtering, density limiting and text escaping behavior.
/// The snapshots pin the exact libass input so renderer changes are reviewable.
/// </summary>
public sealed class MpvAssDocumentSnapshotTests(ITestOutputHelper testOutput)
{
    private readonly ITestOutputHelper _output = testOutput;

    private static MpvAssDanmakuStyle DefaultStyle(double area = 1, double opacity = 0.8, bool limit = true)
        => new("Microsoft YaHei UI", 1.2, true, opacity, 1, area, 6, true, true, true, limit, 1280, 720, 1);

    private static string Build(IEnumerable<MpvAssDanmakuItem> items, MpvAssDanmakuStyle? style = null, double aspect = 16d / 9)
        => MpvAssDanmakuDocument.Build(items, style ?? DefaultStyle(), aspect, CancellationToken.None, out _);

    [Fact]
    public Task RollingDanmakuLaneAllocation()
    {
        // 同一时间窗涌入多条滚动弹幕：必须分配到不同车道，车尾距小于
        // 碰撞间距的弹幕会被挤到下一车道或丢弃。
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "第一条滚动弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.0, 1, 22, "第二条滚动弹幕紧随其后", 0xFF4500),
            new MpvAssDanmakuItem(1.5, 1, 22, "第三条很长很长很长的滚动弹幕覆盖更广的宽度", 0x00FF00),
            new MpvAssDanmakuItem(8.0, 1, 22, "延迟入场互不干扰", 0xFFFFFF),
        };

        return Verify(Build(items));
    }

    [Fact]
    public Task ReverseRollingUsesOppositeDirection()
    {
        // mode 6 逆向滚动与 mode 1 同向才能共享车道；这里单独验证逆向的运动方向。
        var items = new[]
        {
            new MpvAssDanmakuItem(2.0, 6, 22, "逆向滚动弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(2.4, 1, 22, "正向滚动弹幕", 0xFFFFFF),
        };

        return Verify(Build(items));
    }

    [Fact]
    public Task TopAndBottomFixedDanmaku()
    {
        var items = new[]
        {
            new MpvAssDanmakuItem(3.0, 5, 22, "顶部固定弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(3.2, 5, 22, "第二条顶部弹幕", 0xFF0000),
            new MpvAssDanmakuItem(4.0, 4, 22, "底部固定弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(4.4, 4, 22, "第二条底部弹幕", 0x1E90FF),
        };

        return Verify(Build(items));
    }

    [Fact]
    public Task AdvancedPositionedDanmaku()
    {
        // mode 7 高级定位：绝对坐标、移动、旋转与透明度渐变。
        var moving = new MpvAssDanmakuItem(5.0, 7, 25, "高级移动弹幕", 0xFFFFFF)
        {
            StartX = 0.2,
            StartY = 0.3,
            IsStartXRelative = true,
            IsStartYRelative = true,
            EndX = 0.8,
            EndY = 0.3,
            IsEndXRelative = true,
            IsEndYRelative = true,
            DurationMs = 5000,
            TranslationDurationMs = 4000,
            TranslationDelayMs = 500,
            StartAlpha = 128,
            EndAlpha = 255,
            RotateZ = 30,
            RotateY = 15,
            HasOutline = false,
        };
        var fixedAdvanced = new MpvAssDanmakuItem(5.5, 7, 25, "高级固定弹幕", 0x00FFFF)
        {
            StartX = 300,
            StartY = 120,
            EndX = 300,
            EndY = 120,
            DurationMs = 3000,
        };

        return Verify(Build([moving, fixedAdvanced]));
    }

    [Fact]
    public Task FilteredModesAndEmptyTextAreDropped()
    {
        // 关闭顶部/底部后只保留滚动；空文本与未知 mode 不输出事件。
        var style = DefaultStyle() with { Top = false, Bottom = false };
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "保留的滚动弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.1, 5, 22, "被过滤的顶部弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.2, 4, 22, "被过滤的底部弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.3, 0, 22, "未知类型", 0xFFFFFF),
            new MpvAssDanmakuItem(1.4, 1, 22, "   ", 0xFFFFFF),
        };

        return Verify(Build(items, style));
    }

    [Fact]
    public Task EscapingKeepsAssControlCharactersInert()
    {
        // 反斜杠、花括号必须全角化，\N 仅在高级弹幕里保留为换行。
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "带{\\pos(1,1)}控制字符的\\N文本", 0xFFFFFF),
        };

        return Verify(Build(items));
    }

    [Fact]
    public Task DensityLimitCapsConcurrentRolling()
    {
        // 同刻灌入 30 条滚动弹幕：密度上限 20 时至少丢弃 10 条。
        var items = Enumerable.Range(0, 30)
            .Select(index => new MpvAssDanmakuItem(1.0, 1, 22, $"密度测试弹幕{index:D2}", 0xFFFFFF));

        _ = MpvAssDanmakuDocument.Build(items, DefaultStyle(), 16d / 9, CancellationToken.None, out var limited);
        _ = MpvAssDanmakuDocument.Build(items, DefaultStyle() with { Limit = false }, 16d / 9, CancellationToken.None, out var unlimited);
        Assert.True(limited < unlimited, $"limited={limited} unlimited={unlimited}");
        Assert.True(limited <= MpvAssDanmakuDocument.MaxConcurrentRolling, $"limited={limited}");
        return Verify($"limited={limited} unlimited={unlimited}");
    }

    [Fact]
    public Task NarrowWindowFontCompensation()
    {
        // 小窗（宽度不足 800 物理像素）触发 Win2D 对齐的字体收缩补偿。
        var style = DefaultStyle() with { PanelWidth = 480, PanelHeight = 270 };
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "小窗字体收缩", 0xFFFFFF),
        };

        return Verify(Build(items, style));
    }

    [Fact]
    public Task PortraitAspectRatioGeometry()
    {
        // 竖屏内容（9:16）：脚本宽度收窄，车道数减少。
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "竖屏滚动弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.0, 5, 22, "竖屏顶部弹幕", 0xFFFFFF),
        };

        return Verify(Build(items, aspect: 9d / 16));
    }

    [Fact]
    public Task ReducedAreaRestrictsLanes()
    {
        // 显示区域 1/4 时：顶部弹幕只能出现在前 1/4 高度，车道总数收缩。
        var style = DefaultStyle(area: 0.25);
        var items = new[]
        {
            new MpvAssDanmakuItem(1.0, 1, 22, "四分之一区域弹幕", 0xFFFFFF),
            new MpvAssDanmakuItem(1.0, 5, 22, "四分之一区域顶部", 0xFFFFFF),
        };

        return Verify(Build(items, style));
    }

    [Fact]
    public void BuildCostForHeavyPoolStaysBounded()
    {
        // 微基准：1 万条混合弹幕全量重建的托管侧成本。不做快照（时间不可复现）；
        // 数字写入测试输出，用作 issue 的 CPU 对比记录输入。
        var random = new Random(19792);
        var items = new MpvAssDanmakuItem[10000];
        for (var index = 0; index < items.Length; index++)
        {
            var mode = random.NextDouble() < 0.85 ? 1 : random.NextDouble() < 0.5 ? 5 : 4;
            items[index] = new MpvAssDanmakuItem(random.NextDouble() * 360, mode, 22,
                new string('弹', random.Next(4, 19)), (uint)random.Next(0x1000000));
        }

        var style = DefaultStyle();
        // 预热后测量：排除 JIT 成本，反映稳态重建开销。
        _ = MpvAssDanmakuDocument.Build(items, style, 16d / 9, CancellationToken.None, out _);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var document = MpvAssDanmakuDocument.Build(items, style, 16d / 9, CancellationToken.None, out var events);
        var milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        Assert.True(events > 0);
        Assert.True(document.Length > 0);
        _output.WriteLine($"events={events} bytes={document.Length} build-ms={milliseconds:0.0}");
        // 1 万条高密度弹幕在后台线程构建必须远快于一次 UI 帧预算的几百倍；
        // 这里只给一个很宽的正确性兜底，精确数字走诊断输出。
        Assert.True(milliseconds < 2000, $"build-ms={milliseconds:0.0}");
    }
}
