/*
檔案整體說明
目的與定位：保護 G2-1 小組代登稽核表 CR-B-014 的已發布欄鍵及父關聯契約。
主要功能與流程：每案合成獨立的 SDK 回應，嚴格限制唯讀請求，注入欄位稽核、鍵狀態、關聯策略漂移與取消，
檢查完整候選恰讀四張實體，錯誤候選拋出拒絕例外，取消後立即停止後續查詢。
使用邊界與維護：測試只持有方法內的模擬服務與合成資料，取消來源由測試離開作用域時釋放。
實際組織身分、權限與同交易授權仍須由呼叫端另驗，離線回應只供結構比對。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>以單一差異的合成投影驗證代登稽核表及四條父關聯，避免合格欄位掩蓋其他欄位的缺失。</summary>
public sealed class D365ProxyAttendanceSchemaCapabilityTests
{
    private const string Table = "new_gs2proxyattendanceaudit";

    /// <summary>每次呼叫獨立讀回相同四張表，第二次才發生的漂移必須被發現。</summary>
    [Fact]
    public void PublishedShape_ReadsOncePerEntity_AndRechecksNextCall()
    {
        var service = Service(null);
        D365ProxyAttendanceSchemaCapability.Verify(service.Object, CancellationToken.None);
        Assert.Equal(4, service.Invocations.Count);
        Assert.Throws<InvalidOperationException>(() =>
            D365ProxyAttendanceSchemaCapability.Verify(Service("audit").Object, CancellationToken.None));
    }

    /// <summary>逐次只改一項 Published 契約，檢查錯誤必須明確拒絕，包含小組與會友不同的合併方向。</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("owner")]
    [InlineData("audit")]
    [InlineData("concurrency")]
    [InlineData("primary-type")]
    [InlineData("primary-id")]
    [InlineData("primary-name")]
    [InlineData("version")]
    [InlineData("inactive-key")]
    [InlineData("composite-key")]
    [InlineData("duplicate-key")]
    [InlineData("channel-length")]
    [InlineData("operation-length")]
    [InlineData("week-length")]
    [InlineData("optional")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("lookup-target")]
    [InlineData("group-merge")]
    [InlineData("leader-merge")]
    [InlineData("contact-delete")]
    [InlineData("missing-relationship")]
    [InlineData("duplicate-relationship")]
    public void Drift_RejectsCapability(string mismatch) =>
        Assert.Throws<InvalidOperationException>(() =>
            D365ProxyAttendanceSchemaCapability.Verify(Service(mismatch).Object, CancellationToken.None));

    /// <summary>逐欄關閉稽核，確保實體的稽核設定無法掩蓋任一必要業務欄的缺失。</summary>
    [Theory]
    [InlineData("new_name")]
    [InlineData("new_operationid")]
    [InlineData("new_tenantid")]
    [InlineData("new_contactid")]
    [InlineData("new_leadercontactid")]
    [InlineData("new_groupid")]
    [InlineData("new_channelid")]
    [InlineData("new_weekkey")]
    public void AuditDisabled_RejectsEachBusinessField(string field) =>
        Assert.Throws<InvalidOperationException>(() =>
            D365ProxyAttendanceSchemaCapability.Verify(Service(field).Object, CancellationToken.None));

    /// <summary>在首次查詢前或指定回應送回時取消，透過確切請求數確認後續查詢已停止且末次結果也會丟棄。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Cancellation_StopsAtReadBoundary(int cancelAt)
    {
        using var source = new CancellationTokenSource();
        int reads = 0;
        if (cancelAt == 0)
            source.Cancel();
        var service = Service(null, () =>
        {
            if (++reads == cancelAt)
                source.Cancel();
        });
        var error = Assert.Throws<OperationCanceledException>(() =>
            D365ProxyAttendanceSchemaCapability.Verify(service.Object, source.Token));
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(cancelAt, reads);
    }

    /// <summary>嚴格比對每個請求的類別與發布旗標，額外寫入或另讀其他表時直接令測試失敗。</summary>
    private static Mock<IOrganizationService> Service(string? mismatch, Action? onRead = null)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request =>
            {
                var read = Assert.IsType<RetrieveEntityRequest>(request);
                Assert.False(read.RetrieveAsIfPublished);
                Assert.Equal(EntityFilters.Entity | (read.LogicalName == Table
                    ? EntityFilters.Attributes : EntityFilters.Relationships), read.EntityFilters);
                var response = new RetrieveEntityResponse();
                response.Results["EntityMetadata"] = read.LogicalName switch
                {
                    Table => Candidate(mismatch),
                    "account" => Parent("account", mismatch, "new_tenantid"),
                    "contact" => Parent("contact", mismatch, "new_contactid", "new_leadercontactid"),
                    "list" => Parent("list", mismatch, "new_groupid"),
                    _ => throw new ArgumentOutOfRangeException(nameof(request))
                };
                onRead?.Invoke();
                return response;
            });
        return service;
    }

    /// <summary>建立正式主鍵、版本及八個業務欄，利用獨立參數模擬已發布結構的單一錯誤。</summary>
    private static EntityMetadata Candidate(string? mismatch)
    {
        var table = new EntityMetadata { LogicalName = mismatch == "table" ? "other" : Table };
        Set(table, nameof(EntityMetadata.PrimaryIdAttribute), mismatch == "primary-id" ? "other" : Table + "id");
        Set(table, nameof(EntityMetadata.PrimaryNameAttribute), mismatch == "primary-name" ? "other" : "new_name");
        Set(table, nameof(EntityMetadata.OwnershipType),
            mismatch == "owner" ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned);
        Set(table, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(mismatch != "audit"));
        Set(table, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), mismatch != "concurrency");
        var fields = new List<AttributeMetadata>
        {
            new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
            new StringAttributeMetadata { LogicalName = "new_channelid", MaxLength = mismatch == "channel-length" ? 20 : 32 },
            new StringAttributeMetadata { LogicalName = "new_operationid", MaxLength = mismatch == "operation-length" ? 32 : 36 },
            new StringAttributeMetadata { LogicalName = "new_weekkey", MaxLength = mismatch == "week-length" ? 9 : 8 },
            new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
            new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
            new LookupAttributeMetadata { LogicalName = "new_leadercontactid", Targets = ["contact"] },
            new LookupAttributeMetadata { LogicalName = "new_groupid", Targets = [mismatch == "lookup-target" ? "account" : "list"] }
        };
        foreach (var field in fields)
        {
            var level = mismatch == "optional" && field.LogicalName == "new_weekkey"
                ? AttributeRequiredLevel.None : AttributeRequiredLevel.ApplicationRequired;
            Set(field, nameof(AttributeMetadata.RequiredLevel), new AttributeRequiredLevelManagedProperty(level));
            Set(field, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(field.LogicalName != mismatch));
        }
        if (mismatch == "missing")
            fields.RemoveAt(0);
        if (mismatch == "duplicate")
            fields.Add(fields[0]);
        fields.Add(mismatch == "primary-type"
            ? new StringAttributeMetadata { LogicalName = Table + "id" }
            : new UniqueIdentifierAttributeMetadata { LogicalName = Table + "id" });
        if (mismatch != "version")
            fields.Add(new BigIntAttributeMetadata { LogicalName = "versionnumber" });
        Set(table, nameof(EntityMetadata.Attributes), fields.ToArray());
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_gs2proxyattendanceaudit_operation",
            KeyAttributes = mismatch == "composite-key" ? ["new_tenantid", "new_operationid"] : ["new_operationid"]
        };
        Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus),
            mismatch == "inactive-key" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        Set(table, nameof(EntityMetadata.Keys), mismatch == "duplicate-key" ? new[] { key, key } : new[] { key });
        return table;
    }

    /// <summary>由父表投影建立對應關聯，分別模擬單一 Lookup 關聯遺失、重複與級聯規則漂移。</summary>
    private static EntityMetadata Parent(string name, string? mismatch, params string[] fields)
    {
        var parent = new EntityMetadata { LogicalName = name };
        var relationships = fields.Select(field => new OneToManyRelationshipMetadata
        {
            ReferencedEntity = name,
            ReferencingEntity = Table,
            ReferencingAttribute = field,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = mismatch == "contact-delete" && field == "new_contactid" ? CascadeType.Cascade : CascadeType.Restrict,
                Merge = name == "list" && mismatch != "group-merge" ||
                    field == "new_leadercontactid" && mismatch == "leader-merge" ? CascadeType.NoCascade : CascadeType.Cascade
            }
        }).ToList();
        if (name == "account" && mismatch == "missing-relationship")
            relationships.Clear();
        if (name == "account" && mismatch == "duplicate-relationship")
            relationships.Add(relationships[0]);
        Set(parent, nameof(EntityMetadata.OneToManyRelationships), relationships.ToArray());
        return parent;
    }

    /// <summary>僅在合成 SDK 回應中寫入唯讀屬性，SDK 異動導致找不到屬性時讓測試立即失敗。</summary>
    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);
}
