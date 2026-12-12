/*
檔案整體說明
目的與定位：將 CX-034 已驗形狀的 Xrm 父 Action 接至原保留交易與固定輸出。
主要流程：透過伺服器提供的權威解析器驗證當次核定者、執行身分、組織和回合後，分派保留、建戶、確認及清理。
完整同案權威結果存在後才把特定動詞的純值寫進平台輸出。任何拒絕需往上拋，由平台放棄同一同步事務。
明確選取第 2 版入口時，整份強型別回執先轉換為傳輸形狀，再寫入平台輸出。持久回合入口先讀同組織及實際 SDK 身分，再組合原交易與獨立的有效權限、時間和清理查證。
使用邊界與維護：權威解析器由已核定登錄的外掛組合根提供，不能由 InputParameters、SharedVariables 或 caller 注入。
本檔不註冊訊息、不升權；交易、連線、取消、逾時與輸出生命週期由平台及外層 owner 管理。
資源與驗證：已讀回投影限定單次交易，無共用集合或重試。離線可驗解析及輸出契約，實機須另證正式解析器與事務。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>由權威入口核准的執行。只在當次根同步交易中借用，不允許呼叫端提供或快取。</summary>
/// <param name="Authorization">從正式回合、執行身分和受限範圍得到的授權。</param>
/// <param name="Executor">當次組織服務以核定的實際身分執行。</param>
/// <param name="Transaction">由已核定入口借用，具備同交易和原資料守門。</param>
internal sealed record F12Execution(F12Authorization Authorization, Guid Executor, IF12ReservationTransaction Transaction);

/// <summary>只執行固定 F12 動詞與輸出。沒有已核准組合入口時不注入預設權限或假交易。</summary>
internal static class F12ParentDispatch
{
    /// <summary>輸入與權威同時有效才將命令送入原事務。拋出後不補寫回執，也不釋放平台擁有的交易。</summary>
    internal static void Run(IPluginExecutionContext context, Func<F12ParentRequest, F12Execution?> resolve) =>
        Run(context, resolve, wireV2: false);

    /// <summary>供受限組合入口明確選取第 2 版傳輸，仍經原平台、身分及交易守門。</summary>
    internal static void RunV2(IPluginExecutionContext context, Func<F12ParentRequest, F12Execution?> resolve) =>
        Run(context, resolve, wireV2: true);

    /// <summary>從借用的 SDK、正式管線及持久回合核准清冊組合原父交易。執行和回收證據仍由伺服器提供。</summary>
    internal static void RunV2WithPersistedGrant(IPluginExecutionContext context, IOrganizationService service,
        IF12RuntimeEvidence runtime) =>
        RunV2(context, request =>
        {
            var approval = F12RoundGrantReader.Read(service, context, request.Scope);
            if (approval is null)
                return null;
            var evidence = new PersistedRoundEvidence(approval, runtime);
            return new F12Execution(approval.Authorization, context.UserId,
                new F12XrmReservationTransaction(service, context, approval.Authorization, context.UserId, evidence));
        });

    /// <summary>把核准投影封在這次父 Action，同一回合可借用其餘權威查證但不能由查證元件替換核准原案。</summary>
    private sealed class PersistedRoundEvidence(F12OriginalApproval approval, IF12RuntimeEvidence runtime) : IF12RoundEvidence
    {
        /// <summary>核准清冊及獨立的執行前置皆符合，才能進到交易核心。</summary>
        public bool IsReady(IPluginExecutionContext context, F12Authorization authorization) =>
            approval.Authorization == authorization && runtime.IsReady(context, authorization);

        /// <summary>精確綁定核准清冊的原案件、版次與回合。</summary>
        public F12OriginalApproval? AuthorizeOriginal(F12Authorization authorization, F12Scope scope) =>
            approval.Authorization == authorization && approval.Scope == scope ? approval : null;

        /// <summary>把當次時間觀察保留給獨立同機權威，不將清冊資料當作現在時間。</summary>
        public F12ClockObservation ObserveClock(F12Authorization authorization) => runtime.ObserveClock(authorization);

        /// <summary>由精確清冊 owner 證明原帳戶之外無殘留。</summary>
        public bool PrepareAccountRemoval(F12Reservation reservation, F12Account account) =>
            runtime.PrepareAccountRemoval(reservation, account);

        /// <summary>由同一回合的權威清查核對操作範圍與預期基線。</summary>
        public bool CleanupMatchesBaseline(F12Reservation reservation) => runtime.CleanupMatchesBaseline(reservation);
    }

    /// <summary>保留原權威分派，只有輸入解析和完整輸出投影依伺服器選定的傳輸版本決定。</summary>
    private static void Run(IPluginExecutionContext context, Func<F12ParentRequest, F12Execution?> resolve, bool wireV2)
    {
        var request = wireV2 ? F12ParentRequest.ReadV2(context) : F12ParentRequest.Read(context);
        if (context.OutputParameters.Count != 0)
            throw Rejected();
        var execution = resolve(request);
        if (execution is null || execution.Executor != context.UserId ||
            execution.Authorization.Operator != context.InitiatingUserId ||
            execution.Authorization.OrganizationId != context.OrganizationId ||
            execution.Authorization.OrganizationName != context.OrganizationName ||
            execution.Authorization.Round == Guid.Empty)
            throw Rejected();

        var auth = execution.Authorization;
        var tx = execution.Transaction;
        var command = new F12Command(request.Scope, request.ReservationId, request.Generation, request.Operation);
        var candidate = request.Verb switch
        {
            F12ParentVerb.Reserve => ReservationReceipt(
                F12ReservationAction.Reserve(tx, auth, request.Scope, request.Operation), request),
            F12ParentVerb.Create => ReservationReceipt(F12ReservationAction.Create(tx, auth, command), request),
            F12ParentVerb.Confirm => ConfirmationReceipt(
                F12ReservationAction.Confirm(tx, auth, command, request.AccountId, request.AccountVersion!), request),
            F12ParentVerb.BeginCleanup => ReservationReceipt(
                F12ReservationAction.BeginCleanup(tx, auth, command, request.AccountId), request),
            F12ParentVerb.FinishCleanup => ReservationReceipt(
                F12ReservationAction.FinishCleanup(tx, auth, command, request.AccountId), request),
            _ => throw Rejected()
        };

        var output = wireV2 ? F12ParentWireV2.Encode(candidate) : candidate;
        foreach (var item in output)
            context.OutputParameters.Add(item.Key, item.Value);
    }

    /// <summary>保存原案、回合、保留及世代。帳戶尚未建立時，回執不能出現帳戶主鍵。</summary>
    private static ParameterCollection ReservationReceipt(F12Reservation row, F12ParentRequest request)
    {
        var output = ScopeReceipt(row.Scope, row.Id, row.Generation, row.Authorization.Round,
            row.LastUtc, row.Authorization.OrganizationId, request);
        output.Add("ExpiresUtc", row.ExpiresUtc);
        output.Add("State", (int)row.State);
        if (row.Account is { } account)
            AddAccount(output, account);
        return output;
    }

    /// <summary>確認回執由同一次交易保存，從正式列取回原確認主鍵、時間、旗標及版本。</summary>
    private static ParameterCollection ConfirmationReceipt(F12Confirmation receipt, F12ParentRequest request)
    {
        var output = ScopeReceipt(receipt.Scope, receipt.ReservationId, receipt.Generation, receipt.Round,
            receipt.Utc, receipt.OrganizationId, request);
        output.Add("ConfirmationId", receipt.Id);
        AddAccount(output, receipt.Account);
        return output;
    }

    /// <summary>任何結果都須錨定原案與同一保留，不把其他交易的結果寫進本次平台回應。</summary>
    private static ParameterCollection ScopeReceipt(F12Scope scope, Guid reservation, int generation, Guid round,
        DateTime observedUtc, Guid organization, F12ParentRequest request)
    {
        if (scope != request.Scope || reservation == Guid.Empty ||
            (request.ReservationId != Guid.Empty && reservation != request.ReservationId) ||
            generation < request.Generation || round == Guid.Empty || observedUtc.Kind != DateTimeKind.Utc)
            throw Rejected();
        return new ParameterCollection
        {
            ["OrganizationId"] = organization, ["RoundId"] = round,
            ["ApplicationId"] = scope.ApplicationId, ["ApplicationVersion"] = scope.ApplicationVersion,
            ["TenantCode"] = scope.Code, ["ReservationId"] = reservation, ["Generation"] = generation,
            ["OperationId"] = request.Operation, ["ObservedUtc"] = observedUtc,
        };
    }

    /// <summary>輸出必要正式資料，不攜帶權限、原案件本文、主體或平台上下文。</summary>
    private static void AddAccount(ParameterCollection output, F12Account account)
    {
        output.Add("AccountId", account.Id);
        output.Add("AccountVersion", account.Version);
        output.Add("ApplicationLookup", new EntityReference(account.ApplicationTable, account.ApplicationId));
        output.Add("TestTenant", account.TestTenant);
    }

    /// <summary>固定拒絕碼以避免洩漏其他回合、案件或角色的存在。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_PARENT_DISPATCH_REJECTED");
}
