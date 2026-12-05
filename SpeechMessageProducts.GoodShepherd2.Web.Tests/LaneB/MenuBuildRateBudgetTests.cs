/*
檔案整體說明

目的與定位：驗證 MenuBuildRateBudget 將線 B 的建立／刪除操作與伺服器 Channel 範圍
傳給共用 F4 介面。測試使用方法區域內記錄替身，不啟動 Hangfire、SQL、LINE 或 D365。

主要功能與流程：分別請求建立與刪除額度，斷言固定 GoodShepherd2 產品、完整 Channel GUID、
正確 operation 名稱均傳入；另外注入空 GUID，確認 SQL/F4 入口在此之前未被呼叫。

保護契約與故障注入：精確捕捉兩種 operation，並以零呼叫斷言拒絕無效 Channel。
替身只保存測試方法區域內的純值列表，不有任務、計時器、連線或取消註冊，沒有外部資源需清理；
所有工作在本方法 await 完成。這些替身測試不宣稱 F4 SQL 並行配額或實機 LINE 限流通過。

使用邊界與維護：測試 GUID 是合成值，不具授權意義；實際呼叫端必須先核對所屬 Channel，並在
F4 回 false 時停止操作及等待持久工作延期。上限由共用 F4 測試保護。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以純記錄替身驗證線 B 傳入 F4 的完整作用範圍。</summary>
public sealed class MenuBuildRateBudgetTests
{
    /// <summary>建立與刪除分別傳遞穩定的操作鍵及完整產品／Channel 分區識別。</summary>
    [Fact]
    public async Task RateBudget_CreateAndDelete_UseOperationAndCompleteChannelScope()
    {
        var channelId = Guid.NewGuid();
        var inner = new RecordingChannelRateBudget();
        var rateBudget = new MenuBuildRateBudget(inner);

        Assert.True(await rateBudget.TryAcquireCreateAsync(channelId, CancellationToken.None));
        Assert.True(await rateBudget.TryAcquireDeleteAsync(channelId, CancellationToken.None));

        Assert.Collection(inner.Calls,
            call => Assert.Equal((GoodShepherd2Product.Name, channelId.ToString("N"), "richmenu-create"), call),
            call => Assert.Equal((GoodShepherd2Product.Name, channelId.ToString("N"), "richmenu-delete"), call));
    }

    /// <summary>空 Channel 識別在進入 F4 配額 owner 前拒絕。</summary>
    [Fact]
    public async Task RateBudget_EmptyChannel_IsRejectedBeforeF4Call()
    {
        var inner = new RecordingChannelRateBudget();
        var rateBudget = new MenuBuildRateBudget(inner);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            rateBudget.TryAcquireCreateAsync(Guid.Empty, CancellationToken.None));

        Assert.Empty(inner.Calls);
    }

    /// <summary>單案記錄替身，只保留已等待的純值呼叫，沒有外部資源。</summary>
    private sealed class RecordingChannelRateBudget : IChannelRateBudget
    {
        public List<(string Product, string Channel, string Operation)> Calls { get; } = new();

        public Task<bool> TryAcquireAsync(string product, string channelKey, string operation,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((product, channelKey, operation));
            return Task.FromResult(true);
        }
    }
}
