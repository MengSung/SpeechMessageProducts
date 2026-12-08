/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 Dataverse 綁定資料端的範圍、F3 配發 CAS 及取消守門。
 * 主要流程：使用獨立 D365AdminBindingStore 與嚴格 SDK manager 替身，驗證錯誤主體與預先取消在取 lease 前停止，
 * 並檢查 F3 帳戶同值 RowVersion 更新會成為邀請兌換交易的可序列化首項。
 * 使用邊界與不變條件：測試只用合成 GUID、固定測試組織、合成 versionnumber／RowVersion 與空白秘密設定，
 * 不建置外部連線、不使用 F12 事件、不連 D365、不建立或修改資料列；測試只驗 SDK request 形狀，不冒充實機競爭結果。
 * 故障注入與決定性斷言：嚴格替身拒絕任何未預期 lease；F3 guard 必須使用帳戶原 RowVersion、保留原 slot lookup、
 * 採 IfRowVersionMatches；缺少或格式錯誤版本及錯 scope 必須 fail closed。
 * 資源生命週期：預先取消與錯誤主體斷言 Acquire 為零；其他測試只建立記憶體 Entity，沒有待釋放工作、連線或 stream。
 */
using Moq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護錯誤主體及取消不會建立 D365 lease 的 G1-5 生命週期契約。</summary>
public sealed class D365AdminBindingStoreTests
{
    private static readonly Guid TestOrganization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Channel = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    /// <summary>錯誤 LINE 主體必須在 F3 查詢及 SDK lease 前拒絕，不能依輸入值連接或讀取任何教會資料。</summary>
    [Fact]
    public async Task EnsureBinding_InvalidSubject_ReturnsNullWithoutAcquiringLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var store = CreateStore(manager.Object);
        var redemption = new AdminInviteRedemption(Guid.NewGuid(), Church, Channel, "U-not-a-canonical-id");

        var result = await store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.Null(result);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>呼叫端取消必須在排程權威查詢與 SDK lease 之前傳遞，不能留下等待中的資源。</summary>
    [Fact]
    public async Task EnsureBinding_PreCanceledRequest_ThrowsWithoutAcquiringLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var store = CreateStore(manager.Object);
        var redemption = new AdminInviteRedemption(Guid.NewGuid(), Church, Channel,
            "U0123456789abcdef0123456789abcdef");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.EnsureBindingAsync(redemption, cancellation.Token));

        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>F3 帳戶 RowVersion 必須作為交易首項 CAS，且只重寫當次讀回的原名額 Lookup。</summary>
    [Fact]
    public void CurrentChannelGuard_UsesAccountVersionAndPreservesOriginalSlot()
    {
        var slot = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
        var account = new Entity("account", Church)
        {
            RowVersion = "41",
            ["new_channelslot"] = new EntityReference("new_channelslot", slot)
        };

        var guard = D365AdminBindingStore.CreateCurrentChannelGuard(account, Church);

        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, guard.ConcurrencyBehavior);
        Assert.Equal(Church, guard.Target.Id);
        Assert.Equal("41", guard.Target.RowVersion);
        Assert.Equal(slot, guard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.Id);
        Assert.Equal("new_channelslot", guard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.LogicalName);
    }

    /// <summary>只有正式正 RowVersion 可形成 F3 同交易守門，缺失／無效版本或錯教會都不得寫入。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("not-a-version")]
    public void CurrentChannelGuard_RejectsMissingOrInvalidVersion(string? version)
    {
        var account = new Entity("account", Church)
        {
            ["new_channelslot"] = new EntityReference("new_channelslot", Channel)
        };
        if (version is not null) account.RowVersion = version;

        Assert.Throws<InvalidOperationException>(() =>
            D365AdminBindingStore.CreateCurrentChannelGuard(account, Church));
        Assert.Throws<InvalidOperationException>(() =>
            D365AdminBindingStore.CreateCurrentChannelGuard(account, Guid.NewGuid()));
    }

    /// <summary>若 SDK 只投影 versionnumber，仍以正規不變文化形成同一 RowVersion 比對值。</summary>
    [Fact]
    public void CurrentChannelGuard_UsesNumericVersionProjectionWhenRowVersionPropertyIsEmpty()
    {
        var account = new Entity("account", Church)
        {
            ["versionnumber"] = 73L,
            ["new_channelslot"] = new EntityReference("new_channelslot", Channel)
        };

        var guard = D365AdminBindingStore.CreateCurrentChannelGuard(account, Church);

        Assert.Equal("73", guard.Target.RowVersion);
    }

    /// <summary>每個案例各自擁有固定測試部署快照，取消案例不會初始化或開啟 SQL／D365 client。</summary>
    private static D365AdminBindingStore CreateStore(IDataverseConnectionManager manager)
    {
        var deployment = new SchedulingOptions("GoodShepherd2", TestOrganization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var liff = new LiffOptions("synthetic-liff", "2012805991", "");
        var channels = new MenuJobChannelAuthority(manager, deployment, liff);
        return new D365AdminBindingStore(manager, channels, deployment, TimeProvider.System);
    }
}
