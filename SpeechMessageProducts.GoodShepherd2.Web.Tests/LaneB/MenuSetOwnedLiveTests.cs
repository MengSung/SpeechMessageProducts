/*
檔案整體說明
目的與定位：G1-4 以正式 D365MenuSetStore 驗證 g201 自有宮格表的四欄鍵、六態與同鍵重送。
主要功能與流程：安全入口持有 goodshepherd20 鎖，沿用測試站 T01 配發權威與 F12 清冊。建立隨機版次，
確認重送仍指向相同主鍵，讀回本輪內容後以 RowVersion 刪除，再依四欄鍵確認零殘留。
使用邊界與維護：限資料層，不呼叫 LINE 或容量帳。每案有三分鐘期限，組態與 DI 容器由本案逆序釋放，
取消後仍以獨立清理期限對帳，遇異動則拒絕清理並保留本輪識別。測試僅輸出本輪版次與主鍵。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>只在安全入口選取自有表案例時操作本輪新版本，跨包配發僅作唯讀核對。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-4-Rows")]
public sealed class MenuSetOwnedLiveTests(ITestOutputHelper output)
{
    /// <summary>同版連寫兩次必須回原主鍵，若回應遺失只按原四欄鍵查回並條件清理。</summary>
    [Fact]
    public async Task MenuSet_UpsertReplayReadAndRemoveExactVersion()
    {
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Equal("G1-4-Rows", Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        var held = File.ReadAllText(Path.Combine(common, "SpeechMessage", "lanes", "gs2", "test-env-d365.lock"));
        Assert.StartsWith("lane=B wp=G1-4-Rows start=", held, StringComparison.Ordinal);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var church = AttendanceLiveTests.ReadF12Account();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var org = D365CareSchemaCapability.GoodsShepherd20Organization;
        var deployment = new SchedulingOptions("GoodShepherd2", org, "Server=127.0.0.1,1;Database=unused;Connect Timeout=1");
        var authority = new MenuJobChannelAuthority(manager, deployment, RegistrationDraftLiveTests.ReadPublicT01Options());
        if (authority.ResolveRegistrationScope("g201", ct) is not { } scope || scope.ChurchId != church)
            throw new InvalidOperationException("g201 配發與 T01 不一致。");
        const string role = "①";
        var version = "B14-" + Guid.NewGuid().ToString("N")[..28];
        output.WriteLine("g201 version={0}", version);
        Guid created = Guid.Empty;
        bool attempted = false;
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                AttendanceLiveTests.VerifyTestChurch(sdk, church, ct);
                var store = D365MenuSetStore.OpenPublished(sdk, church, scope.ChannelId, ct);
                Assert.Null(store.ReadCreateAttempt(role, version, ct));
                attempted = true;
                created = store.Upsert(role, version, D365MenuSetState.Creating, null, null, null, null, ct);
                Assert.NotEqual(Guid.Empty, created);
                Assert.Equal(created, store.Upsert(role, version, D365MenuSetState.Creating, null, null, null, null, ct));
                Assert.Equal(new D365MenuSetRecord(created, church, scope.ChannelId, role, version,
                    null, null, null, D365MenuSetState.Creating, null), store.ReadCreateAttempt(role, version, ct));
                output.WriteLine("new_menuset={0:D} replay=1", created);
                return true;
            }, ct);
        }
        finally
        {
            if (attempted)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
                {
                    AttendanceLiveTests.VerifyTestChurch(sdk, church, cleanup.Token);
                    var states = D365MenuSetStore.ReadPublishedStates(sdk, cleanup.Token);
                    var query = new QueryExpression("new_menuset")
                    {
                        TopCount = 2,
                        ColumnSet = new ColumnSet("new_name", "new_menustate", "new_richmenuid", "new_aliasid",
                            "new_imagehash", "new_lasterror", "versionnumber")
                    };
                    query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
                    query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, scope.ChannelId);
                    query.Criteria.AddCondition("new_menurole", ConditionOperator.Equal, role);
                    query.Criteria.AddCondition("new_templateversion", ConditionOperator.Equal, version);
                    var rows = sdk.RetrieveMultiple(query);
                    Assert.False(rows.MoreRecords);
                    if (rows.Entities.Count > 0)
                    {
                        var row = Assert.Single(rows.Entities);
                        Assert.True(created == Guid.Empty || created == row.Id);
                        Assert.Equal($"{church:N}-{role}-{version}", row.GetAttributeValue<string>("new_name"));
                        Assert.Equal(states[D365MenuSetState.Creating], row.GetAttributeValue<OptionSetValue>("new_menustate").Value);
                        Assert.False(row.Contains("new_richmenuid") || row.Contains("new_aliasid") ||
                            row.Contains("new_imagehash") || row.Contains("new_lasterror"));
                        Assert.False(string.IsNullOrEmpty(row.RowVersion));
                        sdk.Execute(new DeleteRequest
                        {
                            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = row.RowVersion },
                            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                        });
                    }
                    else Assert.Equal(Guid.Empty, created);
                    Assert.Empty(sdk.RetrieveMultiple(query).Entities);
                    output.WriteLine("exact cleanup={0} residual=0", rows.Entities.Count);
                    return true;
                }, cleanup.Token);
            }
        }
    }
}
