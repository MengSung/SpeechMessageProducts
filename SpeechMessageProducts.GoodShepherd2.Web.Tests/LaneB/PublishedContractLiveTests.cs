/*
檔案整體說明
目的與定位：由線 B 逐包核對 goodshepherd20 已發布欄鍵，辨識部署工具匯出排序與 SDK 原始順序差異。
主要功能與流程：安全入口以工作包選取單一唯讀案例，驗證組織後呼叫正式欄位檢查，回執只列固定缺項及鍵序。
使用邊界與維護：每案自行持有組態、容器、期限，依反向順序釋放。產品租約只涵蓋同步 SDK 操作，不保留跨案連線。
任何鍵或欄型漂移都由產品原規則拒絕。本檔只讀公開結構，沒有業務資料操作，亦不證明角色授權與交易成功。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>每個案例從固定測試組織取得實際欄位資訊，核對相應變更單的資料層前置條件。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
public sealed class PublishedContractLiveTests(ITestOutputHelper output)
{
    private static readonly string[] DecisionTables = ["new_approval", "new_memberdraft", "new_auditentry"];
    private static readonly (string LogicalName, string Target)[] CareDeliveryOutboxLookups =
    [
        ("new_tenantid", "account"),
        ("new_caretaskid", "new_caretask"),
        ("new_recipientcontactid", "contact")
    ];
    private static readonly Guid Organization = D365CareSchemaCapability.GoodsShepherd20Organization;

    /// <summary>沿用原決定的組織、欄鍵、並行及草稿終態檢查。只查已發布結構，不提交 F9 或排入宮格工作。</summary>
    [Fact, Trait("WP", "G1-7-DecisionSchema")]
    public Task OriginalDecisionSchema() => VerifyAsync((manager, token) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            // 在第一個不符項使產品拒絕前，保留三個靜態資料表的已發布鍵原序供對帳。
            foreach (string table in DecisionTables)
            {
                token.ThrowIfCancellationRequested();
                var response = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
                {
                    LogicalName = table,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                    RetrieveAsIfPublished = false
                });
                foreach (var key in response.EntityMetadata.Keys ?? [])
                    output.WriteLine("{0} {1} {2}", key.LogicalName, key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            }
            D365RegistrationReviewDecisionStore.VerifyPublishedCapabilities(sdk, token);
            return true;
        }, token));

    /// <summary>以原始鍵陣列確認關懷操作索引有效，順序由 SDK 提供，禁止對匯出欄名排序後推定。</summary>
    [Fact, Trait("WP", "G2-3"), Trait("WP", "G2-3-CR012")]
    public Task CareLogOperation() => VerifyAsync((manager, token) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            var response = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_carelog",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            });
            var metadata = response.EntityMetadata;
            var key = metadata.Keys.Single(item => item.LogicalName == "new_ak_carelog_operation");
            output.WriteLine("Published {0} {1}", key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
            Assert.True(key.KeyAttributes is ["new_operationid", "new_tenantid"]);
            var operation = metadata.Attributes.Single(field => field.LogicalName == "new_operationid");
            Assert.Equal(36, Assert.IsType<StringAttributeMetadata>(operation).MaxLength);
            Assert.Equal(AttributeRequiredLevel.ApplicationRequired, operation.RequiredLevel.Value);
            return true;
        }, token));

    /// <summary>只讀原任務鍵序與牧養節點關聯。記錄欄位稽核狀態，派送帳本另驗，避免混用不同批次的結果。</summary>
    [Fact, Trait("WP", "G2-3"), Trait("WP", "G2-3-CR015-Group")]
    public Task OriginalGroup() => VerifyAsync((manager, token) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            var response = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_caretask",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
                RetrieveAsIfPublished = false
            });
            var task = response.EntityMetadata;
            Assert.Equal("new_caretask", task.LogicalName);
            var key = task.Keys.Single(item => item.LogicalName == "new_ak_caretask");
            output.WriteLine("Published {0} {1}", key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            var field = Assert.IsType<LookupAttributeMetadata>(task.Attributes.Single(item =>
                item.LogicalName == "new_originalgroupid"));
            var relationship = task.ManyToOneRelationships.Single(item => item.ReferencingAttribute == field.LogicalName);
            output.WriteLine("Audit={0} Delete={1} Merge={2}", field.IsAuditEnabled?.Value,
                relationship.CascadeConfiguration.Delete, relationship.CascadeConfiguration.Merge);
            Assert.True(field.Targets is ["new_pastoralnode"]);
            Assert.Equal(AttributeRequiredLevel.None, field.RequiredLevel.Value);
            Assert.Equal("new_pastoralnode", relationship.ReferencedEntity);
            Assert.Equal(CascadeType.Restrict, relationship.CascadeConfiguration.Delete);
            Assert.Equal(CascadeType.NoCascade, relationship.CascadeConfiguration.Merge);
            Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
            Assert.True(key.KeyAttributes is ["new_contactid", "new_reason", "new_tenantid", "new_triggerweek"]);
            Assert.True(D365CareSchemaCapability.HasActiveTaskKey(task));
            return true;
        }, token));

    /// <summary>
    /// 只讀核對 CR-B-015 的關懷派送 outbox。三個教會、任務與收件人欄位必須是必填且可稽核的 Lookup，
    /// Channel key、LIFF ID、事件 ID 則依來源契約核對字串型別與長度，層級欄位核對 Choice 型別。
    /// 測試不建立、更新或刪除資料列，也不呼叫 F4、LINE 或原事件 owner。
    /// </summary>
    [Fact, Trait("WP", "G2-3"), Trait("WP", "G2-3-CR015-Outbox")]
    public Task CareDeliveryOutboxSchema() => VerifyAsync((manager, token) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            var response = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_caredeliveryoutbox",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
                RetrieveAsIfPublished = false
            });
            var metadata = response.EntityMetadata;
            Assert.Equal("new_caredeliveryoutbox", metadata.LogicalName);
            foreach (var (logicalName, target) in CareDeliveryOutboxLookups)
            {
                var rawAttribute = metadata.Attributes.SingleOrDefault(item => item.LogicalName == logicalName);
                Assert.NotNull(rawAttribute);
                var attribute = Assert.IsType<LookupAttributeMetadata>(rawAttribute);
                Assert.True(attribute.Targets is [var actualTarget] && actualTarget == target,
                    $"{logicalName} 必須指向 {target}。");
                Assert.Equal(AttributeRequiredLevel.ApplicationRequired, attribute.RequiredLevel.Value);
                Assert.True(attribute.IsAuditEnabled?.Value == true,
                    $"{logicalName} 必須是已發布且可稽核的查閱欄位。");
            }

            AssertRequiredString(metadata, "new_name", 100);
            AssertRequiredString(metadata, "new_eventid", 36);
            AssertRequiredString(metadata, "new_channelkey", 20);
            AssertRequiredString(metadata, "new_liffid", 128);
            Assert.IsType<PicklistAttributeMetadata>(metadata.Attributes.Single(item => item.LogicalName == "new_level"));

            var key = metadata.Keys.Single(item => item.LogicalName == "new_ak_caredeliveryoutbox");
            output.WriteLine("Published {0} {1}", key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
            Assert.True(key.KeyAttributes is ["new_eventid", "new_tenantid"]);
            return true;
        }, token));

    /// <summary>要求 Published metadata 只出現一個指定欄位，且字串最大長度符合 CR-B-015 欄型契約。</summary>
    private static void AssertRequiredString(EntityMetadata metadata, string logicalName, int expectedLength)
    {
        var field = Assert.IsType<StringAttributeMetadata>(metadata.Attributes.Single(item => item.LogicalName == logicalName));
        Assert.Equal(expectedLength, field.MaxLength);
    }

    /// <summary>分開判讀本人偏好與年度、每日額度，後兩者若未齊，仍應保留原拒絕條件。</summary>
    [Fact, Trait("WP", "G2-4-CR004")]
    public Task GreetingPreference() => VerifyAsync((manager, token) =>
    {
        var result = D365GreetingSchemaCapability.Read(manager, Organization, token);
        foreach (var blocker in result.Blockers) output.WriteLine(blocker);
        Assert.True(result.ContactSchemaReady);
    });

    /// <summary>獨立核對年度原送出鍵與欄型，列出日額度缺項以便分批對帳。年度通過不放行派送。</summary>
    [Fact, Trait("WP", "G2-4-CR016-Annual")]
    public Task GreetingAnnualLog() => VerifyAsync((manager, token) =>
    {
        var result = D365GreetingSchemaCapability.Read(manager, Organization, token);
        foreach (var blocker in result.Blockers) output.WriteLine(blocker);
        Assert.True(result.AnnualLogSchemaReady, string.Join(", ", result.Blockers));
    });

    /// <summary>只驗證投影表已發布欄鍵，業務交易與提醒仍需個別驗證。</summary>
    [Fact, Trait("WP", "G3-1"), Trait("WP", "G3-1-Projection")]
    public Task CalendarProjection() => VerifyAsync((manager, token) =>
    {
        var missing = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            sdk => D365CalendarWriteCapability.FindProjectionGaps(sdk, token), token);
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    });

    /// <summary>行事曆來源、本人、提醒與封鎖日必須一起符合產品條件才能開放派送。</summary>
    [Fact, Trait("WP", "G3-1"), Trait("WP", "G3-1-CR007")]
    public Task CalendarSources() => VerifyAsync((manager, token) =>
    {
        var missing = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            sdk => D365CalendarWriteCapability.FindMissing(sdk, token), token);
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    });

    /// <summary>帳期三欄和既有帳期條件同時通過才接受，沒有任何發票或扣款服務參與。</summary>
    [Fact, Trait("WP", "G4-5-CR013")]
    public Task BillingPeriod() => VerifyAsync((manager, token) =>
    {
        var result = D365BillingInvoiceStatusSchemaCapability.Read(manager, Organization, token);
        Assert.True(result.IsReady, string.Join(", ", result.Blockers));
    });

    /// <summary>單次容器只服務本案例。同步 SDK 返回後檢查期限，失敗時仍先釋放容器再釋放組態。</summary>
    private static async Task VerifyAsync(Action<IDataverseConnectionManager, CancellationToken> verify)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        verify(provider.GetRequiredService<IDataverseConnectionManager>(), deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
    }
}
