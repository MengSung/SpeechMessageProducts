/*
檔案整體說明
目的與定位：CX-034 在 D365 9.1 使用的暫定第 2 版父 Action 傳輸轉接，保留內部 Guid 契約。
主要流程：依固定動詞逐項接受精確欄名與型別，把 GUID 字串正規解析成新集合。回執以相同
標準輸出小寫 D 格式，再由分派器一次移交給 SDK。WireVersion 不進入內部交易。
使用邊界與維護：只有伺服器明確選取 V2 入口才使用此轉接。清理允許零 AccountId 原有哨兵，
正式識別一律拒絕空 GUID。原平台管線、權威身分、交易與持久去重仍由父解析與原分派負責。
每個集合限固定少量欄位，沒有 SDK 呼叫、憑證、快取、取消註冊或背景資源。任何形狀錯誤以
固定碼停止，輸出不包含原參數集合或可變參照，測試使用合成上下文而不連 D365。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>在受信任父入口轉換傳輸型別，執行狀態與資料存取由呼叫端擁有。</summary>
internal static class F12ParentWireV2
{
    private const string VersionField = "WireVersion";
    private const string Version = "2";

    /// <summary>只轉換已由訊息名稱選定的欄位。原集合保持原樣，既有解析接續驗證業務值。</summary>
    internal static ParameterCollection Decode(ParameterCollection input, F12ParentVerb verb, int expectedCount)
    {
        if (input == null || input.Count != expectedCount + 1)
            throw InvalidRequest();
        var decoded = new ParameterCollection();
        var hasVersion = false;
        foreach (var field in input)
        {
            object? value = field.Key switch
            {
                VersionField when field.Value is string version && version == Version => null,
                "ApplicationId" or "OperationId" => ReadGuid(field.Value),
                "ReservationId" when verb != F12ParentVerb.Reserve => ReadGuid(field.Value),
                "AccountId" when verb == F12ParentVerb.Confirm => ReadGuid(field.Value),
                "AccountId" when verb is F12ParentVerb.BeginCleanup or F12ParentVerb.FinishCleanup => ReadGuid(field.Value, allowEmpty: true),
                "ApplicationVersion" or "TenantCode" when field.Value is string => field.Value,
                "AccountVersion" when verb == F12ParentVerb.Confirm && field.Value is string => field.Value,
                "Generation" when verb != F12ParentVerb.Reserve && field.Value is int => field.Value,
                _ => throw InvalidRequest()
            };
            if (value == null)
                hasVersion = true;
            else
                decoded.Add(field.Key, value);
        }
        if (!hasVersion || decoded.Count != expectedCount)
            throw InvalidRequest();
        return decoded;
    }

    /// <summary>僅接受字串小寫 D 表示，反向序列化攔截 TryParseExact 可接受的大小寫和空白。</summary>
    private static Guid ReadGuid(object? value, bool allowEmpty = false)
    {
        if (value is not string text || text.Length != 36 || !Guid.TryParseExact(text, "D", out var id) ||
            (!allowEmpty && id == Guid.Empty) || !string.Equals(text, id.ToString("D"), StringComparison.Ordinal))
            throw InvalidRequest();
        return id;
    }

    /// <summary>從已核對的內部回執產生完整且脫離原集合的傳輸結果，任何未知欄位拒絕。</summary>
    internal static ParameterCollection Encode(ParameterCollection receipt)
    {
        var result = new ParameterCollection { [VersionField] = Version };
        foreach (var field in receipt)
        {
            object value = field.Key switch
            {
                "OrganizationId" or "RoundId" or "ApplicationId" or "ReservationId" or "OperationId" or "AccountId" or "ConfirmationId"
                    when field.Value is Guid id && id != Guid.Empty => id.ToString("D"),
                "ApplicationVersion" or "TenantCode" or "AccountVersion" when field.Value is string => field.Value,
                "Generation" or "State" when field.Value is int => field.Value,
                "ObservedUtc" or "ExpiresUtc" when field.Value is DateTime => field.Value,
                "TestTenant" when field.Value is bool => field.Value,
                "ApplicationLookup" when field.Value is EntityReference { LogicalName: "new_tenantapplication" } reference &&
                    reference.Id != Guid.Empty => new EntityReference(reference.LogicalName, reference.Id),
                _ => throw new InvalidOperationException("GS2_F12_PARENT_DISPATCH_REJECTED")
            };
            result.Add(field.Key, value);
        }
        return result;
    }

    /// <summary>不將輸入文字、識別或欄名回顯至呼叫端或日誌。</summary>
    private static InvalidOperationException InvalidRequest() => new("GS2_F12_PARENT_REQUEST_REJECTED");
}
