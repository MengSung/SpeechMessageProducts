/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 奉獻入口的唯讀 Dataverse 類別來源，實作 `IOfferingCategories`，供已通過 F6 的會友讀取本教會類別。
 * 主要流程：每次呼叫只接受伺服器驗證的 ChurchId／ContactId，借用固定 goodshepherd20 SDK lease 並由 WhoAmI 驗證組織；
 * 再核對 Contact 仍屬於啟用中的測試教會，最後以 `new_offeringcategory.new_accountid` 及啟用狀態查詢最多 201 列。
 * 所有結果都通過正式主鍵、教會 Lookup、名稱與重複 ID 驗證後，才一次發布脫離 SDK 的唯讀快照。
 * 使用邊界與不變條件：request 不提供教會或 Contact 權威；不同類別即使顯示同名也按正式資料庫 ID 保留，重複 ID 則拒絕整份結果。
 * 本類只做讀取，不建立新結構，不保存付款意圖、個資快取、Entity、租約或跨請求狀態。CR-A-010 的奉獻意圖及財務寫入不由本類授權。
 * 失敗與資源生命週期：缺欄、錯教會、停用資料、重複 ID、超量或同步 SDK 故障皆 fail closed；操作取消在 SDK 前後檢查，
 * 共用 lease helper 會等待同步呼叫返回、於故障時標記租約並確定 Dispose。合成 SDK 測試驗證範圍與生命週期，不代表 LiveGS2。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>以已核驗會友範圍讀取同一教會啟用類別，無狀態、只讀並逐次釋放短期 SDK lease。</summary>
internal sealed class D365OfferingCategories(IDataverseConnectionManager manager) : IOfferingCategories
{
    private const string Category = "new_offeringcategory";
    private const string Account = "account";
    private const string Contact = "contact";
    private const int Enabled = 100000001;
    private const int MaximumRows = 201;

    /// <summary>重驗本次 Contact 的教會歸屬後，回傳有限且主鍵唯一的類別快照。</summary>
    /// <param name="actor">F6 已驗證的教會及 Contact 純值，不會作為外部組織或 Contact 查找權限。</param>
    /// <param name="ct">原 HTTP 呼叫取消權杖；同步 SDK 返回後仍會再檢查。</param>
    /// <returns>同教會的唯讀類別集合，最多 201 筆供 endpoint 拒絕超過產品上限的清單。</returns>
    public Task<IReadOnlyList<OfferingCategoryRow>> ReadAsync(OfferingActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ct.ThrowIfCancellationRequested();
        var rows = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service => ReadRows(service, actor, ct), ct);
        return Task.FromResult<IReadOnlyList<OfferingCategoryRow>>(Array.AsReadOnly(rows));
    }

    /// <summary>在發布任何類別前完整核對教會與 Contact，並拒絕不完整或重複 ID 的候選頁。</summary>
    private static OfferingCategoryRow[] ReadRows(IOrganizationService service, OfferingActor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve(Contact, actor.ContactId, new ColumnSet("parentcustomerid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: Contact } || contact.Id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: Account, Id: var parent } || parent != actor.ChurchId)
            throw new InvalidOperationException("The offering category Contact is outside the active church.");

        var church = service.Retrieve(Account, actor.ChurchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (church is not { LogicalName: Account } || church.Id != actor.ChurchId ||
            church.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            church.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Enabled } ||
            church.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Enabled } ||
            church.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("The offering category church is not an active test tenant.");

        var query = new QueryExpression(Category)
        {
            ColumnSet = new ColumnSet("new_accountid", "new_name", "new_sortorder", "new_code", "statecode"),
            TopCount = MaximumRows
        };
        query.Criteria.AddCondition("new_accountid", ConditionOperator.Equal, actor.ChurchId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("new_sortorder", OrderType.Ascending);
        query.AddOrder("new_name", OrderType.Ascending);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumRows)
            throw new InvalidOperationException("The offering category page is incomplete or exceeds its bound.");

        var rows = new OfferingCategoryRow[result.Entities.Count];
        var ids = new HashSet<Guid>();
        for (var index = 0; index < rows.Length; index++)
        {
            var row = result.Entities[index];
            if (row is not { LogicalName: Category } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("new_accountid") is not
                    { LogicalName: Account, Id: var churchId } || churchId != actor.ChurchId ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("new_name") is not { Length: > 0 and <= 120 } name ||
                string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
                throw new InvalidOperationException("The offering category projection is invalid.");

            rows[index] = new OfferingCategoryRow(row.Id, actor.ChurchId, name);
        }

        return rows;
    }
}
