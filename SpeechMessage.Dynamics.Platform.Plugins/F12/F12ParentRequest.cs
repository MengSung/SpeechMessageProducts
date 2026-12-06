/*
檔案整體說明
目的與定位：在 CX-034 F12 自訂 API 取得交易及原案之前，解析 D365 伺服器管線與固定業務參數。
主要流程：校驗組織正式 ID、同步主要操作管線、根呼叫及已解析平台身分；每個動詞只接受該動詞固定的強型別參數。
第 2 版傳輸由明確入口先轉為單次使用的強型別參數，再沿用同一業務解析。
輸入不含角色、回合或時間。這些資料須由後續組織權威核實，解析成功不能提供存取權。
資源與隔離：無 SDK 呼叫、快取、背景工作或連線。讀取平台當次參數，輸出不引用原參數集合，逾時與交易仍由平台擁有。
失敗與維護：缺任一條件、輸入別名或額外參數以固定拒絕回應退出。部署登錄、父子交易與有效權限需要另行核對。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>父 Action 固定適用的動詞。這個 enum 不從用戶任意參數繫結。</summary>
internal enum F12ParentVerb
{
    Reserve,
    Create,
    Confirm,
    BeginCleanup,
    FinishCleanup,
}

/// <summary>經過 Xrm 管線與精確參數形狀檢查的業務提示。後續仍必須從伺服器取得權威授權及原操作。</summary>
/// <param name="Verb">由精確 SDK MessageName 得出的動詞。</param>
/// <param name="Scope">原案、版本及正規代碼的提示，由交易重讀驗證。</param>
/// <param name="Operation">原穩定操作識別，重播沿用，不提供權限。</param>
/// <param name="ReservationId">非 Reserve 的原保留主鍵。</param>
/// <param name="Generation">原請求的預期世代。</param>
/// <param name="AccountId">確認或清理需要的原帳戶正式主鍵。</param>
/// <param name="AccountVersion">確認前的正式帳戶 RowVersion，其他動詞留空。</param>
internal sealed record F12ParentRequest(F12ParentVerb Verb, F12Scope Scope, Guid Operation,
    Guid ReservationId, int Generation, Guid AccountId, string? AccountVersion)
{
    /// <summary>固定 Custom API 唯一名稱，父及受限子 Create 使用同一正式訊息契約。</summary>
    internal const string CreateMessage = "new_F12CreateReservedAccount";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>嚴格檢查父操作必須位於受限組織的同步事務，並只複製此動詞的強型別參數。</summary>
    internal static F12ParentRequest Read(IPluginExecutionContext context) => Read(context, wireV2: false);

    /// <summary>以第 2 版傳輸呼叫既有解析，版本和原 SDK 輸入集合不進入內部請求。</summary>
    internal static F12ParentRequest ReadV2(IPluginExecutionContext context) => Read(context, wireV2: true);

    /// <summary>兩個離線入口共用平台守門及業務解析，且必須由伺服器決定使用哪一種傳輸。</summary>
    private static F12ParentRequest Read(IPluginExecutionContext context, bool wireV2)
    {
        if (context.OrganizationName != "goodshepherd20" || context.OrganizationId != OrganizationId ||
            context.Mode != 0 || context.Stage != 30 || context.Depth != 1 || context.ParentContext != null ||
            !context.IsInTransaction || context.UserId == Guid.Empty || context.InitiatingUserId == Guid.Empty ||
            context.CorrelationId == Guid.Empty)
            throw Rejected();

        var (verb, count) = context.MessageName switch
        {
            "new_F12ReserveAccount" => (F12ParentVerb.Reserve, 4),
            CreateMessage => (F12ParentVerb.Create, 6),
            "new_F12ConfirmReservedAccount" => (F12ParentVerb.Confirm, 8),
            "new_F12BeginReservedCleanup" => (F12ParentVerb.BeginCleanup, 7),
            "new_F12FinishReservedCleanup" => (F12ParentVerb.FinishCleanup, 7),
            _ => throw Rejected()
        };
        var input = wireV2 ? F12ParentWireV2.Decode(context.InputParameters, verb, count) : context.InputParameters;
        if (input.Count != count)
            throw Rejected();

        var applicationId = Nonempty(input, "ApplicationId");
        var version = Require<string>(input, "ApplicationVersion");
        var code = Require<string>(input, "TenantCode");
        if (!F12ReservationRowClaim.ValidVersion(version) || code.Length != 4 || code[0] != 'g' ||
            code[1] is < '0' or > '9' || code[2] is < '0' or > '9' || code[3] is < '0' or > '9')
            throw Rejected();
        var scope = new F12Scope(applicationId, version, code);
        var operation = Nonempty(input, "OperationId");
        if (verb == F12ParentVerb.Reserve)
            return new F12ParentRequest(verb, scope, operation, Guid.Empty, 0, Guid.Empty, null);

        var reservation = Nonempty(input, "ReservationId");
        var generation = Require<int>(input, "Generation");
        if (generation < 0 || generation == int.MaxValue)
            throw Rejected();
        if (verb == F12ParentVerb.Create)
            return new F12ParentRequest(verb, scope, operation, reservation, generation, Guid.Empty, null);

        var account = Require<Guid>(input, "AccountId");
        if (verb != F12ParentVerb.Confirm)
            return new F12ParentRequest(verb, scope, operation, reservation, generation, account, null);
        var accountVersion = Require<string>(input, "AccountVersion");
        if (account == Guid.Empty || !F12ReservationRowClaim.ValidVersion(accountVersion))
            throw Rejected();
        return new F12ParentRequest(verb, scope, operation, reservation, generation, account, accountVersion);
    }

    /// <summary>原業務識別必須由正式 GUID 帶入；空 GUID 不能作為另一次新請求。</summary>
    private static Guid Nonempty(ParameterCollection input, string key)
    {
        var value = Require<Guid>(input, key);
        return value == Guid.Empty ? throw Rejected() : value;
    }

    /// <summary>只借用當次 SDK 參數，禁止字串代替 GUID、Long 代替世代或未宣告名稱。</summary>
    private static T Require<T>(ParameterCollection input, string key) =>
        input.TryGetValue(key, out var raw) && raw is T value ? value : throw Rejected();

    /// <summary>將參數與管線拒絕收斂成固定訊息，避免提供案件或權限探測資訊。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_PARENT_REQUEST_REJECTED");
}
