/*
檔案整體說明
目的與定位：核對 CX-034 C-041 受限子 Create 的 Xrm 執行管線，供未註冊的離線候選與後續外掛接線共用。
主要流程：只接受固定同步父 Action、相鄰管線層級、同交易及同關聯、核定的執行與原始操作者身分、同正式帳戶與原 Lookup，並逐欄比對核定 Target。預定主鍵及操作只來自事務內的權威保留資料。基準保留識別必須與伺服器核准用途、標籤及預定主鍵一致，普通教會不接受這個欄位。
使用邊界與維護：僅接收平台上下文和借用的權威投影，不開連線、不讀外部憑據或 SharedVariables、不保留傳入參照；判斷無副作用。正式外掛須由伺服器讀取保留並逐項證明父子事務及執行身分，且仍要覆蓋其他訊息矩陣。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>驗證受保護帳戶的子 Create。呼叫端負責一般 C-041 分流及其他寫入訊息的守門。</summary>
internal static class F12ReservedCreateContext
{
    private const string ParentMessage = F12ParentRequest.CreateMessage;
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只接受原交易內尚未完成的預定帳戶；呼叫端傳入的保留與執行者必須經伺服器驗證。</summary>
    internal static bool Allows(IPluginExecutionContext context, Guid executor, F12Reservation reservation,
        F12ApprovedApplication application)
    {
        var authorization = reservation.Authorization;
        var parent = context.ParentContext;
        if (executor == Guid.Empty || authorization.Operator == Guid.Empty ||
            authorization.Round == Guid.Empty || authorization.OrganizationId != OrganizationId ||
            authorization.OrganizationName != "goodshepherd20" || reservation.Id == Guid.Empty ||
            reservation.State != F12State.Reserved || reservation.Generation <= 0 ||
            reservation.CreateOperation == Guid.Empty || parent == null ||
            !MatchesContext(parent, authorization, executor) || !MatchesContext(context, authorization, executor) ||
            parent.MessageName != ParentMessage || parent.Stage != 30 || parent.Depth != 1 || context.Depth != 2 ||
            context.MessageName != "Create" || context.PrimaryEntityName != "account" || context.Stage != 20 ||
            context.CorrelationId == Guid.Empty || context.CorrelationId != parent.CorrelationId)
            return false;

        var planned = reservation.Account;
        if (planned == null || planned.Id == Guid.Empty || planned.ReservationId != reservation.Id ||
            planned.CreateOperation != reservation.CreateOperation || planned.ApplicationId != reservation.Scope.ApplicationId ||
            planned.ApplicationId == Guid.Empty || planned.ApplicationTable != "new_tenantapplication" ||
            planned.Code != reservation.Scope.Code || planned.TestTenant || planned.Version.Length != 0 ||
            !F12AccountCreation.TryGetRehearsalBaseline(reservation, application, planned.Id, out var retention))
            return false;

        return context.InputParameters.TryGetValue("Target", out var raw) && raw is Entity target &&
            target.LogicalName == "account" && target.Id == planned.Id &&
            target.Attributes.Count == (retention is null ? 7 : 8) &&
            target.GetAttributeValue<string>("name") == application.Label &&
            target.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            target.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == 100000001 &&
            target.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
            target.GetAttributeValue<string>("new_tenantcode") == planned.Code &&
            target.GetAttributeValue<string>(F12AccountCreation.ProtectedCode) == planned.Code &&
            !target.Contains("new_istesttenant") &&
            (retention is null ? !target.Contains(F12AccountCreation.RehearsalBaseline) :
                target.Attributes.TryGetValue(F12AccountCreation.RehearsalBaseline, out var marker) && retention.Equals(marker)) &&
            target.GetAttributeValue<EntityReference>("new_applicationid") is EntityReference original &&
            original.LogicalName == planned.ApplicationTable && original.Id == planned.ApplicationId;
    }

    /// <summary>同步事務的兩層都必須屬於原固定組織、執行身分及原操作者。</summary>
    private static bool MatchesContext(IPluginExecutionContext context, F12Authorization authorization, Guid executor) =>
        context.OrganizationId == authorization.OrganizationId && context.OrganizationName == authorization.OrganizationName &&
        context.Mode == 0 && context.IsInTransaction && context.UserId == executor &&
        context.InitiatingUserId == authorization.Operator;
}
