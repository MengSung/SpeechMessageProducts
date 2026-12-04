/*
 * 檔案整體說明
 * 目的與定位：實作 C-032 開通審核的教會帳戶冪等讀回，供 G1-2 配發在使用前核對正式案件對應的唯一 account。
 * 主要流程：以既有 new_applicationid Lookup 組成 account 替代鍵，內層值為指向 new_tenantapplication 主鍵的 EntityReference。讀回後核對同一案件、本產品及測試教會旗標，只交付帳戶主鍵及是否等待名額。
 * 信任與隔離：呼叫端先驗證審核人與案件，且須用固定 goodshepherd20 的 Host 連線及 Active 索引。本轉接器不以案件 ID 取代授權，不接受使用者提供的實體、組織或租戶代碼，不自動切換字串備案。
 * 資源與驗證：每次呼叫借用單一租約，查詢結束即歸還。只有明確查無替代鍵回傳空值。未知傳輸或讀回不符時要求淘汰租約，已確認的呼叫端取消不要求淘汰。
 * 次要清理故障交共用告警，保留原錯誤或原取消；只有歸還單獨失敗時，該錯誤直接向上傳遞並阻止發布帳戶。無背景工作、快取或寫入。合成 SDK 驗證多重故障下的原始例外及清理順序，實機須線 C 交接。
 */
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>依 C-032 的案件 Lookup 替代鍵讀回本產品已建立的測試教會，不以名稱或租戶代碼推測。</summary>
internal sealed class D365TenantApplicationAccountLookup(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics)
{
    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private const string ApplicationLookup = "new_applicationid";
    private const int AlternateKeyNotFound = unchecked((int)0x80060891);
    private const int Yes = 100000001;
    private const int PendingSlot = 100000004;

    /// <summary>使用已授權案件主鍵查找唯一測試教會。未知的 SDK 例外及所有權不符都必須向上層報錯。</summary>
    internal Guid? FindByApplication(Guid applicationId, CancellationToken cancellationToken) =>
        FindAccountByApplication(applicationId, cancellationToken)?.AccountId;

    /// <summary>在同一查詢中讀回帳戶身分與已保存的候補狀態。舊資料缺生命週期欄位時不宣稱進入候補。</summary>
    internal (Guid AccountId, bool WaitingForSlot)? FindAccountByApplication(Guid applicationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (applicationId == Guid.Empty)
            throw new ArgumentException("A verified application identifier is required.", nameof(applicationId));

        var lease = manager.Acquire(cancellationToken);
        Exception? primary = null;
        try
        {
            var request = new RetrieveRequest
            {
                Target = new EntityReference(Account, ApplicationLookup, new EntityReference(Application, applicationId)),
                ColumnSet = new ColumnSet(ApplicationLookup, "new_product", "new_istenant", "new_istesttenant", "statecode",
                    "new_lifecyclestatus")
            };
            RetrieveResponse? response;
            try
            {
                response = lease.Service.Execute(request) as RetrieveResponse;
            }
            catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == AlternateKeyNotFound)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (response?.Entity is not { LogicalName: Account } row || row.Id == Guid.Empty ||
                row.GetAttributeValue<EntityReference>(ApplicationLookup) is not { LogicalName: Application } reference ||
                reference.Id != applicationId || reference.KeyAttributes.Count != 0 ||
                row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
                row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != Yes ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("Application account lookup returned an invalid record.");

            return (row.Id, row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == PendingSlot);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.ApplicationAccountLookup.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.ApplicationAccountLookup.Release");
            }
        }
    }
}
