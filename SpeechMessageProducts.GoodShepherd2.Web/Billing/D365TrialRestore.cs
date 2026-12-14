/*
 * 檔案整體說明
 * 目的與定位：G4-2 保留期內恢復原名額。只有原取消占用明確指向 G4-1 已結清事件，才允許恢復。
 * 主要功能與流程：核對 CR-A-022 已發布關聯及唯一鍵、同教會在職更新權、原世代、原占用、待清理工作，
 * 並由帳務資料端核對付款嘗試與帳期。帳戶、名額、意圖、權限、入帳與工作一律使用同一筆版本交易。
 * 使用邊界與維護：資料只在本次借用的測試組織 SDK 租約內存活，不查銀行、不重分配名額、不重試不明交易。
 * 缺欄、狀態漂移、已接手、時間逾期或取消立即拒絕，外層釋放租約。離線測試驗缺關聯及原案衝突。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>重驗原取消與核定入帳的明確連結。綁卡、帳單建立或其他試用世代的付款都不能啟用原名額。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    private const string RestoreEvent = "new_restoreeventid";

    /// <summary>以版本比對保留快照，僅在原工作尚未開始時恢復。與清理接手競爭時只允許一方提交。</summary>
    public Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(WithPublishedContract(expected?.Scope ?? default, sdk =>
        {
            var ct = cancellationToken;
            if (expected == null || expected.State != TrialLifecycleState.Retained ||
                expected.TrialId != expected.Scope.TenantId || expected.RetainUntilUtc is not { } due ||
                actorId == Guid.Empty || nowUtc.Offset != TimeSpan.Zero || nowUtc == default)
                throw new D365TrialLifecycleContractException();
            if (nowUtc >= due || DateTimeOffset.UtcNow >= due) return TrialLifecycleOutcome.NotDue;
            var metadata = ReadMetadata(sdk, TrialClaim);
            ct.ThrowIfCancellationRequested();
            if (metadata.Attributes?.Where(f => f.LogicalName == RestoreEvent).ToArray() is not
                [LookupAttributeMetadata { Targets: [D365BillingAuthority.PaidOutboxEntity], IsAuditEnabled.Value: true,
                    RequiredLevel.Value: AttributeRequiredLevel.None }] ||
                !HasActiveKey(metadata, "new_ak_trialclaim_restoreevent", [RestoreEvent]))
                throw new D365TrialLifecycleContractException();
            var requests = ReadTrialGrant(sdk, expected.Scope, actorId, ct);
            var current = ReadRetainedSnapshot(sdk, expected.Scope, actorId, ct, requests);
            if (current != expected) return TrialLifecycleOutcome.Conflict;
            string version = expected.Generation.ToString("D19", CultureInfo.InvariantCulture);
            var (claim, job) = ReadCancellationWork(sdk, expected.TrialId, version, due, restoring: true, ct);
            if (job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != 100000000 ||
                job.Contains("new_leaseexpireson") ||
                ReadPositiveVersion(job.GetAttributeValue<string>("new_fence")) != ReadPositiveVersion(claim.GetAttributeValue<string>("new_fence")) ||
                claim.GetAttributeValue<EntityReference>(RestoreEvent) is not
                    { LogicalName: D365BillingAuthority.PaidOutboxEntity, Id: var eventId } || eventId == Guid.Empty)
                throw new D365TrialLifecycleContractException();
            GuardRestorationPayment(sdk, requests, expected, eventId, due, nowUtc, ct);
            AddGuard(requests, claim, "new_claimstatus")["new_claimstatus"] = new OptionSetValue(100000004);
            AddGuard(requests, job, "new_jobstatus")["new_jobstatus"] = new OptionSetValue(100000003);
            ct.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= due) return TrialLifecycleOutcome.NotDue;
            if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                is not ExecuteTransactionResponse) throw new D365TrialLifecycleContractException();
            ct.ThrowIfCancellationRequested();
            return TrialLifecycleOutcome.Applied;
        }, cancellationToken, requireTrialJobs: true));

    /// <summary>重驗與原取消唯一關聯的已付款事件。先獲取三個原版本，再交帳務端交叉驗證，最後交易檢查版本未動。</summary>
    private static void GuardRestorationPayment(IOrganizationService sdk, OrganizationRequestCollection requests,
        TrialLifecycleSnapshot trial, Guid id, DateTimeOffset due, DateTimeOffset now, CancellationToken ct)
    {
        Entity Load(string table, Guid key, params string[] fields)
        {
            ct.ThrowIfCancellationRequested();
            var columns = new ColumnSet(fields);
            columns.AddColumns("new_tenantid", "statecode", "versionnumber");
            var row = sdk.Retrieve(table, key, columns);
            ct.ThrowIfCancellationRequested();
            if (row.LogicalName != table || row.Id != key || key == Guid.Empty ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !Links(row, "new_tenantid", "account", trial.TrialId)) throw new D365TrialLifecycleContractException();
            return row;
        }
        var paid = Load(D365BillingAuthority.PaidOutboxEntity, id, "new_eventid", "new_billingperiodid",
            "new_paymentattemptid", "new_amount", "new_currency", "new_paidon", "new_deliverystatus");
        var at = ReadUtcInstant(paid, "new_paidon");
        if (at < due.AddDays(-30) || at > now || at > DateTimeOffset.UtcNow ||
            paid.GetAttributeValue<EntityReference>("new_paymentattemptid") is not { LogicalName: "new_paymentattempt", Id: var attemptId } ||
            paid.GetAttributeValue<EntityReference>("new_billingperiodid") is not { LogicalName: "new_billingperiod", Id: var billId } ||
            attemptId == Guid.Empty || billId == Guid.Empty || paid.GetAttributeValue<string>("new_currency") != "TWD" ||
            paid.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value is not (100000000 or 100000001) ||
            !Guid.TryParseExact(paid.GetAttributeValue<string>("new_eventid"), "D", out var eventId))
            throw new D365TrialLifecycleContractException();
        var period = Load("new_billingperiod", billId, "new_periodstatus");
        var attempt = Load("new_paymentattempt", attemptId, "new_outcome", "new_merchantorderno");
        string order = attempt.GetAttributeValue<string>("new_merchantorderno") ?? throw new D365TrialLifecycleContractException();
        var message = new BillingPaidEvent(eventId, trial.TrialId, billId, order, paid.GetAttributeValue<int>("new_amount"), "TWD", at);
        BillingPaidEventPublisher.ValidateMessage(message);
        D365BillingAuthority.VerifyOutboxContents(sdk, paid, message);
        ct.ThrowIfCancellationRequested();
        AddGuard(requests, period, "new_periodstatus");
        AddGuard(requests, attempt, "new_outcome");
        AddGuard(requests, paid, "new_deliverystatus");
    }
}
