/*
 * 檔案整體說明
 * 目的與定位：G3-4 每日帳本事件內的封鎖日及行事曆投遞進度。供內部派送端以已驗原事件識別操作。
 * 主要流程：沿用差勤正式組織及教會守門，依原主鍵讀取一列，以同列版本只更新單一路徑四個進度欄。
 * 使用邊界與維護：沒有派送或對帳權。僅接受內部消費端驗明的對帳結果，未知與逾時不自動重送。
 * SDK 租約由 WithTenant 當次借用並釋放，不保存本文或工作階段。取消、傳輸不明或 CAS 競爭直接交回
 * 呼叫者重新核對，不在故障連線重試。離線以雙路同版本、舊租約與錯教會驗證局部更新契約。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>封鎖日及行事曆只共用原列版本。每一路有自己的事件主鍵、租期、對帳結果及下次可重試時間。</summary>
internal sealed partial class D365LeaveAuthority
{
    /// <summary>識別已驗證的原案及投遞事件。欄名只取兩種固定前綴，不能由外部輸入指定。</summary>
    internal readonly record struct ProjectionKey(Guid Tenant, Guid Request, Guid Row, Guid Event, bool Calendar)
    {
        /// <summary>只允許對當次選定的子事件做局部更新，主事件欄永不納入。</summary>
        internal string Prefix => Calendar ? "new_calendar" : "new_blocked";
    }

    /// <summary>前三種終結回覆必須仍在租期內。Confirmed 開頭的動作只供已按原事件查證的對帳端使用。</summary>
    internal enum ProjectionStep { Claim, Delivered, PermanentFailure, Unknown, ConfirmedDelivered, ConfirmedAbsent }

    /// <summary>只在 SDK 確認占用後交付新租約。版本衝突時不得沿用舊本文或把未知結果視為可重送。</summary>
    internal Guid? AdvanceProjection(ProjectionKey key, ProjectionStep step, Guid? lease, CancellationToken ct) =>
        WithTenant<Guid?>(key.Tenant, (service, _) =>
        {
            var prefix = key.Prefix;
            var columns = new ColumnSet("new_tenantid", "new_leaverequestid", "new_target", "new_eventkind",
                "versionnumber", "new_operationid", prefix + "eventid", prefix + "deliverystate", prefix + "leaseid",
                prefix + "leaseuntil", prefix + "retryon");
            ct.ThrowIfCancellationRequested();
            var row = service.Retrieve(D365LeaveSchema.LeaveOutbox, key.Row, columns);
            ct.ThrowIfCancellationRequested();
            var now = DateTimeOffset.FromUnixTimeSeconds(timeProvider.GetUtcNow().ToUnixTimeSeconds()).UtcDateTime;
            var update = ProjectionUpdate(row, key, step, lease, now);
            if (service.Execute(update) is not UpdateResponse) throw ContractGap();
            return step == ProjectionStep.Claim
                ? Guid.ParseExact((string)update.Target[prefix + "leaseid"], "D") : null;
        }, ct);

    /// <summary>依原列狀態建立局部條件更新。未知保留租約識別供對帳，確認未送達才回到延後待處理。</summary>
    internal static UpdateRequest ProjectionUpdate(Entity row, ProjectionKey key, ProjectionStep step, Guid? lease, DateTime now)
    {
        var prefix = key.Prefix;
        if (now.Kind != DateTimeKind.Utc || key.Tenant == Guid.Empty || key.Request == Guid.Empty ||
            key.Event == Guid.Empty || key.Row == Guid.Empty || row.Id != key.Row ||
            row.LogicalName != D365LeaveSchema.LeaveOutbox ||
            !Guid.TryParseExact(row.GetAttributeValue<string>("new_operationid"), "D", out var parent) ||
            parent == Guid.Empty || key.Row != DeterministicGuid.Create("gs2.leave.outbox", key.Tenant, parent, 100000001, 100000001) ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != key.Tenant ||
            row.GetAttributeValue<EntityReference>("new_leaverequestid") is not { LogicalName: "new_leaverequest" } request ||
            request.Id != key.Request || row.GetAttributeValue<OptionSetValue>("new_target")?.Value != 100000001 ||
            row.GetAttributeValue<OptionSetValue>("new_eventkind")?.Value != 100000001 ||
            row.GetAttributeValue<string>(prefix + "eventid") != key.Event.ToString("D"))
            throw ContractGap();

        var state = row.GetAttributeValue<string>(prefix + "deliverystate");
        var owner = row.GetAttributeValue<string>(prefix + "leaseid");
        var until = row.GetAttributeValue<DateTime?>(prefix + "leaseuntil");
        var retry = row.GetAttributeValue<DateTime?>(prefix + "retryon");
        string? nextOwner = null;
        DateTime? nextUntil = null;
        DateTime? nextRetry = null;
        string next;
        if (step == ProjectionStep.Claim)
        {
            if (state != "Pending" || owner != null || until != null || lease != null || retry > now)
                throw ContractGap();
            next = "Claimed";
            nextOwner = Guid.NewGuid().ToString("D");
            nextUntil = now.AddMinutes(1);
        }
        else
        {
            if (lease is not Guid id || id == Guid.Empty || owner != id.ToString("D") || retry != null)
                throw ContractGap();
            if (step is ProjectionStep.ConfirmedAbsent or ProjectionStep.ConfirmedDelivered)
            {
                if (!(state == "Unknown" && until == null || state == "Claimed" && until <= now))
                    throw ContractGap();
                next = step == ProjectionStep.ConfirmedAbsent ? "Pending" : "Delivered";
                if (next == "Pending") nextRetry = now.AddMinutes(1);
            }
            else
            {
                if (state != "Claimed" || until == null || until <= now) throw ContractGap();
                next = step switch
                {
                    ProjectionStep.Delivered => "Delivered",
                    ProjectionStep.PermanentFailure => "PermanentFailure",
                    ProjectionStep.Unknown => "Unknown",
                    _ => throw ContractGap()
                };
                if (step == ProjectionStep.Unknown) nextOwner = owner;
            }
        }

        return Cas(row, new Entity(row.LogicalName, row.Id)
        {
            [prefix + "deliverystate"] = next, [prefix + "leaseid"] = nextOwner,
            [prefix + "leaseuntil"] = nextUntil, [prefix + "retryon"] = nextRetry
        });
    }
}
