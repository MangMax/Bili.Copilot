// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.Extensions.Logging;

namespace BiliCopilot.UI.Resolvers;

/// <summary>
/// 后台效率模式的协调器：只负责状态判定与去抖，平台调用经由注入的动作完成，便于单元测试替换.
/// </summary>
internal sealed class BackgroundPowerManager
{
    private readonly Func<bool> _isForeground;
    private readonly Func<bool> _hasActivePlayback;
    private readonly Func<bool, bool> _apply;
    private readonly ILogger? _logger;
    private bool _isEnabled;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackgroundPowerManager"/> class.
    /// </summary>
    /// <param name="isForeground">主窗口是否可见且未最小化.</param>
    /// <param name="hasActivePlayback">是否存在活动播放（连接/缓冲/寻位/播放中）.</param>
    /// <param name="apply">应用或退出效率模式，返回平台调用是否成功.</param>
    /// <param name="logger">日志.</param>
    internal BackgroundPowerManager(Func<bool> isForeground, Func<bool> hasActivePlayback, Func<bool, bool> apply, ILogger? logger = null)
    {
        _isForeground = isForeground;
        _hasActivePlayback = hasActivePlayback;
        _apply = apply;
        _logger = logger;
    }

    /// <summary>
    /// 当前是否处于效率模式.
    /// </summary>
    internal bool IsEnabled => _isEnabled;

    /// <summary>
    /// 仅当应用完全退到后台（窗口不可见或最小化）且没有任何活动播放时才进入效率模式；
    /// 恢复前台或开始播放（含后台听视频）立即退出.
    /// </summary>
    internal static bool ShouldUseEfficiencyMode(bool isWindowVisible, bool hasActivePlayback)
        => !isWindowVisible && !hasActivePlayback;

    /// <summary>
    /// 依据最新状态重估并切换效率模式；状态未变化时不会重复调用平台接口.
    /// </summary>
    internal void Update()
    {
        var desired = ShouldUseEfficiencyMode(_isForeground(), _hasActivePlayback());
        if (desired == _isEnabled)
        {
            return;
        }

        if (_apply(desired))
        {
            _isEnabled = desired;
            if (_logger?.IsEnabled(LogLevel.Information) == true)
            {
                _logger.LogInformation("Process efficiency mode {State}: window background and no active playback.", desired ? "enabled" : "disabled");
            }
        }
    }

    /// <summary>
    /// 释放时若仍处于效率模式则退出，避免进程在异常路径下保持空闲优先级.
    /// </summary>
    internal void Release()
    {
        if (_isEnabled && _apply(false))
        {
            _isEnabled = false;
        }
    }
}
