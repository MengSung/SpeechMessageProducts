/*
檔案整體說明
目的與定位：G3-1 供 F4 提醒與停課工作共用的 D365 批次資料層。由原工作權威重驗受眾及原 Channel，
保留派送列和逐事件提醒列，回覆遺失時下一次只查原批次，首次成功建立者才取得送出資格。
主要功能與流程：依教會、本人和原事件或十五分鐘窗口衍生正式鍵，單筆交易同時套用授權條件與所有建立，
結案時使用逐列 RowVersion 更新。最多兩百筆，依提醒主鍵排序保存版本及類型，搭配摘要驗證重建結果。
使用邊界與維護：只借固定測試組織的短期 SDK 租約。同步呼叫排空後由共用 helper 淘汰故障連線並歸還，
本類不留跨次資料。取消、截斷、欄鍵漂移、權威失效或狀態衝突均中止。測試驗原鍵重播、未送結案及清理。
*/
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>由原排程的授權來源提供一次性範圍與原路徑，SDK 只可在本次同步委派內借用。</summary>
internal interface IReminderCommitAuthority
{
    /// <summary>經驗證的原始 Channel 代碼，改派時禁止轉送。</summary>
    string ChannelKey { get; }

    /// <summary>依目前綁定及教會重驗本人，查詢失敗必須中止。</summary>
    void Validate(IOrganizationService service, CalendarScope scope, CancellationToken ct);

    /// <summary>提供可與派送共同提交的原事件版本、受眾與路徑條件，無法證實時拒絕。</summary>
    IReadOnlyList<OrganizationRequest> Prepare(IOrganizationService service, ReminderDeliveryBatch batch, CancellationToken ct);

    /// <summary>依原業務來源及偏好規劃完整候選，超界時標示截斷交 Core 拒絕。</summary>
    ReminderDueSnapshot ReadDue(IOrganizationService service, CalendarScope scope, DateTimeOffset after,
        DateTimeOffset through, int maximum, CancellationToken ct);
}

/// <summary>使用正式鍵持久化提醒與發送意圖，Host 持有所有依賴，交易失敗由上層依原鍵對帳。</summary>
internal sealed class D365ReminderDeliveryStore(IDataverseConnectionManager manager, SchedulingOptions deployment,
    IReminderCommitAuthority authority) : IReminderDeliveryStore
{
    private const string Dispatch = "new_reminderdispatch";
    private const string Detail = "new_eventreminder";
    private const int Pending = 100000000;
    private const int Sent = 100000001;
    private const int Cancelled = 100000003;

    /// <summary>只接受單一時段的有限原始清單，由 Core 再驗候選及時間邊界。</summary>
    public ValueTask<ReminderDueSnapshot> ReadDueAsync(CalendarScope scope, DateTimeOffset afterUtc,
        DateTimeOffset throughUtc, int maximum, CancellationToken ct)
    {
        if (maximum is < 1 or > 200 || throughUtc - afterUtc != TimeSpan.FromMinutes(15) ||
            throughUtc.Offset != TimeSpan.Zero || afterUtc.Offset != TimeSpan.Zero)
            throw Invalid();
        return ValueTask.FromResult(Run(new(scope, throughUtc),
            (sdk, _) => authority.ReadDue(sdk, scope, afterUtc, throughUtc, maximum, ct), ct));
    }

    /// <summary>以原身分查回已保留批次，包含待對帳者，所有查回皆無再次傳輸資格。</summary>
    public ValueTask<ReminderReservation?> FindAsync(ReminderDeliveryKey key, CancellationToken ct) =>
        ValueTask.FromResult(Run(key, (sdk, channel) => Read(sdk, key, channel)?.Reservation, ct));

    /// <summary>先凍結清單。遇既有原鍵只回已封存內容，建立回執不明時拋回並交下次原鍵查回。</summary>
    public ValueTask<ReminderReservation> ReserveAsync(ReminderDeliveryBatch batch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (batch.Occurrences.Count is < 1 or > 200) throw Invalid();
        var copy = batch with { Occurrences = Array.AsReadOnly(batch.Occurrences.ToArray()) };
        return ValueTask.FromResult(Run(copy.Key, (sdk, channel) =>
        {
            var payload = Encode(copy, channel);
            if (Read(sdk, copy.Key, channel) is { } existing) return existing.Reservation;
            var id = copy.Key.GetBatchId();
            var rows = new List<Entity>(copy.Occurrences.Count + 1);
            var parent = NewRow(Dispatch, id, copy.Key);
            parent["new_name"] = id.ToString("D");
            parent["new_dispatchkey"] = id.ToString("D");
            parent["new_throughon"] = Seconds(copy.Key.ThroughUtc);
            parent["new_payload"] = payload;
            parent["new_status"] = new OptionSetValue(Pending);
            rows.Add(parent);
            foreach (var item in copy.Occurrences)
            {
                var detail = NewRow(Detail, item.Id, copy.Key);
                detail["new_name"] = item.Name;
                detail["new_eventid"] = new EntityReference("new_calendarevent", item.EventId);
                detail["new_reminderkey"] = item.ReminderKey;
                detail["new_remindon"] = Seconds(item.DueAtUtc);
                detail["new_reminderstatus"] = new OptionSetValue(Pending);
                rows.Add(detail);
            }
            Commit(sdk, copy, channel, rows.Select(row => new CreateRequest { Target = row }), ct);
            var saved = Read(sdk, copy.Key, channel) ?? throw Invalid();
            if (saved.Reservation.State != ReminderReservationState.Pending ||
                !saved.Reservation.Batch.Occurrences.SequenceEqual(copy.Occurrences)) throw Invalid();
            return saved.Reservation with { Created = true };
        }, ct));
    }

    /// <summary>只接受原批次的明確終態，同態重送直接結束，異態或版本衝突保留既有結果。</summary>
    public ValueTask CompleteAsync(ReminderDeliveryKey key, ReminderReservationState state, CancellationToken ct)
    {
        var status = state switch
        {
            ReminderReservationState.Sent => Sent,
            ReminderReservationState.NotSent => Cancelled,
            _ => throw Invalid()
        };
        Run(key, (sdk, channel) =>
        {
            var saved = Read(sdk, key, channel) ?? throw Invalid();
            if (saved.Reservation.State == state) return true;
            if (saved.Reservation.State != ReminderReservationState.Pending) throw Invalid();
            Commit(sdk, saved.Reservation.Batch, channel, saved.Rows.Select(row =>
            {
                var version = row.GetAttributeValue<long>("versionnumber");
                if (version <= 0) throw Invalid();
                var target = new Entity(row.LogicalName, row.Id) { RowVersion = version.ToString(CultureInfo.InvariantCulture) };
                target[row.LogicalName == Dispatch ? "new_status" : "new_reminderstatus"] = new OptionSetValue(status);
                return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
            }), ct);
            return true;
        }, ct);
        return ValueTask.CompletedTask;
    }

    /// <summary>固定部署與已發布結構逐次驗證，查詢與提交全程在同一租約內，僅回純值。</summary>
    private T Run<T>(ReminderDeliveryKey key, Func<IOrganizationService, string, T> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = key.GetBatchId();
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization ||
            key.Scope.OrganizationId != deployment.OrganizationId ||
            (key.ImmediateEventId is null && key.ThroughUtc.Ticks % TimeSpan.FromMinutes(15).Ticks != 0))
            throw Invalid();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, sdk =>
        {
            if (D365CalendarWriteCapability.FindMissing(sdk, ct).Count != 0) throw Invalid();
            authority.Validate(sdk, key.Scope, ct);
            var channel = authority.ChannelKey;
            if (string.IsNullOrWhiteSpace(channel) || channel.Length > 20) throw Invalid();
            ct.ThrowIfCancellationRequested();
            return action(sdk, channel);
        }, ct);
    }

    /// <summary>借原權威的版本條件和本包資料一起提交。任何失敗交上層保留原意圖。</summary>
    private void Commit(IOrganizationService sdk, ReminderDeliveryBatch batch, string channel,
        IEnumerable<OrganizationRequest> writes, CancellationToken ct)
    {
        var conditions = authority.Prepare(sdk, batch, ct);
        if (conditions is not { Count: > 0 and <= 699 } || channel != authority.ChannelKey) throw Invalid();
        var requests = new OrganizationRequestCollection();
        foreach (var condition in conditions) requests.Add(condition);
        foreach (var write in writes) requests.Add(write);
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests }) is not ExecuteTransactionResponse)
            throw Invalid();
    }

    /// <summary>取得同一批次與明細，保留原版次給結案 CAS。讀到併行中的混合狀態時整批拒絕。</summary>
    private static (ReminderReservation Reservation, Entity[] Rows)? Read(IOrganizationService sdk,
        ReminderDeliveryKey key, string channel)
    {
        var id = key.GetBatchId();
        var query = Query(Dispatch, key, "new_dispatchkey", "new_throughon", "new_payload", "new_status");
        query.Criteria.AddCondition("new_dispatchkey", ConditionOperator.Equal, id.ToString("D"));
        var found = sdk.RetrieveMultiple(query);
        if (found.MoreRecords) throw Invalid();
        if (found.Entities.SingleOrDefault() is not { } parent) return null;
        Verify(parent, Dispatch, key);
        if (parent.Id != id || parent.GetAttributeValue<string>("new_dispatchkey") != id.ToString("D") ||
            parent.GetAttributeValue<DateTime>("new_throughon") != Seconds(key.ThroughUtc)) throw Invalid();
        var status = parent.GetAttributeValue<OptionSetValue>("new_status")?.Value;
        var state = status switch
        {
            Pending => ReminderReservationState.Pending,
            Sent => ReminderReservationState.Sent,
            Cancelled => ReminderReservationState.NotSent,
            _ => throw Invalid()
        };
        var payload = parent.GetAttributeValue<string>("new_payload");
        if (payload is not { Length: > 0 and <= 4000 }) throw Invalid();
        var bytes = Convert.FromBase64String(payload);
        var details = sdk.RetrieveMultiple(Query(Detail, key, "new_name", "new_eventid",
            "new_remindon", "new_reminderkey", "new_reminderstatus"));
        if (details.MoreRecords || details.Entities.Count is < 1 or > 200 ||
            bytes.Length != HeaderSize + EntrySize * details.Entities.Count + SHA256.HashSizeInBytes) throw Invalid();
        var items = new List<ReminderOccurrence>(details.Entities.Count);
        var offset = HeaderSize;
        foreach (var row in details.Entities.OrderBy(row => row.Id))
        {
            Verify(row, Detail, key);
            if (row.GetAttributeValue<EntityReference>("new_eventid") is not { LogicalName: "new_calendarevent" } link ||
                row.GetAttributeValue<OptionSetValue>("new_reminderstatus")?.Value != status) throw Invalid();
            var version = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset));
            var type = (CalendarEventType)(100000000 + bytes[offset + 8]);
            var fraction = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 9));
            if (fraction is < 0 or >= (int)TimeSpan.TicksPerSecond) throw Invalid();
            var time = DateTime.SpecifyKind(row.GetAttributeValue<DateTime>("new_remindon"), DateTimeKind.Utc);
            var item = new ReminderOccurrence(row.Id, key.Scope, link.Id, version, type,
                row.GetAttributeValue<string>("new_name"), new DateTimeOffset(time).AddTicks(fraction));
            if (row.GetAttributeValue<string>("new_reminderkey") != item.ReminderKey) throw Invalid();
            items.Add(item);
            offset += EntrySize;
        }
        var batch = new ReminderDeliveryBatch(key, Array.AsReadOnly(items.OrderBy(i => i.DueAtUtc).ThenBy(i => i.Id).ToArray()));
        if (Encode(batch, channel) != payload) throw Invalid();
        return (new ReminderReservation(batch, state, false), [parent, .. details.Entities]);
    }

    private const int HeaderSize = 1;
    private const int EntrySize = 13;

    /// <summary>版本一每筆存八位元組事件版本、一位元組類型與四位元組次秒。明細依主鍵配對，
    /// 尾端摘要涵蓋原通道、精確時間及完整明細。最大 3512 個 Base64 字元，符合 Memo(4000)。</summary>
    internal static string Encode(ReminderDeliveryBatch batch, string channel)
    {
        var key = batch.Key;
        _ = key.GetBatchId();
        if (batch.Occurrences.Count is < 1 or > 200 || (key.ImmediateEventId.HasValue && batch.Occurrences.Count != 1))
            throw Invalid();
        var bytes = new byte[HeaderSize + EntrySize * batch.Occurrences.Count + SHA256.HashSizeInBytes];
        bytes[0] = 1;
        var offset = HeaderSize;
        var seen = new HashSet<Guid>();
        var sorted = batch.Occurrences.OrderBy(i => i.Id).ToArray();
        foreach (var item in sorted)
        {
            if (!seen.Add(item.Id) || item.Scope != key.Scope || item.EventId == Guid.Empty || item.EventRowVersion <= 0 ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 100 || !Enum.IsDefined(item.Type) ||
                item.DueAtUtc.Offset != TimeSpan.Zero || item.Id != DeterministicGuid.Create("Gs2.Calendar.Reminder.v1",
                    key.Scope.OrganizationId, key.Scope.ChurchId, key.Scope.ContactId, item.EventId, item.DueAtUtc.UtcDateTime) ||
                (key.ImmediateEventId is { } immediate
                    ? !item.IsMandatory || item.EventId != immediate || item.DueAtUtc != key.ThroughUtc
                    : item.IsMandatory || item.DueAtUtc <= key.ThroughUtc.AddMinutes(-15) || item.DueAtUtc > key.ThroughUtc))
                throw Invalid();
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(offset), item.EventRowVersion);
            bytes[offset + 8] = checked((byte)((int)item.Type - 100000000));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 9), (int)(item.DueAtUtc.Ticks % TimeSpan.TicksPerSecond));
            offset += EntrySize;
        }
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { channel, key, sorted }), bytes.AsSpan(offset));
        return Convert.ToBase64String(bytes);
    }

    /// <summary>原批次鍵同時關聯各提醒列，讀回時仍須核對本人及教會。</summary>
    private static Entity NewRow(string table, Guid id, ReminderDeliveryKey key) => new(table, id)
    {
        ["new_tenantid"] = new EntityReference("account", key.Scope.ChurchId),
        ["new_contactid"] = new EntityReference("contact", key.Scope.ContactId),
        ["new_sendrecordkey"] = key.GetBatchId().ToString("D")
    };

    /// <summary>單次只讀本人的固定批次，加一筆偵測截斷或衝突。</summary>
    private static QueryExpression Query(string table, ReminderDeliveryKey key, params string[] columns)
    {
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet(["new_tenantid", "new_contactid", "new_sendrecordkey", "versionnumber", .. columns]),
            TopCount = table == Dispatch ? 2 : 201
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, key.Scope.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, key.Scope.ContactId);
        query.Criteria.AddCondition("new_sendrecordkey", ConditionOperator.Equal, key.GetBatchId().ToString("D"));
        return query;
    }

    /// <summary>核對實際 SDK 回傳的類型與原範圍，禁止只靠查詢過濾發布。</summary>
    private static void Verify(Entity row, string table, ReminderDeliveryKey key)
    {
        if (row.LogicalName != table || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } church ||
            church.Id != key.Scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact" } contact ||
            contact.Id != key.Scope.ContactId || row.GetAttributeValue<string>("new_sendrecordkey") != key.GetBatchId().ToString("D"))
            throw Invalid();
    }

    /// <summary>配合 D365 時間欄的整秒精度，精確次秒另存於版本化批次。</summary>
    private static DateTime Seconds(DateTimeOffset value) => value.UtcDateTime.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));

    /// <summary>錯誤訊息只描述失敗邊界，避免輸出受眾、事件名稱或派送內容。</summary>
    private static InvalidOperationException Invalid() => new("行事曆提醒原批次、授權或版本不符。");
}
