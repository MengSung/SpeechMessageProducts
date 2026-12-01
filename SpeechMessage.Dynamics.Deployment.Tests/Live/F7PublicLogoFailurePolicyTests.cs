/*
檔案整體說明
目的與定位：驗證 F7 失敗補償政策在安全已知結果與未知遠端結果之間的邊界。
主要功能與流程：以固定旗標注入尚未開始、發布成功、發布逾時、Logo 更新未確認及 F5 已開始等案例，斷言只有可安全回復的情境允許後續清理。
使用邊界與維護：測試不連線、不建立租戶、不開啟檔案或背景工作。每個斷言直接對應跨程序取消、寫入未知及推播未知時不得盲刪的契約。
*/
using System;
using LineMessagingProcessor.Core.Gateway;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>補償政策的決定性離線測試。</summary>
public sealed class F7PublicLogoFailurePolicyTests
{
    /// <summary>租戶已建立但尚未開始任何遠端寫入時，可以安全清理。</summary>
    [Fact]
    public void KnownTenantCreationOnly_AllowsCompensation() =>
        Assert.True(F7PublicLogoFailurePolicy.CanCompensate(true, false, false, false, false, false));

    /// <summary>發布成功且後續只讀驗證失敗時，可以移除已確認的檔案並清理租戶。</summary>
    [Fact]
    public void ConfirmedPublicationWithoutWrite_AllowsCompensation() =>
        Assert.True(F7PublicLogoFailurePolicy.CanCompensate(true, true, true, false, false, false));

    /// <summary>發布程序逾時或 Logo 條件更新未確認時，拒絕自動清理未知結果。</summary>
    [Theory]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(true, true, true, true, true, true)]
    public void UnknownRemoteResult_RefusesCompensation(bool tenantCreated, bool publicationAttempted, bool published,
        bool logoUpdateAttempted, bool logoUpdated, bool sendAttempted) =>
        Assert.False(F7PublicLogoFailurePolicy.CanCompensate(tenantCreated, publicationAttempted, published,
            logoUpdateAttempted, logoUpdated, sendAttempted));
    /// <summary>F5 的正式前置拒絕列且獨立觀察器沒有送出，才能交給按版本清理。</summary>
    [Fact]
    public void DefiniteRejection_RequiresZeroWireAttemptsAndExactOutcome()
    {
        var id = Guid.ParseExact("77777777777777777777777777777777", "N");
        SendBatchSummary[] rows = [new(id, 1, SendRecordOutcome.Rejected)];
        Assert.True(F7PublicLogoFailurePolicy.TryGetRejectedRecord(0, false, PushRejectedReason.ForeignRecipient, rows, 0, out Guid record));
        Assert.Equal(id, record);
        Assert.False(F7PublicLogoFailurePolicy.TryGetRejectedRecord(0, false, PushRejectedReason.ForeignRecipient, rows, 1, out _));
        Assert.False(F7PublicLogoFailurePolicy.TryGetRejectedRecord(0, true, PushRejectedReason.ForeignRecipient, rows, 0, out _));
        Assert.False(F7PublicLogoFailurePolicy.TryGetRejectedRecord(0, false, PushRejectedReason.PayloadConflict, rows, 0, out _));
        Assert.False(F7PublicLogoFailurePolicy.TryGetRejectedRecord(0, false, PushRejectedReason.ForeignRecipient,
            [new(id, 1, SendRecordOutcome.Uncertain)], 0, out _));
    }
}
