/*
 * 檔案整體說明
 *
 * 目的與定位：F12 父動作完成註冊後，核對五動詞的故障注入與獨立回滾讀回是否屬同一核定回合。
 * 主要功能與流程：部署端提供已核對的註冊圖回執，獨立的驗收端提供核定合成原案及交易證據。
 * 依正式 Custom API 主鍵、原案、業務操作、租約、時間及資源指紋逐筆比對，拒絕交叉引用或缺件。
 * 使用邊界與維護：輸入只接受可信伺服器與核准來源的拆離投影。指紋用於完整性比對，不能認證
 * 提供者；此處既不提交交易，也不將通過資格視為執行許可。既有註冊前守門照原契約處理。
 * 生命週期與驗證：不持有 SDK 租約、使用者狀態、時計或背景工作。固定五動詞的索引限本次呼叫；
 * 獨立觀察租約與實際清理由取證端持有。離線故障向量驗證跨註冊、跨案、跨回合及不完整回執。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Preflight = SpeechMessage.Dynamics.Deployment.Schema.F12ParentDeploymentPreflight;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>驗證父動作註冊後的整輪回滾資格；呼叫端持有本次核准與權威取證來源。</summary>
internal static class F12ParentRollbackReadback
{
    /// <summary>已讀回的父動作唯一名稱與服務端正式主鍵；兩者在同圖內都必須唯一。</summary>
    internal sealed record RegisteredAction(string Action, Guid CustomApiId);

    /// <summary>出自註冊器完整圖查詢的回執；固定識別、外掛及權限供驗收端核對同一部署。</summary>
    internal sealed record Registration(Preflight.Target Target, Guid ApprovalId, string WireVersion, string WireEvidenceSha256,
        Preflight.PluginIdentity Plugin, Preflight.PrivilegeIdentity Privilege, DateTimeOffset VerifiedUtc,
        string PlanSha256, string GraphSha256, IReadOnlyList<RegisteredAction> Actions);

    /// <summary>回滾讀回核定的單一動詞、合成原案和業務操作；正式 API 主鍵由註冊回執比對。</summary>
    internal sealed record ActionScope(string Action, Guid CustomApiId, Guid ApplicationId, string ApplicationVersion,
        string TenantCode, Guid OperationId);

    /// <summary>獨立核定的驗收回合與允許清單。每個操作識別只可在本回合出現一次。</summary>
    internal sealed record ApprovedRound(Guid RoundId, Guid OrganizationId, Guid ApprovalId,
        Guid RegistrationObservationId, string GraphSha256, Guid ExecutorId, Guid OperatorId,
        Guid ClockAuthorityId, IReadOnlyList<ActionScope> Actions);

    /// <summary>由指定原案獨立查得的完整資源投影指紋。租約為取證來源識別，並可跨動詞共用。</summary>
    internal sealed record Snapshot(Guid OrganizationId, Guid RoundId, ActionScope Scope, Guid LeaseId, DateTimeOffset ObservedUtc,
        bool Complete, string ResourceSha256);

    /// <summary>由故障回合的權威追蹤確認實際執行身分、註冊圖與獨立時計，不能由核准值補填。</summary>
    internal sealed record ObservedExecution(Guid OrganizationId, Guid RegistrationObservationId, string GraphSha256,
        Guid ExecutorId, Guid OperatorId, Guid ClockAuthorityId, bool IndependentClockVerified);

    /// <summary>單次交易故障觀察。既有管線證據須與該原案的獨立基線及回滾後查詢同時成對。</summary>
    internal sealed record Evidence(Guid RoundId, ActionScope Scope, Guid ExecutionLeaseId,
        DateTimeOffset StartedUtc, DateTimeOffset FailedUtc, bool InjectedFaultObserved,
        ObservedExecution Execution, Preflight.TransactionWitness Pipeline, Snapshot Before, Snapshot After);

    /// <summary>核對固定五動詞與全部獨立回滾觀察。任一動詞失敗拒絕整輪，不產生部分資格。</summary>
    internal static void Verify(Registration registration, Preflight.ApprovedRuntime runtime, ApprovedRound round,
        IReadOnlyList<Evidence> evidence)
    {
        var expected = F12ParentActionDeployment.Candidate();
        if (registration.Target.Organization != expected.Organization || registration.Target.OrganizationId != expected.OrganizationId ||
            registration.Target.WhoAmIOrganizationId != expected.OrganizationId || registration.Target.ObservationId == Guid.Empty ||
            round.OrganizationId != expected.OrganizationId || runtime.OrganizationId != expected.OrganizationId ||
            round.RoundId == Guid.Empty || round.ApprovalId == Guid.Empty || round.ApprovalId != registration.ApprovalId ||
            round.ApprovalId != runtime.ApprovalId || round.RegistrationObservationId != registration.Target.ObservationId ||
            !IsSha256(registration.GraphSha256) || round.GraphSha256 != registration.GraphSha256 ||
            registration.Plugin != runtime.Plugin || registration.Privilege != runtime.Privilege ||
            round.ClockAuthorityId == Guid.Empty || round.ClockAuthorityId != runtime.ClockAuthorityId ||
            round.ExecutorId == Guid.Empty || round.ExecutorId != runtime.ExecutorId ||
            round.OperatorId == Guid.Empty || round.OperatorId != runtime.OperatorId || !IsUtc(registration.VerifiedUtc))
            throw Invalid("registration or round identity");

        var names = expected.Actions.Select(action => action.Name).ToHashSet(StringComparer.Ordinal);
        if (registration.Actions.Count != names.Count ||
            registration.Actions.Any(action => action is null || action.CustomApiId == Guid.Empty) ||
            !names.SetEquals(registration.Actions.Select(action => action.Action)) ||
            registration.Actions.Select(action => action.CustomApiId).Distinct().Count() != names.Count ||
            round.Actions.Count != names.Count || round.Actions.Any(action => !ValidScope(action)) ||
            round.Actions.Select(action => action.OperationId).Distinct().Count() != names.Count ||
            !names.SetEquals(round.Actions.Select(action => action.Action)) || evidence.Count != names.Count ||
            evidence.Any(item => item is null || item.Scope is null || item.Pipeline is null) ||
            !names.SetEquals(evidence.Select(item => item.Scope.Action)))
            throw Invalid("action coverage");

        var registeredIds = registration.Actions.ToDictionary(action => action.Action, action => action.CustomApiId, StringComparer.Ordinal);
        var approvedScopes = round.Actions.ToDictionary(action => action.Action, StringComparer.Ordinal);
        var executionLeases = evidence.Select(item => item.ExecutionLeaseId).ToHashSet();
        var approvedExecution = new ObservedExecution(round.OrganizationId, round.RegistrationObservationId, round.GraphSha256,
            round.ExecutorId, round.OperatorId, round.ClockAuthorityId, IndependentClockVerified: true);
        foreach (var item in evidence)
        {
            if (item.RoundId != round.RoundId || item.Execution != approvedExecution || approvedScopes[item.Scope.Action] != item.Scope ||
                registeredIds[item.Scope.Action] != item.Scope.CustomApiId || item.Pipeline.Action != item.Scope.Action)
                throw Invalid("action scope");
            RequireIndependentRollback(registration, item, executionLeases);
        }

        Preflight.RequireWitnesses(evidence.Select(item => item.Pipeline).ToArray(), expected.Pipeline, names);
    }

    /// <summary>沿用原核准案件的正整數標準版次與測試教會代碼形狀，不從名稱或其他案件推定身分。</summary>
    internal static bool ValidScope(ActionScope? scope) =>
        scope is { TenantCode.Length: 4 } && scope.ApplicationId != Guid.Empty && scope.OperationId != Guid.Empty &&
        scope.TenantCode[0] == 'g' && scope.TenantCode.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 &&
        long.TryParse(scope.ApplicationVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long version) &&
        version > 0 && scope.ApplicationVersion == version.ToString(CultureInfo.InvariantCulture);

    /// <summary>建立、故障、回滾後讀取依可信 UTC 排序。只有不含執行租約的完整原範圍等值才能採信。</summary>
    private static void RequireIndependentRollback(Registration registration, Evidence item, HashSet<Guid> executionLeases)
    {
        if (item.ExecutionLeaseId == Guid.Empty || !item.InjectedFaultObserved ||
            !IsUtc(item.StartedUtc) || !IsUtc(item.FailedUtc) || item.FailedUtc <= item.StartedUtc ||
            !MatchesScope(item.Before, item, executionLeases) || !MatchesScope(item.After, item, executionLeases) ||
            item.Before.ObservedUtc < registration.VerifiedUtc || item.Before.ObservedUtc >= item.StartedUtc ||
            item.After.ObservedUtc <= item.FailedUtc || item.Before.ResourceSha256 != item.After.ResourceSha256)
            throw Invalid("independent rollback readback");
    }

    /// <summary>驗快照範圍、完整性及獨立租約。讀取不能依任何實際送出驗收動詞的連線取得。</summary>
    private static bool MatchesScope(Snapshot? snapshot, Evidence item, HashSet<Guid> executionLeases) =>
        snapshot is { Complete: true } && snapshot.OrganizationId == item.Execution.OrganizationId &&
        snapshot.RoundId == item.RoundId && snapshot.Scope == item.Scope &&
        snapshot.LeaseId != Guid.Empty && !executionLeases.Contains(snapshot.LeaseId) &&
        IsUtc(snapshot.ObservedUtc) && IsSha256(snapshot.ResourceSha256);

    /// <summary>限定由驗收來源提供的非預設 UTC 時間，避免混用本地時間或空時間。</summary>
    private static bool IsUtc(DateTimeOffset value) => value != default && value.Offset == TimeSpan.Zero;

    /// <summary>只接受可與部署工具及權威資源投影直接核對的大寫 SHA-256。</summary>
    private static bool IsSha256(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    /// <summary>只記固定失敗類別；不將任何原案內容、識別或原始故障明細連帶寫入錯誤。</summary>
    private static InvalidDataException Invalid(string gate) => new($"F12 parent rollback evidence rejected ({gate}).");
}
