/*
檔案整體說明
目的與定位：G4-5 CR-B-013【暫定】帳期發票投影欄位的已發布 metadata 唯讀能力閘門。
主要功能與流程：只在核定 goodshepherd20 以 WhoAmI 驗證後讀 `new_billingperiod`，精確核對既有主鍵、
PrimaryName、OrganizationOwned、Audit、optimistic concurrency、原 Active key 欄序與四態 Choice，並核對
暫提的 nullable seller GUID、共通發票 GUID 與 BigInt 版次欄。任何欄位缺失或不符均回固定 blocker 並拒絕資料列 I/O。
使用邊界與維護：本檔只有 metadata RetrieveAsIfPublished=false，沒有 plan、apply、Create、Update、快取或背景資源。
SDK lease 由共用 helper 在同步讀取返回後確定釋放；CR-B-013 欄位未獲新鮮已發布讀回前，不代表 schema 或 writer 核准。
驗證方式：合成 metadata 測試檢查缺欄、型別、RequiredLevel、Owner／Audit、鍵狀態及欄序的 fail-closed 結果。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Invoice;

/// <summary>僅在既有帳期列與 CR-B-013【暫定】欄位全數讀回時為就緒。</summary>
internal sealed record BillingInvoiceStatusSchemaReadiness(bool IsReady, IReadOnlyList<string> Blockers);

/// <summary>唯讀檢查固定 goodshepherd20 已發布帳期 metadata，不建立或發布結構。</summary>
internal static class D365BillingInvoiceStatusSchemaCapability
{
    /// <summary>核定測試組織的固定 D365 OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] BillingPeriodKey = ["new_periodkey", "new_tenantid"];

    /// <summary>透過固定組織租約讀取已發布 `new_billingperiod` metadata。</summary>
    /// <param name="manager">Host 擁有並由共用租約 helper 借用的 Dataverse manager。</param>
    /// <param name="organizationId">固定部署組織，不接受事件提供的路由值。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    /// <returns>只有全部既有及候選欄鍵精確符合時才標記就緒。</returns>
    internal static BillingInvoiceStatusSchemaReadiness Read(IDataverseConnectionManager manager,
        Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (organizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("帳期發票狀態 schema gate 僅允許固定 goodshepherd20 組織。");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => ReadPublished(service), cancellationToken);
    }

    /// <summary>合成 metadata 入口，供離線測試逐項證明欄位或鍵漂移會關閉資料列 writer。</summary>
    internal static BillingInvoiceStatusSchemaReadiness Evaluate(EntityMetadata? metadata)
    {
        var blockers = new List<string>();
        if (metadata is null || metadata.LogicalName != "new_billingperiod")
        {
            blockers.Add("new_billingperiod 已發布 metadata 缺失或回應實體錯誤");
            return new BillingInvoiceStatusSchemaReadiness(false, blockers.AsReadOnly());
        }

        if (metadata.PrimaryIdAttribute != "new_billingperiodid" ||
            Field(metadata, "new_billingperiodid") is not UniqueIdentifierAttributeMetadata)
            blockers.Add("new_billingperiod 正式主鍵缺失或型別不符");
        if (metadata.PrimaryNameAttribute != "new_name")
            blockers.Add("new_billingperiod PrimaryName 必須為 new_name");
        if (metadata.OwnershipType != OwnershipTypes.OrganizationOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add("new_billingperiod Owner、Audit 或 optimistic concurrency 不符");

        RequireString(metadata, "new_name", 100, required: true, blockers);
        RequireLookup(metadata, "new_tenantid", "account", required: true, blockers);
        RequireString(metadata, "new_periodkey", 7, required: true, blockers);
        RequireString(metadata, "new_invoiceno", 10, required: false, blockers);
        RequireString(metadata, "new_invoicesellerid", 36, required: false, blockers);
        RequireString(metadata, "new_invoiceledgerid", 36, required: false, blockers);
        RequireBigInt(metadata, "new_invoicerevision", required: false, blockers);
        RequireInvoiceStatus(metadata, blockers);
        RequirePeriodKey(metadata, blockers);

        return new BillingInvoiceStatusSchemaReadiness(blockers.Count == 0, blockers.AsReadOnly());
    }

    /// <summary>只要求已發布 metadata；API 例外維持原型別，不以舊快照或 plan 代替。</summary>
    private static BillingInvoiceStatusSchemaReadiness ReadPublished(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_billingperiod",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        return Evaluate(response?.EntityMetadata);
    }

    /// <summary>只接受精確的 String 欄型、長度及必填程度。</summary>
    private static void RequireString(EntityMetadata metadata, string logicalName, int length, bool required,
        List<string> blockers)
    {
        if (Field(metadata, logicalName) is not StringAttributeMetadata attribute || attribute.MaxLength != length ||
            !HasRequiredLevel(attribute, required))
            blockers.Add($"new_billingperiod.{logicalName} String 欄位形狀不符");
    }

    /// <summary>只接受固定 Account Lookup 與應用程式必填程度。</summary>
    private static void RequireLookup(EntityMetadata metadata, string logicalName, string target, bool required,
        List<string> blockers)
    {
        if (Field(metadata, logicalName) is not LookupAttributeMetadata { Targets: { Length: 1 } targets } attribute ||
            targets[0] != target || !HasRequiredLevel(attribute, required))
            blockers.Add($"new_billingperiod.{logicalName} Lookup 欄位形狀不符");
    }

    /// <summary>CR-B-013 版次只接受 nullable BigInt 欄位；值域由 writer 限制在正 Int64。</summary>
    private static void RequireBigInt(EntityMetadata metadata, string logicalName, bool required,
        List<string> blockers)
    {
        if (Field(metadata, logicalName) is not BigIntAttributeMetadata attribute || !HasRequiredLevel(attribute, required))
            blockers.Add($"new_billingperiod.{logicalName} BigInt 欄位形狀不符");
    }

    /// <summary>既有 invoice status Choice 必須保留四個已發布值且為選填。</summary>
    private static void RequireInvoiceStatus(EntityMetadata metadata, List<string> blockers)
    {
        if (Field(metadata, "new_invoicestatus") is not PicklistAttributeMetadata { OptionSet.Options: { } options } status ||
            !options.Select(option => option.Value).SequenceEqual([100000000, 100000001, 100000002, 100000003]) ||
            !HasRequiredLevel(status, required: false) || !HasTraditionalChineseInvoiceStatusLabels(options))
            blockers.Add("new_billingperiod.new_invoicestatus 必須保留四個帳期顯示值");
    }

    /// <summary>確認台灣語系的四個已核定標籤仍對應正確選項碼，避免相同數值顯示不同業務語意。</summary>
    private static bool HasTraditionalChineseInvoiceStatusLabels(OptionMetadataCollection options)
    {
        string[] labels = ["未開立", "已開立", "開立失敗", "待查"];
        var ordered = options.OrderBy(option => option.Value).ToArray();
        if (ordered.Length != labels.Length)
            return false;
        for (var index = 0; index < ordered.Length; index++)
        {
            if (ordered[index].Label?.LocalizedLabels?.Any(label =>
                    label.LanguageCode == 1028 && string.Equals(label.Label, labels[index], StringComparison.Ordinal)) != true)
                return false;
        }
        return true;
    }

    /// <summary>保留封存已發布 metadata 的 Active key 順序，不能照本機 phase 12 plan 重建或改序。</summary>
    private static void RequirePeriodKey(EntityMetadata metadata, List<string> blockers)
    {
        var keys = metadata.Keys?.Where(key => key?.LogicalName == "new_ak_billingperiod").Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } attributes }] ||
            !attributes.SequenceEqual(BillingPeriodKey, StringComparer.Ordinal))
            blockers.Add("new_ak_billingperiod 的 Active 欄序不符已發布基線");
    }

    /// <summary>找不到或重複欄位時回 null，讓呼叫端以固定阻斷原因 fail closed。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string logicalName)
    {
        var fields = metadata.Attributes?.Where(attribute => attribute?.LogicalName == logicalName).Take(2).ToArray();
        return fields is [var field] ? field : null;
    }

    /// <summary>比較 RequiredLevel，既有歷史可空欄不能被誤判成必填。</summary>
    private static bool HasRequiredLevel(AttributeMetadata? attribute, bool required) => required
        ? attribute?.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired
        : attribute?.RequiredLevel?.Value == AttributeRequiredLevel.None;
}
