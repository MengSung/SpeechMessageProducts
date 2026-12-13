/*
檔案整體說明
目的與定位：驗證 G3-3 IServiceSlotStore 的 AddLaneB 組合註冊及 Published capability fail-closed 契約。
主要功能與流程：以固定 goodshepherd20 與其他組織組態組成 Host，確認正式 adapter 只在核定組織解析；
再注入完整的兩表 Published 合成形狀，呼叫名額讀取並驗證 adapter 先讀 capability，因原操作／Channel
關聯及同交易 receipt/outbox 權威缺件而拒絕，不查詢或寫入任何 D365 資料列。
使用邊界與資源生命週期：測試只使用記憶體 metadata、DI provider 與 scope，沒有 SDK 連線、LINE、Session、
背景工作或跨測例可變狀態。每個 provider、scope 與合成集合在測試結束時由 owner 釋放。
失敗與驗證：決定性斷言核對固定組織隔離、阻斷摘要及單次 capability 讀取；通過只表示離線組合契約成立，
不代表 goodshepherd20 已完成正式交易或 LiveGS2 驗收。
*/
#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>保護 G3-3 名額 adapter 的固定組織註冊與缺權威時拒絕資料 I/O 契約。</summary>
public sealed class D365ServiceSlotStoreCompositionTests
{
    private static readonly Guid Organization = D365ServiceSlotStore.GoodsShepherd20Organization;

    /// <summary>AddLaneB 僅在固定 goodshepherd20 組態解析 IServiceSlotStore。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("11111111-1111-1111-1111-111111111111", false)]
    public void AddLaneB_RegistersServiceSlotStoreOnlyForFixedOrganization(string organizationText, bool expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organizationText
        });
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", Guid.Parse(organizationText),
            "Server=localhost;Database=SlotStoreTests;Encrypt=True;TrustServerCertificate=False;"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());

        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetService<IServiceSlotStore>();

        if (expected) Assert.IsType<D365ServiceSlotStore>(store);
        else Assert.Null(store);
    }

    /// <summary>完整 Published 形狀仍因兩項未核定權威而 fail closed，且只讀一次 capability。</summary>
    [Fact]
    public async Task ReadSlotAsync_RejectsBeforeAnyRowIoWhenAuthoritiesAreMissing()
    {
        var reads = 0;
        var store = new D365ServiceSlotStore(_ =>
        {
            reads++;
            return CompleteShape();
        }, Organization);
        var command = new ServiceInvitationCommand(
            new ServiceSlotKey(Organization, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
            Guid.NewGuid(), 1, ServiceInvitationAction.Open, Guid.NewGuid(), Guid.Empty);

        var exception = await Assert.ThrowsAsync<D365ServiceSlotStoreUnavailableException>(() =>
            store.ReadSlotAsync(command, default));

        Assert.Equal(1, reads);
        Assert.Contains("original-operation-channel-correlation:unverified", exception.Blockers);
        Assert.Contains("slot-receipt-outbox-atomic-transaction:unverified", exception.Blockers);
    }

    /// <summary>重用完整 phase 11 候選快照，確保 composition 測試採用同一 metadata fail-closed fixture。</summary>
    private static Dictionary<string, D365ServiceEntityShape> CompleteShape() =>
        D365ServiceTransactionCapabilityTests.CompleteCandidateShape();
}
