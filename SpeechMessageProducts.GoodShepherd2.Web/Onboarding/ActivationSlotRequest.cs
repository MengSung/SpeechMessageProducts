/*
 * 檔案整體說明
 * 目的與定位：將 G1-3 已確認付款的名額申請交給 F3 同步交易，並以既有替代鍵讀回同一申請。
 * 主要流程：驗證本產品的啟用中測試教會，以教會、配發操作及原付款事件查詢既有申請。不存在時只提交 F3 核定的三個欄位，由外掛決定結果、名額和 Channel。啟用後送宮格前可另用單次租約重查名額目前的教會及 Channel。
 * 首次管理員邀請另於同一租約驗組織、名額及該產品池 Channel 的公開數字鍵，只交付純值，不讀取 Channel 憑證。
 * 信任與隔離：教會與付款事件由伺服器的已驗付款流程提供，本轉接器不接受瀏覽器參數作授權。讀回須吻合完整鍵，正式識別、參照或結果不完整時停止。
 * 資源與驗證：每次查詢至提交與讀回共用一個短期租約。兩種已知 SDK 重複回覆只依完整替代鍵讀回勝者，非預期故障嘗試淘汰並歸還，不在操作中重送 Create。次要清理故障交既有主機診斷，保留原始錯誤；單獨歸還失敗不交付結果。無背景工作或快取。合成 SDK 測試覆蓋重播、跨教會拒絕及清理故障，實機另驗證 F3 外掛配發與已發布替代鍵。
 */
using System.ServiceModel;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.Channels;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>F3 的權威名額結果。池滿時沒有配發參照，待有名額才進入後續流程。</summary>
/// <param name="RequestId">已存在的正式名額申請主鍵。</param>
/// <param name="SlotId">已配發的正式名額，池滿時為 null。</param>
/// <param name="ChannelId">已配發名額對應的正式 Channel 資料列，池滿時為 null。</param>
internal sealed record ActivationSlotResult(Guid RequestId, Guid? SlotId, Guid? ChannelId);

/// <summary>只依本 Host 固定組織與產品工作，由資料庫唯一鍵保證同一付款事件不新增第二張名額單。</summary>
internal sealed class ActivationSlotRequest(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics)
{
    private const string EntityName = "new_slotrequest";
    /// <summary>F3 原名額申請的配發操作碼，手動續配沿用相同的正式作業。</summary>
    internal const int Allocate = 100000000;
    private const int Allocated = 100000000;
    private const int Waiting = 100000001;
    private const int ProductPoolChannel = 100000001;
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);

    /// <summary>依權威付款事件申請名額。發生唯一鍵競爭時以教會、操作及原付款事件讀回已提交的原單，查無勝者保留原始錯誤。</summary>
    internal ActivationSlotResult Request(Guid tenantId, Guid paymentEventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || paymentEventId == Guid.Empty)
            throw new ArgumentException("A verified tenant and payment event are required.");

        string correlation = paymentEventId.ToString("D");
        return WithLease(service =>
        {
            Entity account = service.Retrieve("account", tenantId,
                new ColumnSet("statecode", "new_product", "new_istenant", "new_istesttenant"));
            ct.ThrowIfCancellationRequested();
            if (account is null || account.LogicalName != "account" || account.Id != tenantId ||
                account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001)
                throw new InvalidOperationException("Activation slot scope is invalid.");

            var existing = ReadResult(service, tenantId, correlation);
            ct.ThrowIfCancellationRequested();
            if (existing is not null) return existing;

            var candidate = new Entity(EntityName, Guid.NewGuid())
            {
                ["new_tenant"] = new EntityReference("account", tenantId),
                ["new_operation"] = new OptionSetValue(Allocate),
                ["new_correlationid"] = correlation
            };
            try
            {
                if (service.Create(candidate) != candidate.Id)
                    throw new InvalidOperationException("Activation slot create returned a different identity.");
            }
            catch (FaultException<OrganizationServiceFault> exception)
                when (exception.Detail?.ErrorCode is DuplicateKey or DuplicateRecord)
            {
                var winner = ReadResult(service, tenantId, correlation);
                if (winner is null) throw;
                return winner;
            }

            // Create 已確認，依原鍵讀回同一張單，即使呼叫方此刻取消也不能把已寫入的事實隱藏。
            var created = ReadResult(service, tenantId, correlation);
            if (created is null || created.RequestId != candidate.Id)
                throw new InvalidOperationException("Activation slot create could not be confirmed.");
            return created;
        }, ct);
    }

    /// <summary>依權威名額主鍵重查實際配發，拒絕已釋放或轉給其他教會、Channel 的歷史結果。</summary>
    internal Guid RequireCurrentChannel(Guid tenantId, ActivationSlotResult allocation, CancellationToken ct)
    {
        var (slotId, channelId) = RequireAllocationIds(tenantId, allocation, ct);
        return WithLease(service =>
        {
            VerifyCurrentSlot(service, tenantId, slotId, channelId, ct);
            return channelId;
        }, ct);
    }

    /// <summary>
    /// 首次邀請須在發碼與推播前各自重驗：組織、名額及產品池 Channel 有效，數字鍵來自正式 Channel 列。
    /// 查詢只取公開鍵和狀態，併發異動或讀回不符時停止。租約歸還後才交付數字鍵，無跨操作快取。
    /// </summary>
    internal string RequireCurrentMessagingKey(Guid organizationId, Guid tenantId, ActivationSlotResult allocation, CancellationToken ct)
    {
        var (slotId, channelId) = RequireAllocationIds(tenantId, allocation, ct);
        if (organizationId == Guid.Empty)
            throw new ArgumentException("A fixed allocation organization is required.", nameof(organizationId));
        return WithLease(service =>
        {
            var identity = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
            ct.ThrowIfCancellationRequested();
            if (identity?.OrganizationId != organizationId)
                throw new InvalidOperationException("The initial invitation allocation organization is invalid.");
            VerifyCurrentSlot(service, tenantId, slotId, channelId, ct);
            var row = service.Retrieve("new_linechannel", channelId,
                new ColumnSet("new_channelid", "new_product", "new_channeltype", "new_channelstatus", "statecode"));
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: "new_linechannel" } || row.Id != channelId ||
                row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                row.GetAttributeValue<OptionSetValue>("new_channeltype")?.Value != ProductPoolChannel ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                row.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value is not
                    ((int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full) ||
                row.GetAttributeValue<string>("new_channelid") is not { } key || !WebhookOptions.IsValidChannelId(key))
                throw new InvalidOperationException("The initial invitation Messaging Channel is not current.");
            return key;
        }, ct);
    }

    /// <summary>只有已配發且具備正式名額和 Channel 主鍵的結果才能借用 SDK 重驗。</summary>
    private static (Guid Slot, Guid Channel) RequireAllocationIds(Guid tenantId, ActivationSlotResult allocation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || allocation.SlotId is not { } slotId || slotId == Guid.Empty ||
            allocation.ChannelId is not { } channelId || channelId == Guid.Empty)
            throw new InvalidOperationException("The activation allocation is incomplete.");
        return (slotId, channelId);
    }

    /// <summary>只在本次租約讀取正式名額，認列目前的反向教會與 Channel Lookup。</summary>
    private static void VerifyCurrentSlot(IOrganizationService service, Guid tenantId, Guid slotId, Guid channelId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("new_channelslot", slotId, new ColumnSet("new_tenant", "new_channel", "new_slotstatus"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: "new_channelslot" } || row.Id != slotId ||
            row.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != (int)SlotStatus.Allocated ||
            ReadReference(row, "new_tenant", "account") != tenantId ||
            ReadReference(row, "new_channel", "new_linechannel") != channelId)
            throw new InvalidOperationException("The activation allocation is no longer current.");
    }

    /// <summary>等到同步 SDK 作業結束後歸還租約。保留未知提交或查詢失敗的原始例外，正常取消不淘汰連線。</summary>
    private T WithLease<T>(Func<IOrganizationService, T> operation, CancellationToken ct)
    {
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            return operation(lease.Service);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.ActivationSlot.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.ActivationSlot.Release");
            }
        }
    }

    /// <summary>以 F3 三欄替代鍵讀回唯一資料，只接受權威外掛的配發或池滿結果。</summary>
    private static ActivationSlotResult? ReadResult(IOrganizationService service, Guid tenantId, string correlation)
    {
        var query = new QueryExpression(EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenant", "new_operation", "new_correlationid", "new_result", "new_slot", "new_channel")
        };
        query.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_operation", ConditionOperator.Equal, Allocate);
        query.Criteria.AddCondition("new_correlationid", ConditionOperator.Equal, correlation);
        EntityCollection rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("Activation slot request is ambiguous.");
        if (rows.Entities.Count == 0) return null;

        Entity row = rows.Entities[0];
        if (row.Id == Guid.Empty || row.LogicalName != EntityName ||
            ReadReference(row, "new_tenant", "account") != tenantId ||
            row.GetAttributeValue<OptionSetValue>("new_operation")?.Value != Allocate ||
            row.GetAttributeValue<string>("new_correlationid") != correlation)
            throw new InvalidOperationException("Activation slot request identity is invalid.");

        Guid? slot = ReadReference(row, "new_slot", "new_channelslot");
        Guid? channel = ReadReference(row, "new_channel", "new_linechannel");
        return row.GetAttributeValue<OptionSetValue>("new_result")?.Value switch
        {
            Allocated when slot.HasValue && channel.HasValue => new ActivationSlotResult(row.Id, slot, channel),
            Waiting when !slot.HasValue && !channel.HasValue => new ActivationSlotResult(row.Id, null, null),
            _ => throw new InvalidOperationException("Activation slot request result is invalid.")
        };
    }

    /// <summary>僅接受正式主鍵參照。錯型別、空識別或替代鍵參照不得當作查無配發。</summary>
    private static Guid? ReadReference(Entity row, string field, string logicalName)
    {
        if (!row.Attributes.TryGetValue(field, out object? value) || value is null) return null;
        if (value is not EntityReference reference || reference.LogicalName != logicalName ||
            reference.Id == Guid.Empty || reference.KeyAttributes.Count != 0)
            throw new InvalidOperationException("Activation slot request has an invalid reference.");
        return reference.Id;
    }
}
