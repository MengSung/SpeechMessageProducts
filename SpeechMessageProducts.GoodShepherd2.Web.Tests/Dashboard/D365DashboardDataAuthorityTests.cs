/*
檔案整體說明
目的與定位：G4-4 D365 營運快照資料端的來源一致性安全回歸測試。
主要功能與流程：使用嚴格合成 Dataverse manager 呼叫來源聚合介面，驗證目前缺少共同 DataBindingId、generation 與 UTC cutoff 時，
資料端在任何 SDK 租約或業務列查詢之前拒絕整批來源，避免發布由不同時點拼成的名額與額度數值。
使用邊界與維護：全程只建立記憶體替身與固定 goodshepherd20 純值範圍，不開連線、不碰 D365、SQL、LINE 或站台；
mock 由單一測試方法擁有，結束時驗證沒有呼叫，沒有背景工作或可保留資源。
失敗處理與驗證：測試要求明確 InvalidOperationException 並要求 manager 零互動；若實作開始讀取任何資料列，測試即失敗。
本測試證明安全拒絕邊界，不代表共同來源契約、Published schema 或 LiveGS2 已完成。
*/
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Dashboard;

/// <summary>保護 dashboard 在來源世代未核定時不得掃描或發布不一致數字。</summary>
public sealed class D365DashboardDataAuthorityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid PlatformAccount = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Published 快照只允許在同一 DataBindingId 內前進世代，重綁不可覆寫舊權威快照。</summary>
    [Fact]
    public void SnapshotTransition_RejectsDifferentDataBindingEvenWhenGenerationIsHigher()
    {
        var scope = new DashboardScope("GoodShepherd2", Organization, PlatformAccount);
        var current = new DashboardSnapshot(scope, Guid.Parse("22222222-2222-2222-2222-222222222222"), 8,
            DateTimeOffset.UnixEpoch, 10, 20);
        var next = current with
        {
            DataBindingId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Generation = 9
        };

        Assert.Throws<InvalidOperationException>(() => D365DashboardDataAuthority.ValidateTransition(current, next));
    }

    /// <summary>缺共同來源 fence 時拒絕聚合，且不取得 Dataverse 租約或讀取任何業務資料列。</summary>
    [Fact]
    public async Task ReadSourcesWithoutPublishedCommonGeneration_FailsBeforeDataverseLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var schedule = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var binding = new DashboardDataBinding(PlatformAccount, Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var authority = new D365DashboardDataAuthority(manager.Object, schedule, binding);
        var scope = new DashboardScope("GoodShepherd2", Organization, PlatformAccount);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => authority.ReadSourcesAsync(scope, CancellationToken.None));

        Assert.Contains("共同 DataBindingId", error.Message, StringComparison.Ordinal);
        manager.VerifyNoOtherCalls();
    }
}
