/*
檔案整體說明
目的與定位：從 F12 父 Action 借用的同一 Dynamics 事務，讀回 C-041 原開通申請的權威核准狀態。
主要流程：先把伺服器回合核准與執行授權、原案、版次及代碼逐一比對，再依正式 GUID 查最多兩筆。
從 SDK 讀回當前版本、營運核准身分及時間，並逐項核對原列的三個核驗旗標與操作紀錄。
每項紀錄必須有原事件、正版次、格式有效的操作者及不晚於核准時刻的 UTC；缺證據的舊格式不得進受限父交易。
信任與隔離：核准清冊仍須由伺服器證明當輪可用且核驗清單完整。呼叫端所帶原案及版次只是查詢提示，
沒有核准清冊時不讀資料。只讀固定產品之原案欄位，不讀申請人的電話、地址或 LINE 身分。
生命週期：借用的 SDK 和事務由平台持有，查回的資料列只存活到本次同步方法返回，無快取、背景工作或重試。核驗 JSON 上限沿 Memo 的 2,000 字，只在方法內解析及釋放，稽核身分不回傳或落日誌。
拒絕及未知 SDK 錯誤均不交付建戶資料。以合成父 Action 事務驗證拒絕前無寫入或回執。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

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
                "new_verifiedby", "new_verifiedon", "new_rejectreason", "new_orgname", "new_verifychecklist", "versionnumber"),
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
            string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
            !HasCompleteChecklist(row.Attributes.TryGetValue("new_verifychecklist", out var checklist) ? checklist : null,
                approval.ReviewedUtc))
            return null;

        return new F12ApprovedApplication(row.Id, row.RowVersion, name)
        {
            RetainRehearsalBaseline = approval.RetainRehearsalBaseline,
        };
    }

    /// <summary>只承認同一案件列上各自有稽核的三個 GS-D14 核驗項目。舊三旗標格式仍由原營運流程處理。</summary>
    private static bool HasCompleteChecklist(object? rawChecklist, DateTime reviewedUtc)
    {
        if (rawChecklist is not string { Length: > 0 and <= 2000 } json)
            return false;

        using var source = new StringReader(json);
        using var reader = new JsonTextReader(source) { MaxDepth = 3, DateParseHandling = DateParseHandling.None };
        try
        {
            var root = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
            });
            if (reader.Read() || root.Count != 6 ||
                !IsVerified(root["identityAndNameVerified"]) ||
                !IsVerified(root["publicPhoneCallbackVerified"]) ||
                !IsVerified(root["authorizedRepresentativeDeclared"]))
                return false;

            var identity = ReadAuditEvent(root["identityAudit"], reviewedUtc);
            var callback = ReadAuditEvent(root["callbackAudit"], reviewedUtc);
            var representative = ReadAuditEvent(root["representativeAudit"], reviewedUtc);
            return identity is not null && callback is not null && representative is not null &&
                identity != callback && identity != representative && callback != representative;
        }
        catch (JsonException)
        {
            // 持久資料格式不完整是可預期的授權拒絕；不可將可能含核驗者身分的 JSON／解析訊息帶出。
            return false;
        }
    }

    /// <summary>只接受實際 JSON true，不把資料修補用的文字與數字解讀為已核驗。</summary>
    private static bool IsVerified(JToken? value) => value is JValue { Type: JTokenType.Boolean, Value: true };

    /// <summary>驗證原 Webhook 稽核形狀與時間先後，短暫回傳事件識別只供同案去重。</summary>
    private static string? ReadAuditEvent(JToken? audit, DateTime reviewedUtc)
    {
        if (audit is not JObject { Count: 4 } entry ||
            entry["eventId"] is not JValue { Type: JTokenType.String, Value: string { Length: > 0 and <= 64 } eventId } ||
            eventId.Any(c => c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.')) ||
            entry["revision"] is not JValue { Type: JTokenType.Integer, Value: long and > 0 and <= int.MaxValue } ||
            entry["operatorLineUserId"] is not JValue { Type: JTokenType.String, Value: string { Length: 33 } actor } ||
            actor[0] != 'U' || actor.Skip(1).Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            entry["recordedAtUtc"] is not JValue { Type: JTokenType.String, Value: string timestamp } ||
            !(timestamp.EndsWith("Z", StringComparison.Ordinal) || timestamp.EndsWith("+00:00", StringComparison.Ordinal)) ||
            !DateTimeOffset.TryParseExact(timestamp, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var recordedUtc) ||
            recordedUtc.Offset != TimeSpan.Zero || recordedUtc == default || recordedUtc.UtcDateTime > reviewedUtc)
            return null;

        return eventId;
    }
}
