/*
檔案整體說明

目的與定位：以離線替身驗證 G1-4 宮格換版流程，保護線上切換期間所有使用者仍有
可用宮格，並確認新版完成驗證前不移除舊版。測試只涵蓋 Core 協調順序，不連接 LINE、
D365、F4 工作排程器或測試站。

主要功能與流程：成功案例記錄建立新版、切換會員、確認切換、刪除舊版的呼叫序列；
故障案例分別在每個步驟注入例外或取消，斷言後續步驟不執行，尤其切換或確認失敗時
不會刪除舊版。以不同 Channel／教會識別驗證作業範圍，並拒絕空白或與舊版相同的新 ID。

保護契約與故障注入：`MenuSwap_UsersAlwaysHaveMenu` 保護先建立、後切換、確認後才刪舊版；
每個替身故障均以精確呼叫清單及原始例外斷言驗證。取消測試使用呼叫端 token 並確認取消
傳遞至目前操作；這些離線測試不代表 LINE／D365 實機通過。

使用邊界與維護：所有測試 owner 均為方法區域內的純記錄替身，協調器僅借用該替身，
沒有工作、計時器或連線需清理；動作實作若新增外部資源，測試必須提供明確清理並驗證排空。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.MenuSets;

/// <summary>以合成動作和故障注入驗證換版工作流的順序、失敗邊界及租戶範圍。</summary>
public sealed class MenuSwapOrchestratorTests
{
    private static readonly string[] SuccessfulCalls = { "create", "switch", "confirm", "delete" };
    private static readonly string[] CreateFailedCalls = { "create" };
    private static readonly string[] SwitchFailedCalls = { "create", "switch" };
    private static readonly string[] ConfirmationFailedCalls = { "create", "switch", "confirm" };
    private static readonly string[] CancelledAfterCreateCalls = { "create", "cleanup" };

    /// <summary>只有新版建立、會員切換及切換讀回均完成後，才可刪除舊版。</summary>
    [Fact]
    public async Task MenuSwap_UsersAlwaysHaveMenu()
    {
        var actions = new RecordingMenuSwapActions();
        var orchestrator = new MenuSwapOrchestrator(actions);
        var channelId = Guid.NewGuid();
        var churchId = Guid.NewGuid();

        var replacementId = await orchestrator.SwapAsync(
            channelId, churchId, "richmenu-old", CancellationToken.None);

        Assert.Equal("richmenu-new", replacementId);
        Assert.Equal(SuccessfulCalls, actions.Calls);
        Assert.Equal(channelId, actions.ChannelId);
        Assert.Equal(churchId, actions.ChurchId);
        Assert.True(actions.ReplacementExists);
        Assert.False(actions.PreviousVersionExists);
    }

    /// <summary>建立新版失敗時保留舊版，且不執行任何使用者切換或清理。</summary>
    [Fact]
    public async Task MenuSwap_CreateFailure_PreservesPreviousVersion()
    {
        var actions = new RecordingMenuSwapActions { FailureAt = "create" };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", CancellationToken.None));

        Assert.Equal(CreateFailedCalls, actions.Calls);
    }

    /// <summary>切換只完成部分會員時不得刪除舊版，讓已切換與未切換者都有可用宮格。</summary>
    [Fact]
    public async Task MenuSwap_SwitchFailure_PreservesBothVersions()
    {
        var actions = new RecordingMenuSwapActions { FailureAt = "switch" };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", CancellationToken.None));

        Assert.Equal(SwitchFailedCalls, actions.Calls);
        Assert.True(actions.SomeMemberSwitched);
        Assert.True(actions.ReplacementExists);
        Assert.True(actions.PreviousVersionExists);
    }

    /// <summary>會員切換讀回無法確認時停止流程，舊版仍保留供未切換會員使用。</summary>
    [Fact]
    public async Task MenuSwap_ConfirmationFailure_DoesNotDeletePreviousVersion()
    {
        var actions = new RecordingMenuSwapActions { FailureAt = "confirm" };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", CancellationToken.None));

        Assert.Equal(ConfirmationFailedCalls, actions.Calls);
        Assert.True(actions.ReplacementExists);
        Assert.True(actions.PreviousVersionExists);
    }

    /// <summary>刪除失敗時保留原始例外，且不重試或隱藏舊版清理結果未知。</summary>
    [Fact]
    public async Task MenuSwap_DeleteFailure_PropagatesWithoutRetry()
    {
        var actions = new RecordingMenuSwapActions { FailureAt = "delete" };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", CancellationToken.None));

        Assert.Equal(SuccessfulCalls, actions.Calls);
        Assert.True(actions.ReplacementExists);
        Assert.True(actions.PreviousVersionExists);
    }

    /// <summary>新版識別缺失或等同舊版時拒絕切換，避免指向不存在或未改版的目標。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("richmenu-old")]
    public async Task MenuSwap_InvalidReplacementId_FailsBeforeSwitch(string replacementId)
    {
        var actions = new RecordingMenuSwapActions { ReplacementId = replacementId };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", CancellationToken.None));

        Assert.Equal(CreateFailedCalls, actions.Calls);
    }

    /// <summary>取消由呼叫端提供且傳遞至當前動作；取消後不接續會員切換或刪除。</summary>
    [Fact]
    public async Task MenuSwap_Cancellation_StopsBeforeNextStep()
    {
        using var cancellation = new CancellationTokenSource();
        var actions = new RecordingMenuSwapActions { CancelAfterCreate = true, Cancellation = cancellation };
        var orchestrator = new MenuSwapOrchestrator(actions);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", cancellation.Token));

        Assert.Equal(CancelledAfterCreateCalls, actions.Calls);
        Assert.True(actions.ReceivedCancellation);
        Assert.False(actions.CleanupReceivedCancellation);
        Assert.False(actions.ReplacementExists);
    }

    /// <summary>取消後清理若無法刪除或持久排隊，必須同時保留取消與清理例外供告警 owner 處理。</summary>
    [Fact]
    public async Task MenuSwap_CleanupFailure_PreservesCancellationAndCleanupFault()
    {
        using var cancellation = new CancellationTokenSource();
        var actions = new RecordingMenuSwapActions
        {
            CancelAfterCreate = true,
            Cancellation = cancellation,
            FailureAt = "cleanup"
        };
        var orchestrator = new MenuSwapOrchestrator(actions);

        var exception = await Assert.ThrowsAsync<AggregateException>(() => orchestrator.SwapAsync(
            Guid.NewGuid(), Guid.NewGuid(), "richmenu-old", cancellation.Token));

        Assert.Contains(exception.InnerExceptions, item => item is OperationCanceledException);
        Assert.Contains(exception.InnerExceptions, item => item is InvalidOperationException);
        Assert.True(actions.ReplacementExists);
        Assert.True(actions.PreviousVersionExists);
    }

    private sealed class RecordingMenuSwapActions : IMenuSwapActions
    {
        public List<string> Calls { get; } = new List<string>();
        public string ReplacementId { get; set; } = "richmenu-new";
        public string? FailureAt { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
        public bool CancelAfterCreate { get; set; }
        public bool ReceivedCancellation { get; private set; }
        public bool CleanupReceivedCancellation { get; private set; }
        public Guid ChannelId { get; private set; }
        public Guid ChurchId { get; private set; }
        public bool ReplacementExists { get; private set; }
        public bool PreviousVersionExists { get; private set; } = true;
        public bool SomeMemberSwitched { get; private set; }

        public Task<string> CreateReplacementAsync(Guid channelId, Guid churchId, CancellationToken cancellationToken)
        {
            Record("create", channelId, churchId, cancellationToken);
            ThrowIfRequested("create", cancellationToken);
            ReplacementExists = !string.IsNullOrWhiteSpace(ReplacementId) && ReplacementId != "richmenu-old";
            if (CancelAfterCreate) Cancellation!.Cancel();
            return Task.FromResult(ReplacementId);
        }

        public Task DeleteUnlinkedReplacementAsync(Guid channelId, Guid churchId, string replacementId,
            CancellationToken cancellationToken)
        {
            Record("cleanup", channelId, churchId, cancellationToken);
            CleanupReceivedCancellation = cancellationToken.CanBeCanceled;
            ThrowIfRequested("cleanup", cancellationToken);
            ReplacementExists = false;
            return Task.CompletedTask;
        }

        public Task SwitchMembersAsync(Guid channelId, Guid churchId, string replacementId,
            CancellationToken cancellationToken)
        {
            Record("switch", channelId, churchId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailureAt == "switch")
            {
                SomeMemberSwitched = true;
                throw new InvalidOperationException("Injected partial menu switch failure.");
            }
            return Task.CompletedTask;
        }

        public Task ConfirmMembersUseReplacementAsync(Guid channelId, Guid churchId, string replacementId,
            CancellationToken cancellationToken)
        {
            Record("confirm", channelId, churchId, cancellationToken);
            ThrowIfRequested("confirm", cancellationToken);
            return Task.CompletedTask;
        }

        public Task DeletePreviousAsync(Guid channelId, Guid churchId, string previousMenuId,
            CancellationToken cancellationToken)
        {
            Record("delete", channelId, churchId, cancellationToken);
            ThrowIfRequested("delete", cancellationToken);
            PreviousVersionExists = false;
            return Task.CompletedTask;
        }

        private void Record(string operation, Guid channelId, Guid churchId, CancellationToken cancellationToken)
        {
            Calls.Add(operation);
            ChannelId = channelId;
            ChurchId = churchId;
            ReceivedCancellation |= cancellationToken.CanBeCanceled;
        }

        private void ThrowIfRequested(string operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailureAt == operation)
                throw new InvalidOperationException("Injected menu swap failure.");
        }
    }
}
