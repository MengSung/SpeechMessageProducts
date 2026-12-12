/*
檔案整體說明
目的與定位：從 F12 父 Action 借用的同一 Dynamics 事務，讀回 C-041 原開通申請的權威核准狀態。
主要流程：先把伺服器回合核准與執行授權、原案、版次及代碼逐一比對，再依正式 GUID 查最多兩筆。
從 SDK 讀回當前版本、營運核准狀態及審核身分與時間，得到帳戶子 Create 所需的最小投影。
信任與隔離：核准清冊仍須由伺服器證明當輪可用且核驗清單完整。呼叫端所帶原案及版次只是查詢提示，
沒有核准清冊時不讀資料。只讀固定產品之原案欄位，不讀申請人的電話、地址或 LINE 身分。
生命週期：借用的 SDK 和事務由平台持有，查回的資料列只存活到本次同步方法返回，無快取、背景工作或重試。
拒絕及未知 SDK 錯誤均不交付建戶資料。以合成父 Action 事務驗證拒絕前無寫入或回執。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>伺服器在驗完原案核驗清單及核定測試清冊後提供的綁定，只供本次同步事務比對。</summary>
/// <param name="Authorization">核定組織、原操作者與回合識別。</param>
/// <param name="Scope">核定案件 GUID、資料列版次及唯一測試代碼。</param>
/// <param name="Reviewer">核定案件的營運審核者 Contact 主鍵，與 F12 執行者是不同角色。</param>
/// <param name="ReviewVersion">核定審核內容版次，與資料列 RowVersion 分開檢查。</param>
/// <param name="ReviewedUtc">權威清冊所引用的原核准 UTC 時刻。</param>
/// <param name="RetainRehearsalBaseline">當輪清冊明確指定這個案件建立長期保留的彩排基準。</param>
internal sealed record F12OriginalApproval(F12Authorization Authorization, F12Scope Scope,
    Guid Reviewer, int ReviewVersion, DateTime ReviewedUtc, bool RetainRehearsalBaseline = false);

/// <summary>只讀當輪核定的正式原案，向建戶路徑提供最小且已比對的權威資料。</summary>
internal static class F12OriginalApplicationReader
{
    private const string Table = "new_tenantapplication";

    /// <summary>使用同次借用的 SDK。沒有精確的原案核准清冊時不查服務，未知 I/O 錯誤原樣離開父事務。</summary>
    internal static F12ApprovedApplication? Read(IOrganizationService service, F12Authorization authorization,
        F12Scope scope, F12OriginalApproval? approval)
    {
        if (approval is null || approval.Authorization != authorization || approval.Scope != scope ||
            authorization.OrganizationName != "goodshepherd20" || !authorization.AllowsCode(scope.Code) ||
            scope.ApplicationId == Guid.Empty || !F12ReservationRowClaim.ValidVersion(scope.ApplicationVersion) ||
            approval.Reviewer == Guid.Empty || approval.ReviewVersion <= 0 ||
            approval.ReviewedUtc.Kind != DateTimeKind.Utc || approval.ReviewedUtc == default)
            return null;

        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("statecode", "new_product", "new_appstatus", "new_reviewversion",
                "new_verifiedby", "new_verifiedon", "new_rejectreason", "new_orgname", "versionnumber"),
        };
        query.Criteria.AddCondition("new_tenantapplicationid", ConditionOperator.Equal, scope.ApplicationId);
        var rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1)
            return null;

        var row = rows.Entities[0];
        if (row.LogicalName != Table || row.Id != scope.ApplicationId || row.RowVersion != scope.ApplicationVersion ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            row.GetAttributeValue<OptionSetValue>("new_appstatus")?.Value != 100000003 ||
            row.GetAttributeValue<int?>("new_reviewversion") != approval.ReviewVersion ||
            !Guid.TryParseExact(row.GetAttributeValue<string>("new_verifiedby"), "D", out var reviewer) ||
            reviewer != approval.Reviewer ||
            row.GetAttributeValue<DateTime?>("new_verifiedon") is not { } reviewed ||
            reviewed.Kind == DateTimeKind.Local || reviewed.Ticks != approval.ReviewedUtc.Ticks ||
            row.Attributes.TryGetValue("new_rejectreason", out var rejection) && rejection is not null ||
            row.GetAttributeValue<string>("new_orgname") is not { Length: <= 100 } name ||
            string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            return null;

        return new F12ApprovedApplication(row.Id, row.RowVersion, name)
        {
            RetainRehearsalBaseline = approval.RetainRehearsalBaseline,
        };
    }
}
