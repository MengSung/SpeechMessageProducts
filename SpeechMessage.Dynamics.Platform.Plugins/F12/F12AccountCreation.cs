/*
檔案整體說明
目的與定位：在受限父 Action 已 Claim 原保留後，從同一次組織事務建立 C-041 原案的預定帳戶。
主要流程：重驗父訊息、原操作者與原案版次，建立固定欄位及原 Lookup，讓真正同步子 Create 守門執行。
原建立回覆與已讀回的帳戶識別、測試代碼、影子鍵、生命周期及正式版本完整一致才回傳。
只有伺服器核准的專用彩排基準案才在同一 Create 帶正式帳戶 GUID 保留識別，並在事務內重讀相同值。
使用邊界與維護：權威原案與允許的執行身分由組合根核實，任何輸入都不是建立授權；SDK 為平台當次借用，
本檔不留存服務、帳戶名、記憶體快取或其他背景資源。跨程序唯一性由 Active 核定索引仲裁。
失敗及驗證：找不到原 row、版本不符、撞鍵、未知結果或缺守門時拋原錯並交平台放棄事務。
不能自動改建另一筆、直接標記測試或以本地成功取代具名實機讀回。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>由伺服器從已核准的同產品原案件讀取的必要借用投影，不能作為對外回執。</summary>
/// <param name="Id">原案件正式主鍵。</param>
/// <param name="Version">最新正式 RowVersion，須等於原保留中的版次。</param>
/// <param name="Label">用於原帳戶的核定名稱，只在當輪資料存取。</param>
internal sealed record F12ApprovedApplication(Guid Id, string Version, string Label)
{
    /// <summary>只能由伺服器同案同輪清冊確認，父命令的參數與帳戶名稱均無法單獨取得這個資格。</summary>
    internal bool RetainRehearsalBaseline { get; init; }
}

/// <summary>沿封存的預定主鍵建立 C-041 帳戶，回覆不明時留給原操作讀回。</summary>
internal static class F12AccountCreation
{
    /// <summary>彩排基準帳戶的伺服器專用保留識別。使用帳戶正式主鍵的小寫 D 格式。</summary>
    internal const string RehearsalBaseline = "new_f12rehearsalbaselineid";

    /// <summary>保護用唯一影子欄，只能從核定父交易原代碼導出。</summary>
    internal const string ProtectedCode = "new_f12protectedcode";

    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private const int Yes = 100000001;
    private const int PendingActivation = 100000001;
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只在核定的原 Create 事務建立一筆，正式 SDK 失敗不捕捉、不改查、不重送。</summary>
    internal static F12Account Run(IOrganizationService service, IPluginExecutionContext context, F12Reservation parent,
        F12ApprovedApplication application, Guid accountId)
    {
        var planned = parent.Account;
        var scope = parent.Scope;
        if (context.OrganizationName != "goodshepherd20" || context.OrganizationId != OrganizationId ||
            !context.IsInTransaction || context.Mode != 0 || context.Stage != 30 || context.Depth != 1 ||
            context.MessageName != F12ParentRequest.CreateMessage || context.UserId == Guid.Empty ||
            parent.Authorization.OrganizationId != OrganizationId || parent.Authorization.OrganizationName != context.OrganizationName ||
            parent.Authorization.Operator == Guid.Empty || parent.Authorization.Operator != context.InitiatingUserId ||
            parent.Authorization.Round == Guid.Empty ||
            parent.State != F12State.Reserved || parent.Id == Guid.Empty ||
            parent.Generation <= 0 || parent.CreateOperation == Guid.Empty || planned is null ||
            planned.ReservationId != parent.Id || planned.CreateOperation != parent.CreateOperation ||
            planned.Id != accountId || accountId == Guid.Empty || planned.ApplicationId != scope.ApplicationId ||
            planned.ApplicationTable != Application || planned.Version.Length != 0 || planned.TestTenant ||
            scope.ApplicationId == Guid.Empty || planned.Code != scope.Code ||
            application.Id != scope.ApplicationId || application.Version != scope.ApplicationVersion ||
            !F12ReservationRowClaim.ValidVersion(application.Version) || string.IsNullOrWhiteSpace(application.Label) ||
            application.Label.Length > 100 || application.Label.Any(char.IsControl) ||
            !TryGetRehearsalBaseline(parent, application, accountId, out var retention))
            throw Rejected();

        var account = new Entity(Account, accountId)
        {
            ["name"] = application.Label,
            ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(Yes),
            ["new_tenantcode"] = scope.Code,
            [ProtectedCode] = scope.Code,
            ["new_applicationid"] = new EntityReference(Application, scope.ApplicationId),
            ["new_lifecyclestatus"] = new OptionSetValue(PendingActivation),
        };
        var columns = new ColumnSet("name", "new_product", "new_istenant", "new_tenantcode", ProtectedCode,
            "new_applicationid", "new_lifecyclestatus", "new_istesttenant", "versionnumber");
        if (retention != null)
        {
            // 初次子 Create 就綁正式 GUID，沒有標記尚未生效但已可清理的中間提交。
            account[RehearsalBaseline] = retention;
            columns.AddColumn(RehearsalBaseline);
        }
        if (service.Create(account) != accountId)
            throw Rejected();

        var actual = service.Retrieve(Account, accountId, columns);
        if (actual is null || actual.LogicalName != Account || actual.Id != accountId ||
            !F12ReservationRowClaim.ValidVersion(actual.RowVersion) ||
            actual.GetAttributeValue<string>("name") != application.Label ||
            actual.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            actual.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
            actual.GetAttributeValue<string>("new_tenantcode") != scope.Code ||
            actual.GetAttributeValue<string>(ProtectedCode) != scope.Code ||
            actual.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != PendingActivation ||
            actual.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value is not (null or 100000000) ||
            actual.GetAttributeValue<EntityReference>("new_applicationid") is not { LogicalName: Application } original ||
            original.Id != scope.ApplicationId ||
            retention != null && (!actual.Attributes.TryGetValue(RehearsalBaseline, out var marker) || !retention.Equals(marker)))
            throw Rejected();
        return planned with { Version = actual.RowVersion };
    }

    /// <summary>父寫入與子守門共用保留規則。唯有已核對的同案版次和一般彩排範圍可從正式主鍵導出持久識別。</summary>
    internal static bool TryGetRehearsalBaseline(F12Reservation parent, F12ApprovedApplication application,
        Guid accountId, out string? retention)
    {
        retention = null;
        if (application.Id != parent.Scope.ApplicationId || application.Version != parent.Scope.ApplicationVersion)
            return false;
        if (!application.RetainRehearsalBaseline)
            return true;
        if (!parent.Authorization.IsRehearsal || parent.Authorization.IsStressRound ||
            !parent.Authorization.AllowsCode(parent.Scope.Code) || accountId == Guid.Empty ||
            application.Label.IndexOf("彩排基準", StringComparison.Ordinal) < 0)
            return false;
        retention = accountId.ToString("D");
        return true;
    }

    /// <summary>固定拒絕碼不攜帶核定教會名稱、正式 GUID、查詢結果或資料權限。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_APPROVED_ACCOUNT_CREATE_REJECTED");
}
