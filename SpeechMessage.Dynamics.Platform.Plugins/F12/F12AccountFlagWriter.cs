/*
檔案整體說明
目的與定位：CX-034 F12 同步確認交易中，以正確帳戶版本只修改測試旗標並讀回同一次提交候選。
主要流程：借用權威服務重讀正式 account、原案件 Lookup、固定產品、原代碼、影子鍵與版本；以條件式 SDK Update 寫旗標，再以同一服務讀回新版。失敗由父 Action 拋出並依平台交易回滾；回執由外層保留交易同步保存。
使用邊界與維護：只接已取得保留世代的伺服器內同步事務，禁止 caller 自帶權限、直接使用或跨組織。SDK、context 與資料列皆限定此次呼叫，無連線建立、快取或背景資源。正式登錄仍需受限身分、原時鐘及 child guard；本檔只構成受限轉接器的一步。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>從原保留唯一帳戶取得真版本，並以同版本的條件式命令轉換旗標。</summary>
internal static class F12AccountFlagWriter
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Account = "account";
    private const string Flag = "new_istesttenant";
    private const int Yes = 100000001;
    private const int No = 100000000;

    /// <summary>只修改原案 account 的測試旗標，並驗證相同 Lookup 與正式新 RowVersion，不依原呼叫者宣告成功。</summary>
    internal static F12Account Set(IOrganizationService service, IPluginExecutionContext context,
        F12Reservation reservation, F12Account expected)
    {
        var auth = reservation.Authorization;
        if (!context.IsInTransaction || context.Mode != 0 || context.OrganizationId != OrganizationId ||
            context.OrganizationName != "goodshepherd20" || auth.OrganizationId != OrganizationId ||
            auth.OrganizationName != "goodshepherd20" || auth.Operator == Guid.Empty ||
            auth.Operator != context.InitiatingUserId || auth.Round == Guid.Empty ||
            reservation.State != F12State.Created || reservation.Account != expected ||
            reservation.Id == Guid.Empty || expected.ReservationId != reservation.Id || expected.Id == Guid.Empty ||
            reservation.CreateOperation == Guid.Empty || expected.CreateOperation != reservation.CreateOperation ||
            expected.ApplicationId == Guid.Empty || expected.ApplicationId != reservation.Scope.ApplicationId ||
            expected.Code != reservation.Scope.Code || expected.ApplicationTable != "new_tenantapplication" ||
            expected.TestTenant || !F12ReservationRowClaim.ValidVersion(expected.Version))
            throw Rejected();

        var before = ReadAccount(service, expected);
        if (before.RowVersion != expected.Version || ReadFlag(before))
            throw Rejected();

        var target = new Entity(Account, expected.Id) { RowVersion = expected.Version };
        target[Flag] = new OptionSetValue(Yes);
        if (service.Execute(new UpdateRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = target,
            }) is not UpdateResponse)
            throw Rejected();

        var after = ReadAccount(service, expected);
        if (after.RowVersion == expected.Version || !ReadFlag(after))
            throw Rejected();

        return expected with { Version = after.RowVersion, TestTenant = true };
    }

    /// <summary>讀真實帳戶投影。原 Lookup、產品與兩份代碼均須和核定保留一致。</summary>
    private static Entity ReadAccount(IOrganizationService service, F12Account expected)
    {
        var row = service.Retrieve(Account, expected.Id, new ColumnSet(
            "new_product", "new_tenantcode", "new_f12protectedcode", "new_applicationid", Flag, "versionnumber"));
        if (row == null || row.Id != expected.Id || row.LogicalName != Account ||
            row.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            row.GetAttributeValue<string>("new_tenantcode") != expected.Code ||
            row.GetAttributeValue<string>("new_f12protectedcode") != expected.Code ||
            row.GetAttributeValue<EntityReference>("new_applicationid") is not EntityReference original ||
            original.LogicalName != expected.ApplicationTable || original.Id != expected.ApplicationId ||
            !F12ReservationRowClaim.ValidVersion(row.RowVersion))
            throw Rejected();
        return row;
    }

    /// <summary>既有 choice 的空值與明確否可用於首次確認；未知選項不能推定為否。</summary>
    private static bool ReadFlag(Entity account) => account.GetAttributeValue<OptionSetValue>(Flag)?.Value switch
    {
        null or No => false,
        Yes => true,
        _ => throw Rejected(),
    };

    /// <summary>固定安全拒絕訊息，不暴露識別碼或欄位值。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_ACCOUNT_FLAG_REJECTED");
}
