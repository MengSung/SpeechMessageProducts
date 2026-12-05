/*
檔案整體說明
目的與定位：G1-4 宮格處理器借用同一已核對組織租約，查證教會識別設定及會友歸屬。
主要功能與流程：先核對已發布的替代鍵同時包含設定鍵及教會。按正式教會、設定鍵查詢唯一列，
再檢查列主鍵、版本、值及反向查閱是否吻合；角色資料另查證會友主鍵、啟用狀態與直接教會歸屬。
最多只接受單筆設定或明確缺席。任何重複、欄位型別不符或教會衝突都阻止外部宮格異動。
使用邊界與維護：SDK 由外層的短期租約持有。呼叫端在同步 I/O 前後確認取消，已入場的 SDK
呼叫須排空後才歸還租約。設定值是脫離 SDK 的操作內資料，沒有 Session、背景操作、跨教會快取或寫入權。
Web.Tests 以合成 SDK 核對重複資料、正式範圍和版本。實機仍須讀回中繼資料與測試教會。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>借用同一權威組織 SDK 核對宮格所需的教會設定與身分。</summary>
internal static class D365TenantSettingsStore
{
    /// <summary>線 C 管理的教會設定表；本類別只讀取中繼資料及操作業務列。</summary>
    internal const string EntityName = "new_tenantsetting";

    /// <summary>將剛完成正式主鍵、範圍及版本驗證的 SDK 資料列轉為脫離租約的純值。</summary>
    internal static TenantSettingValue ReadValue(Entity row, Guid organizationId, Guid churchId, string key) =>
        new(organizationId, churchId, key, row.GetAttributeValue<int>("new_settingversion"),
            row.GetAttributeValue<string>("new_value"));

    /// <summary>在同一租約重驗有效 Contact 的正式主鍵及直接教會歸屬。</summary>
    internal static void VerifyActor(IOrganizationService service, Actor actor)
    {
        var contact = service.Retrieve("contact", actor.ContactId, new ColumnSet("statecode", "parentcustomerid"));
        if (contact is null || contact.LogicalName != "contact" || contact.Id != actor.ContactId
            || contact.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0
            || contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } church
            || church.Id != actor.TenantId)
            throw new UnauthorizedAccessException("The menu actor is outside the authorized church.");
    }

    /// <summary>檢查既有鍵為 Active，且確實具有指定雙欄業務識別及所需的條件更新能力。教會設定類使用教會欄，角色指派使用會友欄。</summary>
    internal static void VerifyPublishedKey(IOrganizationService service, string entityName, string keyName,
        string keyField, bool requireConcurrency, string scopeField = "new_tenantid")
    {
        if (service.Execute(new RetrieveEntityRequest
        {
            LogicalName = entityName,
            EntityFilters = EntityFilters.Entity,
            RetrieveAsIfPublished = false
        }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != entityName
            || (requireConcurrency && metadata.IsOptimisticConcurrencyEnabled != true)
            || metadata.Keys?.Where(key => key?.LogicalName == keyName).Take(2).ToArray() is not
                [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { Length: 2 } attributes }]
            || !attributes.Contains(scopeField, StringComparer.Ordinal) || !attributes.Contains(keyField, StringComparer.Ordinal))
            throw new InvalidOperationException("教會設定或稽核的已發布鍵與版本契約無效。");
    }

    /// <summary>依權威教會與鍵讀取現況。查詢條件不取代逐欄範圍檢查，重複列不得覆蓋。</summary>
    internal static Entity? ReadCurrent(IOrganizationService service, Guid churchId, string key)
    {
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_settingkey", "new_settingversion", "new_value", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_settingkey", ConditionOperator.Equal, key);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("教會設定回傳重複或不完整的結果。");
        if (result.Entities.Count == 0)
            return null;

        var row = result.Entities[0];
        if (row is null || row.LogicalName != EntityName || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.RowVersion)
            || row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } church
            || church.Id != churchId || row.GetAttributeValue<string>("new_settingkey") != key
            || row.GetAttributeValue<int>("new_settingversion") <= 0
            || string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_value")))
            throw new InvalidOperationException("教會設定列的正式識別、歸屬或版本無效。");
        return row;
    }
}
