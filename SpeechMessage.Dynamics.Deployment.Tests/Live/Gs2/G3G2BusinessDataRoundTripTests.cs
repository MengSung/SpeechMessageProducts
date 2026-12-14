/*
檔案整體說明

目的與定位：本檔屬於 D365 Deployment.Tests 的 GS2 LiveGS2 驗收層，為 G3-1 提醒派送表與
G2-3 關懷派送 outbox 提供 goodshepherd20 的自有結構資料列閉環證據。
主要功能與流程：每個具名案例先經共用資料驗收基底核對工作包、測試組織、正式服務端身分及 Published
metadata，再以同一 ExecuteTransaction 建立本案唯一的測試教會、會友、必要關懷任務及目標資料列，並在
同一交易中按精確主鍵讀回和核對欄值。交易末端按主鍵反序刪除候選，基底在交易外依全部主鍵確認零殘留。
輸入與輸出：輸入只來自保留代碼 g301–g399 的空閒代碼、程式產生的 GUID、固定欄名與本檔明列的選項值；
輸出為 xUnit 結果與由基底限定的合成候選證據，不輸出任何真實會友、Channel、LINE 或付款資料。
適用範圍與不變條件：只對 goodshepherd20 執行，G3-1 僅寫入 new_reminderdispatch，G2-3 僅寫入
new_caredeliveryoutbox 與建立其必要的合成父列；不觸發 F4、F5、LINE 或產品 writer，也不修改任何已存在列。
信任邊界與隔離：測試教會及會友由本次交易建立並只由本案主鍵引用；測試前先查所有候選 ID 不存在，
不依顯示名稱辨識或清理資料。每個測試只使用單一 SDK lease 與本案獨占資源，不共用租戶、身份或可變請求狀態。
失敗處理與資源生命週期：寫入只送一次原子交易；明確故障由 Dataverse 回滾，傳輸結果不明時不重送，
只由基底以原候選 ID 驗證交易內的反序刪除及最終零殘留。取消、SDK 逾時、鎖、組態與連線依基底期限及
反序 Dispose 排空。若清理或零殘留核對失敗，整個案例失敗並留下合成候選識別供受限查核。
驗證界線：案例證明 Published 結構可接受本包最小合法資料列，且同交易讀回、清理後精確無殘留；
它不證明正式業務 writer、F4 權威、跨包同交易、通知派送或使用者流程已接通。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只在環境明確選取對應工作包時啟用資料寫入／讀回案例。</summary>
public sealed class Gs2BusinessDataReadbackFactAttribute : FactAttribute
{
    /// <summary>核對啟用環境值必須精確等於案例的固定工作包。</summary>
    public Gs2BusinessDataReadbackFactAttribute(string workPackage)
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != workPackage)
            Skip = $"{workPackage} business-data readback requires GS2_D365_READBACK={workPackage}.";
    }
}

/// <summary>在 goodshepherd20 驗收 G3-1 與 G2-3 自有派送表的建立、同交易讀回及精確清理。</summary>
public sealed class G3G2BusinessDataRoundTripTests
{
    private const string Organization = Gs2ReadbackTestBase.OrganizationName;

    /// <summary>
    /// 驗證提醒派送表的 Published 欄鍵、必要資料列可建立並按原主鍵讀回，且交易內反序清理後零殘留。
    /// 測試使用保留測試教會及合成會友，不排程或觸發任何 F4／F5 工作。
    /// </summary>
    [Gs2BusinessDataReadbackFact("G3-1")]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365WriteReadback")]
    [Trait("WP", "G3-1")]
    public void G31_ReminderDispatch_CreatesReadsAndCleansOnlyOwnRows()
    {
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata("new_reminderdispatch");
            RequirePublishedTable(metadata, "new_reminderdispatch", "new_reminderdispatchid",
                "new_ak_reminderdispatch", ["new_dispatchkey"]);
            RequireString(metadata, "new_name", 100);
            RequireString(metadata, "new_dispatchkey", 128);
            RequireLookup(metadata, "new_tenantid", "account");
            RequireLookup(metadata, "new_contactid", "contact");
            RequireRequired(metadata, "new_throughon", typeof(DateTimeAttributeMetadata));
            RequireRequired(metadata, "new_status", typeof(PicklistAttributeMetadata));

            var tenant = TestTenant(probe.FindUnusedTenantCodes(1).Single());
            var contact = TestContact(tenant);
            var dispatchKey = Guid.NewGuid().ToString("D");
            var dispatch = new Entity("new_reminderdispatch", Guid.NewGuid())
            {
                ["new_name"] = Marker("G31"),
                ["new_dispatchkey"] = dispatchKey,
                ["new_tenantid"] = tenant.ToEntityReference(),
                ["new_contactid"] = contact.ToEntityReference(),
                ["new_throughon"] = new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ["new_status"] = new OptionSetValue(100000000)
            };

            var rows = new[] { tenant, contact, dispatch };
            var transaction = CreateReadbackTransaction(rows, dispatch, [
                "new_name", "new_dispatchkey", "new_tenantid", "new_contactid", "new_throughon", "new_status"
            ]);
            probe.ExecuteSelfCleaning(rows, transaction, response =>
            {
                var observed = ReadSingle(response, rows.Length, "new_reminderdispatch", dispatch.Id);
                Assert.Equal(dispatch.GetAttributeValue<string>("new_name"), observed.GetAttributeValue<string>("new_name"));
                Assert.Equal(dispatchKey, observed.GetAttributeValue<string>("new_dispatchkey"));
                AssertReference(tenant, observed, "new_tenantid");
                AssertReference(contact, observed, "new_contactid");
                Assert.Equal(100000000, observed.GetAttributeValue<OptionSetValue>("new_status")?.Value);
                Assert.Equal(dispatch.GetAttributeValue<DateTime>("new_throughon"), observed.GetAttributeValue<DateTime>("new_throughon"));
            });
        }, "G3-1");
    }

    /// <summary>
    /// 驗證關懷派送 outbox 的 Published 欄鍵、同交易必要父列與 outbox 讀回及反序精確清理。
    /// 寫入僅建立本案合成資料，不執行關懷派送，也不連接 F4 或外部服務。
    /// </summary>
    [Gs2BusinessDataReadbackFact("G2-3")]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365WriteReadback")]
    [Trait("WP", "G2-3")]
    public void G23_CareDeliveryOutbox_CreatesReadsAndCleansOnlyOwnRows()
    {
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata("new_caredeliveryoutbox");
            RequirePublishedTable(metadata, "new_caredeliveryoutbox", "new_caredeliveryoutboxid",
                "new_ak_caredeliveryoutbox", ["new_eventid", "new_tenantid"]);
            RequireString(metadata, "new_name", 100);
            RequireString(metadata, "new_eventid", 36);
            RequireLookup(metadata, "new_tenantid", "account");
            RequireLookup(metadata, "new_caretaskid", "new_caretask");
            RequireLookup(metadata, "new_recipientcontactid", "contact");
            RequireString(metadata, "new_channelkey", 20);
            RequireString(metadata, "new_liffid", 128);
            RequireRequired(metadata, "new_level", typeof(PicklistAttributeMetadata));

            var tenant = TestTenant(probe.FindUnusedTenantCodes(1).Single());
            var contact = TestContact(tenant);
            var task = TestCareTask(tenant, contact);
            var eventId = Guid.NewGuid().ToString("D");
            var outbox = new Entity("new_caredeliveryoutbox", Guid.NewGuid())
            {
                ["new_name"] = Marker("G23"),
                ["new_eventid"] = eventId,
                ["new_tenantid"] = tenant.ToEntityReference(),
                ["new_caretaskid"] = task.ToEntityReference(),
                ["new_recipientcontactid"] = contact.ToEntityReference(),
                ["new_channelkey"] = "gs2-test",
                ["new_liffid"] = "gs2-liff-test",
                ["new_level"] = new OptionSetValue(100000000)
            };

            var rows = new[] { tenant, contact, task, outbox };
            var transaction = CreateReadbackTransaction(rows, outbox, [
                "new_name", "new_eventid", "new_tenantid", "new_caretaskid", "new_recipientcontactid",
                "new_channelkey", "new_liffid", "new_level"
            ]);
            probe.ExecuteSelfCleaning(rows, transaction, response =>
            {
                var observed = ReadSingle(response, rows.Length, "new_caredeliveryoutbox", outbox.Id);
                Assert.Equal(outbox.GetAttributeValue<string>("new_name"), observed.GetAttributeValue<string>("new_name"));
                Assert.Equal(eventId, observed.GetAttributeValue<string>("new_eventid"));
                AssertReference(tenant, observed, "new_tenantid");
                AssertReference(task, observed, "new_caretaskid");
                AssertReference(contact, observed, "new_recipientcontactid");
                Assert.Equal("gs2-test", observed.GetAttributeValue<string>("new_channelkey"));
                Assert.Equal("gs2-liff-test", observed.GetAttributeValue<string>("new_liffid"));
                Assert.Equal(100000000, observed.GetAttributeValue<OptionSetValue>("new_level")?.Value);
            });
        }, "G2-3");
    }

    /// <summary>核對已發布實體識別、UserOwned／Audit／並行設定及指定 Active key 的精確欄位集合。</summary>
    private static void RequirePublishedTable(EntityMetadata metadata, string logicalName, string primaryId,
        string keyName, string[] keyAttributes)
    {
        Gs2ReadbackTestBase.Require(metadata.LogicalName == logicalName && metadata.MetadataId is { } metadataId &&
            metadataId != Guid.Empty && metadata.PrimaryIdAttribute == primaryId &&
            metadata.OwnershipType == OwnershipTypes.UserOwned && metadata.IsAuditEnabled?.Value == true &&
            metadata.IsOptimisticConcurrencyEnabled == true, "published table identity, ownership, audit and concurrency");
        var key = metadata.Keys?.SingleOrDefault(item => item.LogicalName == keyName);
        Gs2ReadbackTestBase.Require(key?.MetadataId is { } keyId && keyId != Guid.Empty &&
            key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(keyAttributes.Order(StringComparer.Ordinal)),
            "published active alternate key and exact columns");
    }

    /// <summary>驗證欄位仍為指定字串長度且在 Published metadata 中屬必填欄。</summary>
    private static void RequireString(EntityMetadata entity, string logicalName, int maximumLength)
    {
        var field = entity.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == logicalName);
        Gs2ReadbackTestBase.Require(field is StringAttributeMetadata stringField &&
            stringField.MaxLength == maximumLength && stringField.IsValidForCreate == true &&
            stringField.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired,
            "published required string shape");
    }

    /// <summary>驗證必要查閱欄的 Published 目標、必填與稽核狀態，避免錯教會或錯表參照。</summary>
    private static void RequireLookup(EntityMetadata entity, string logicalName, string target)
    {
        var field = entity.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == logicalName);
        Gs2ReadbackTestBase.Require(field is LookupAttributeMetadata lookup &&
            lookup.IsValidForCreate == true && lookup.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
            lookup.IsAuditEnabled?.Value == true && lookup.Targets is [var actualTarget] && actualTarget == target,
            "published required audited lookup shape");
    }

    /// <summary>確認必填欄的 Published metadata 型別與 RequiredLevel 符合本案 Create payload。</summary>
    private static void RequireRequired(EntityMetadata entity, string logicalName, Type metadataType)
    {
        var field = entity.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == logicalName);
        Gs2ReadbackTestBase.Require(field is not null && metadataType.IsInstanceOfType(field) &&
            field.IsValidForCreate == true && field.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired,
            "published required attribute shape");
    }

    /// <summary>依父列到子列 Create、精確主鍵 RetrieveMultiple、子列到父列 Delete 建構原子閉環交易。</summary>
    private static ExecuteTransactionRequest CreateReadbackTransaction(Entity[] rows, Entity subject, string[] columns)
    {
        var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
        foreach (var row in rows)
            transaction.Requests.Add(new CreateRequest
            {
                Target = row,
                Parameters = { ["SuppressDuplicateDetection"] = true }
            });

        var readIndex = transaction.Requests.Count;
        transaction.Requests.Add(new RetrieveMultipleRequest
        {
            Query = Gs2ReadbackTestBase.ExactIds(subject.LogicalName, subject.LogicalName + "id", [subject.Id], columns)
        });

        foreach (var row in rows.Reverse())
            transaction.Requests.Add(new DeleteRequest { Target = row.ToEntityReference() });
        Gs2ReadbackTestBase.Require(transaction.Requests.Count <= 16 && readIndex == rows.Length &&
            transaction.Requests.Count == rows.Length * 2 + 1,
            "readback transaction request budget and position");
        return transaction;
    }

    /// <summary>以 ExecuteTransaction 正式回應中的唯一 RetrieveMultiple 結果確認同一主鍵資料列。</summary>
    private static Entity ReadSingle(OrganizationResponse response, int readIndex, string logicalName, Guid id)
    {
        var transaction = Assert.IsType<ExecuteTransactionResponse>(response);
        var readback = Assert.IsType<RetrieveMultipleResponse>(transaction.Responses[readIndex]).EntityCollection;
        Assert.False(readback.MoreRecords);
        var row = Assert.Single(readback.Entities);
        Assert.Equal(logicalName, row.LogicalName);
        Assert.Equal(id, row.Id);
        return row;
    }

    /// <summary>只接受本交易產生的精確 EntityReference，不以文字或 display name 比對關聯。</summary>
    private static void AssertReference(Entity expected, Entity actual, string attribute)
    {
        var observed = actual.GetAttributeValue<EntityReference>(attribute);
        Assert.NotNull(observed);
        Assert.Equal(expected.LogicalName, observed.LogicalName);
        Assert.Equal(expected.Id, observed.Id);
    }

    /// <summary>以部署測試基底保留的教會代碼及旗標建立本案唯一的合成測試教會。</summary>
    private static Entity TestTenant(string code) => new("account", Guid.NewGuid())
    {
        ["name"] = Marker("Tenant"),
        ["new_tenantcode"] = code,
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001)
    };

    /// <summary>只將本次測試教會設為會友唯一父參照，供目標表的必要會友 Lookup 使用。</summary>
    private static Entity TestContact(Entity tenant) => new("contact", Guid.NewGuid())
    {
        ["lastname"] = Marker("Contact"),
        ["parentcustomerid"] = tenant.ToEntityReference()
    };

    /// <summary>建立 outbox 唯一必要的合成關懷任務，與目標列在同一交易中建立及清理。</summary>
    private static Entity TestCareTask(Entity tenant, Entity contact) => new("new_caretask", Guid.NewGuid())
    {
        ["new_name"] = Marker("CareTask"),
        ["new_tenantid"] = tenant.ToEntityReference(),
        ["new_contactid"] = contact.ToEntityReference(),
        ["new_reason"] = new OptionSetValue(100000000),
        ["new_triggerweek"] = "2031-W01"
    };

    /// <summary>產生無個資、單次使用的 D365 合成資料名稱，不包含環境秘密或外部識別。</summary>
    private static string Marker(string kind) => "GS2-" + kind + "-" + Guid.NewGuid().ToString("N");
}
