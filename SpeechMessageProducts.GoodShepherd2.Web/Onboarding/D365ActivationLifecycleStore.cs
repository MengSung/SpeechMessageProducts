/*
 * 檔案整體說明
 * 目的與定位：用已確認的 G1-3 原付款意圖推進 goodshepherd20 測試教會的生命週期。
 * 主要流程：重讀固定產品的付款意圖、測試教會和 F3 名額；同一 SDK 交易以帳戶列版本更新生命週期，
 * 並以教會與來源事件唯一鍵新建稽核列。試用期限在首次轉換時保存，重送只讀回。
 * 使用邊界與維護：F3 的配發及釋放會在交易更新 account.new_channelslot。本流程使用該帳戶的列版本
 * 防止依已改派名額轉換，不更新名額、測試旗標或付款意圖。已驗付款範圍、帳戶與名額都必須一致。
 * 資源與驗證：付款讀取先釋放自己的租約，之後另借單一租約。發生未知提交不重跑交易，
 * 呼叫端續作時核對原事件。正常取消保留原權杖，次要清理錯誤交既有告警。無快取或背景工作。
 * 合成 SDK 驗證原交易、重播、錯教會及版本競爭。正式產品寫入仍須測試環境通過。
 */
using System.Globalization;
using System.ServiceModel;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>驗證已確認付款及 F3 名額後，以 D365 交易保存開通狀態和來源事件。</summary>
internal sealed class D365ActivationLifecycleStore(IDataverseConnectionManager manager, IActivationIntentStore payments,
    TimeProvider clock, int trialDays) : ITenantLifecycleStore
{
    private const int VersionMismatch = unchecked((int)0x80060882);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);
    private const string EventField = "new_lifecyclestatus";

    /// <summary>只推進已確認原付款、已對應現有配發且為核定測試教會的流程。</summary>
    public async Task<TenantLifecycleResult> CompareAndRecordAsync(TenantLifecycleChange change, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (change.TenantId == Guid.Empty || change.EventId == Guid.Empty ||
            change.ExpectedSlotId is not { } slotId || slotId == Guid.Empty ||
            change.Expected is not (TenantLifecycleStatus.PendingActivation or TenantLifecycleStatus.PendingSlot) ||
            change.Target is not (TenantLifecycleStatus.Trial or TenantLifecycleStatus.Active) ||
            change.Target == TenantLifecycleStatus.Trial && trialDays is < 1 or > 30)
            return TenantLifecycleResult.Rejected;

        var payment = await payments.FindByTenantAsync(change.TenantId, ct).ConfigureAwait(false);
        var method = change.Target == TenantLifecycleStatus.Trial
            ? ActivationPaymentMethod.TrialCardBinding : ActivationPaymentMethod.DirectPayment;
        if (payment is null || payment.Id != change.EventId || payment.TenantId != change.TenantId ||
            payment.Status != ActivationPaymentStatus.Succeeded || payment.Method != method)
            return TenantLifecycleResult.Conflict;

        ct.ThrowIfCancellationRequested();
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            return Apply(lease.Service, change, slotId, ct);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup)
                {
                    ExceptionReporting.Report(cleanup, "GoodShepherd2.ActivationLifecycle.FaultLease", CancellationToken.None);
                }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                ExceptionReporting.Report(cleanup, "GoodShepherd2.ActivationLifecycle.ReleaseLease", CancellationToken.None);
            }
        }
    }

    /// <summary>讀回付款教會的現有名額，只有同一帳戶版本能和稽核事件一起更新。</summary>
    private TenantLifecycleResult Apply(IOrganizationService sdk, TenantLifecycleChange change, Guid slotId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse organization ||
            organization.Detail is not { UniqueName: "goodshepherd20" } detail ||
            detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("Lifecycle update requires the approved test organization.");

        ct.ThrowIfCancellationRequested();
        var account = sdk.Retrieve("account", change.TenantId,
            new ColumnSet("new_product", "statecode", "new_istenant", "new_istesttenant", EventField,
                "new_channelslot", "new_trialenddate", "versionnumber"));
        if (account is not { LogicalName: "account" } || account.Id != change.TenantId ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            !Matches(account, "new_channelslot", "new_channelslot", slotId))
            return TenantLifecycleResult.Conflict;

        ct.ThrowIfCancellationRequested();
        var slot = sdk.Retrieve("new_channelslot", slotId, new ColumnSet("new_tenant", "new_channel", "new_slotstatus"));
        if (slot is not { LogicalName: "new_channelslot" } || slot.Id != slotId ||
            !Matches(slot, "new_tenant", "account", change.TenantId) ||
            slot.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: "new_linechannel" } channel ||
            channel.Id == Guid.Empty || slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != (int)SlotStatus.Allocated)
            return TenantLifecycleResult.Conflict;

        int expected = change.Expected == TenantLifecycleStatus.PendingActivation ? 100000001 : 100000004;
        int target = change.Target == TenantLifecycleStatus.Trial ? 100000002 : 100000003;
        var current = account.GetAttributeValue<OptionSetValue>(EventField)?.Value;
        ct.ThrowIfCancellationRequested();
        if (ReadEvent(sdk, change, expected, target, slotId) is { } sameEvent)
            return sameEvent && current == target &&
                (target != 100000002 || account.GetAttributeValue<DateTime?>("new_trialenddate") is { Kind: not DateTimeKind.Local })
                ? TenantLifecycleResult.AlreadyApplied : TenantLifecycleResult.Conflict;
        if (current != expected || !TryReadVersion(account, out string version))
            return TenantLifecycleResult.Conflict;

        var now = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds()).UtcDateTime;
        var update = new Entity("account", change.TenantId) { RowVersion = version, [EventField] = new OptionSetValue(target) };
        if (target == 100000002) update["new_trialenddate"] = now.AddDays(trialDays);
        var audit = new Entity("new_auditentry", Guid.NewGuid())
        {
            ["new_name"] = "開通生命週期",
            ["new_tenantid"] = new EntityReference("account", change.TenantId),
            ["new_eventid"] = change.EventId.ToString("D"),
            ["new_entity"] = "account",
            ["new_recordid"] = change.TenantId.ToString("D"),
            ["new_field"] = EventField,
            ["new_before"] = expected.ToString(CultureInfo.InvariantCulture),
            ["new_after"] = target.ToString(CultureInfo.InvariantCulture),
            ["new_correlationid"] = slotId.ToString("D"),
            ["new_at"] = now
        };
        ct.ThrowIfCancellationRequested();
        try
        {
            if (sdk.Execute(new ExecuteTransactionRequest
            {
                Requests = new OrganizationRequestCollection
                {
                    new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
                    new CreateRequest { Target = audit }
                },
                ReturnResponses = false
            }) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("The lifecycle transaction returned no confirmation.");
        }
        catch (FaultException<OrganizationServiceFault> exception) when (IsTransactionConflict(exception.Detail))
        {
            return TenantLifecycleResult.Conflict;
        }
        return TenantLifecycleResult.Applied;
    }

    /// <summary>同一教會加事件最多一筆，完整核對已保存的轉換及名額；歧義不進入寫入。</summary>
    private static bool? ReadEvent(IOrganizationService sdk, TenantLifecycleChange change, int expected, int target, Guid slotId)
    {
        var query = new QueryExpression("new_auditentry")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_eventid", "new_entity", "new_recordid", "new_field",
                "new_before", "new_after", "new_correlationid")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, change.TenantId);
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, change.EventId.ToString("D"));
        var rows = sdk.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("The lifecycle event lookup is ambiguous.");
        if (rows.Entities.Count == 0) return null;
        var row = rows.Entities[0];
        return row.LogicalName == "new_auditentry" && row.Id != Guid.Empty &&
            Matches(row, "new_tenantid", "account", change.TenantId) &&
            row.GetAttributeValue<string>("new_eventid") == change.EventId.ToString("D") &&
            row.GetAttributeValue<string>("new_entity") == "account" &&
            row.GetAttributeValue<string>("new_recordid") == change.TenantId.ToString("D") &&
            row.GetAttributeValue<string>("new_field") == EventField &&
            row.GetAttributeValue<string>("new_before") == expected.ToString(CultureInfo.InvariantCulture) &&
            row.GetAttributeValue<string>("new_after") == target.ToString(CultureInfo.InvariantCulture) &&
            row.GetAttributeValue<string>("new_correlationid") == slotId.ToString("D");
    }

    /// <summary>正式查閱實體與主鍵必須一致，禁止用顯示名稱或只有替代鍵的參照判斷範圍。</summary>
    private static bool Matches(Entity row, string field, string entity, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference &&
        reference.LogicalName == entity && reference.Id == id && reference.KeyAttributes.Count == 0;

    /// <summary>只接受正式正數列版本，保留 SDK 以 versionnumber 欄位回傳的相容格式。</summary>
    private static bool TryReadVersion(Entity row, out string version)
    {
        version = row.RowVersion ?? row.GetAttributeValue<long>("versionnumber").ToString(CultureInfo.InvariantCulture);
        return long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0;
    }

    /// <summary>只在帳戶 CAS 或事件唯一鍵位置的正式錯誤認定交易競爭。未知提交維持原例外。</summary>
    private static bool IsTransactionConflict(OrganizationServiceFault? fault) =>
        fault is ExecuteTransactionFault { FaultedRequestIndex: 0, ErrorCode: VersionMismatch } or
            ExecuteTransactionFault { FaultedRequestIndex: 1, ErrorCode: DuplicateKey or DuplicateRecord };
}
