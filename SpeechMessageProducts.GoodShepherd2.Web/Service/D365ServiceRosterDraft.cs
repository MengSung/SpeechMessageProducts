/*
檔案整體說明
目的與定位：G3-3 自有排班資料端，讓已由伺服器選定的教會、職分及三位會友在草稿內建模首輪與遞補。
主要功能與流程：驗證六表 Published 契約、在職角色及會友歸屬，以固定主鍵及 Active 唯一鍵建立隊伍、隊員、
排班、名額、三位候選與首位未完成紀錄。重送只讀原案，名額和受影響的候選以各自版本在同一交易更新。
信任邊界：僅限內部草稿，呼叫端掌握伺服器配發的主鍵、原始名單與演算時鐘，禁止直接繫結 HTTP 輸入。
草稿不發布、不建立通知，不作原 Channel 或邀請事件的收據。正式邀請仍須通過原權威入口。
資源生命週期：固定組織的 Host manager 借出單次同步租約，由共用 helper 在異常時標記故障並於返回前歸還。
取消只在 SDK 邊界生效，逾時由連線管理器控制，未知結果僅可在新租約依原鍵查證。資料列由資料庫持有，
不排程清理，實機合成案例由測試擁有者按原主鍵清除。離線案例檢查覆寫拒絕、交易內容與到期邊界。
*/
#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>單一草稿不可變的原始範圍與三順位，由伺服器配發全部主鍵，重送時必須沿用。</summary>
internal sealed record ServiceRosterDraft(Guid ChurchId, Guid RoleId, Guid ContactId, DateOnly ServiceDate,
    string Code, Guid TeamId, Guid MemberId, Guid ScheduleId, Guid SlotId, Guid CandidateId, Guid HistoryId,
    Guid SecondContactId, Guid SecondCandidateId, Guid ThirdContactId, Guid ThirdCandidateId)
{
    /// <summary>固定名單顯式限制至三位，防止越界順位意外回退至第一人。</summary>
    internal Guid Contact(int rank) => rank switch
    {
        1 => ContactId, 2 => SecondContactId, 3 => ThirdContactId, _ => throw new ArgumentOutOfRangeException(nameof(rank))
    };

    /// <summary>各順位皆有獨立的候選資料庫識別，與會友識別分開。</summary>
    internal Guid Candidate(int rank) => rank switch
    {
        1 => CandidateId, 2 => SecondCandidateId, 3 => ThirdCandidateId, _ => throw new ArgumentOutOfRangeException(nameof(rank))
    };

    /// <summary>避免例外診斷自動附上教會或會友識別。</summary>
    public override string ToString() => nameof(ServiceRosterDraft);
}

/// <summary>由原列讀回的操作區域快照，版本為 SDK 原生值，僅供同案的下一次條件交易使用。</summary>
internal sealed record ServiceRosterReceipt(ServiceRosterDraft Draft, long SlotVersion, long CandidateVersion,
    long NextVersion, int Rank, DateTimeOffset InvitedAtUtc, Guid? AcceptedContactId, bool Gap)
{
    /// <summary>診斷輸出限固定型別，避免將接受者身分寫入一般記錄。</summary>
    public override string ToString() => nameof(ServiceRosterReceipt);
}

/// <summary>內部排班草稿的讀寫邊界，實作保留在與正式邀請相同的固定組織 adapter。</summary>
internal sealed partial class D365ServiceSlotStore
{
    private const string Slot = "new_serviceslot";
    private const string Candidate = "new_slotcandidate";
    private const int Initial = 100000000;
    private const int Pending = 100000001;
    private const int Accepted = 100000002;
    private const int Declined = 100000003;
    private const int Skipped = 100000004;
    private const int Promoting = 100000003;
    private const int Unfilled = 100000004;
    private const int RoleEnabled = 100000001;

    /// <summary>使用相同八個主鍵重送。只有八筆全缺時可建立，部分存在或內容不符時拒絕補寫。</summary>
    internal ServiceRosterReceipt EnsureDraft(ServiceRosterDraft draft, CancellationToken ct)
    {
        var rows = BuildDraftRows(draft, DateTime.UtcNow);
        var sent = false;
        try
        {
            return RunDraft(draft, service =>
            {
                var existing = ReadRows(service, draft, rows, ct);
                if (existing is not null) return existing;
                var transaction = new ExecuteTransactionRequest { Requests = new(), ReturnResponses = false };
                foreach (var row in rows)
                    transaction.Requests.Add(new CreateRequest { Target = row });
                ct.ThrowIfCancellationRequested();
                sent = true;
                service.Execute(transaction);
                return ReadRows(service, draft, rows, ct) ?? throw Conflict();
            }, ct);
        }
        catch (Exception) when (sent && !ct.IsCancellationRequested)
        {
            // 重複鍵或回應遺失都只重讀同一份完整原案，不能再送第二筆建立。
            var receipt = ReadDraft(draft, ct);
            if (receipt is null) throw;
            return receipt;
        }
    }

    /// <summary>唯讀核對整個草稿，零筆回空，部分資料或任一關聯不符直接停止。</summary>
    internal ServiceRosterReceipt? ReadDraft(ServiceRosterDraft draft, CancellationToken ct)
    {
        var rows = BuildDraftRows(draft, DateTime.UtcNow);
        return RunDraft(draft, service => ReadRows(service, draft, rows, ct), ct);
    }

    /// <summary>每次先重驗教會及名單歸屬，僅原版本的草稿可競爭。未知結果須交原呼叫者對帳，禁止重送。</summary>
    internal bool TryTransition(ServiceRosterDraft draft, ServiceRosterReceipt expected, ServiceInvitationAction action,
        DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = BuildDraftRows(draft, now.UtcDateTime);
        var transaction = BuildTransition(draft, expected, action, now);
        if (transaction is null) return false;
        try
        {
            return RunDraft(draft, service =>
            {
                if (ReadRows(service, draft, rows, ct, expected.SlotVersion) != expected) return false;
                ct.ThrowIfCancellationRequested();
                return service.Execute(transaction) is ExecuteTransactionResponse ? true : throw Conflict();
            }, ct);
        }
        catch (System.ServiceModel.FaultException<OrganizationServiceFault> fault)
            when (fault.Detail.ErrorCode == -2147088254 || fault.Detail.InnerFault?.ErrorCode == -2147088254)
        {
            // 伺服器已明確拒絕舊版本，另一個持有相同草稿的操作已先提交。
            return false;
        }
    }

    /// <summary>借用固定組織租約。僅在資料端驗過全部表與父列後才執行操作，沒有跨請求快取。</summary>
    private T RunDraft<T>(ServiceRosterDraft draft, Func<IOrganizationService, T> operation, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager ?? throw Conflict(), GoodsShepherd20Organization, service =>
        {
            var metadata = ReadPublished(service, ct, "new_serviceteam", "new_serviceteammember", "new_serviceschedule",
                Slot, Candidate, "new_servicehistory");
            var blockers = D365ServiceTransactionCapability.DraftBlockers(metadata);
            if (blockers.Count != 0) throw new D365ServiceSlotStoreUnavailableException(nameof(RunDraft), blockers);
            RequireParent("new_servicerole", draft.RoleId, "new_tenantid");
            for (var rank = 1; rank <= 3; rank++)
                RequireParent("contact", draft.Contact(rank), "parentcustomerid");
            ct.ThrowIfCancellationRequested();
            return operation(service);

            void RequireParent(string table, Guid id, string tenant)
            {
                ct.ThrowIfCancellationRequested();
                var parent = service.Retrieve(table, id, table == "contact"
                    ? new ColumnSet(tenant, "statecode") : new ColumnSet(tenant, "statecode", "new_isactive"));
                if (parent.Id != id || parent.LogicalName != table ||
                    parent.GetAttributeValue<EntityReference>(tenant) is not { LogicalName: "account" } account ||
                    account.Id != draft.ChurchId || Choice(parent, "statecode") != 0 ||
                    (table == "new_servicerole" && Choice(parent, "new_isactive") != RoleEnabled))
                    throw Conflict();
            }
        }, ct);

    /// <summary>固定建立順序先父後子，明確記錄草稿和首位未完成狀態，未邀請順位不寫時間。</summary>
    internal static Entity[] BuildDraftRows(ServiceRosterDraft draft, DateTime startUtc)
    {
        ArgumentNullException.ThrowIfNull(draft);
        Guid[] ids = [draft.ChurchId, draft.RoleId, draft.ContactId, draft.SecondContactId, draft.ThirdContactId,
            draft.TeamId, draft.MemberId, draft.ScheduleId, draft.SlotId, draft.CandidateId,
            draft.SecondCandidateId, draft.ThirdCandidateId, draft.HistoryId];
        if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length || draft.ServiceDate == default ||
            string.IsNullOrWhiteSpace(draft.Code) || draft.Code.Length > 50 || draft.Code.Trim() != draft.Code ||
            draft.Code.Any(char.IsControl) || startUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("排班草稿範圍、日期或識別不完整。", nameof(draft));

        Entity Row(string table, Guid id) => new(table, id)
        {
            ["new_name"] = draft.Code,
            ["new_tenantid"] = new EntityReference("account", draft.ChurchId)
        };
        var team = Row("new_serviceteam", draft.TeamId);
        team["new_code"] = draft.Code;
        var member = Row("new_serviceteammember", draft.MemberId);
        member["new_serviceteamid"] = team.ToEntityReference();
        member["new_contactid"] = new EntityReference("contact", draft.ContactId);
        var schedule = Row("new_serviceschedule", draft.ScheduleId);
        schedule["new_session"] = draft.Code;
        schedule["new_servicedate"] = draft.ServiceDate.ToDateTime(TimeOnly.MinValue);
        schedule["new_schedulestatus"] = new OptionSetValue(Initial);
        var slot = Row(Slot, draft.SlotId);
        slot["new_servicescheduleid"] = schedule.ToEntityReference();
        slot["new_serviceroleid"] = new EntityReference("new_servicerole", draft.RoleId);
        slot["new_seq"] = 1;
        slot["new_currentrank"] = 1;
        slot["new_slotstatus"] = new OptionSetValue(Pending);
        var history = Row("new_servicehistory", draft.HistoryId);
        history["new_servicedate"] = schedule["new_servicedate"];
        history["new_contactid"] = member["new_contactid"];
        history["new_serviceroleid"] = slot["new_serviceroleid"];
        history["new_completed"] = new OptionSetValue(Initial);
        var candidates = new Entity[3];
        for (var rank = 1; rank <= 3; rank++)
        {
            var candidate = Row(Candidate, draft.Candidate(rank));
            candidate["new_serviceslotid"] = slot.ToEntityReference();
            candidate["new_contactid"] = new EntityReference("contact", draft.Contact(rank));
            candidate["new_rank"] = rank;
            candidate["new_reply"] = new OptionSetValue(rank == 1 ? Pending : Initial);
            if (rank == 1) candidate["new_invitedon"] = startUtc;
            candidates[rank - 1] = candidate;
        }
        return [team, member, schedule, slot, .. candidates, history];
    }

    /// <summary>先核對模型的固定欄位及每一個關聯，再解讀會隨遞補改變的狀態和版本。</summary>
    private static ServiceRosterReceipt? ReadRows(IOrganizationService service, ServiceRosterDraft draft,
        Entity[] rows, CancellationToken ct, long? expectedSlotVersion = null)
    {
        var found = 0;
        var actual = new Entity[rows.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var expected = rows[index];
            var table = expected.LogicalName;
            var columns = new ColumnSet(expected.Attributes.Keys.ToArray());
            columns.AddColumns("versionnumber", "statecode");
            if (table == Slot) columns.AddColumns("new_confirmedcontactid", "new_confirmedon");
            if (table == Candidate)
            {
                if (!expected.Contains("new_invitedon")) columns.AddColumn("new_invitedon");
                columns.AddColumn("new_repliedon");
            }
            var query = new QueryExpression(table) { TopCount = 2, ColumnSet = columns };
            query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, expected.Id);
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, draft.ChurchId);
            var result = service.RetrieveMultiple(query);
            if (result.MoreRecords || result.Entities.Count > 1) throw Conflict();
            if (result.Entities.Count == 0) continue;
            var row = result.Entities[0];
            if (row.Id != expected.Id || row.LogicalName != table || Choice(row, "statecode") != 0)
                throw Conflict();
            foreach (var pair in expected.Attributes)
            {
                if (pair.Key is "new_invitedon" or "new_reply" or "new_slotstatus" or "new_currentrank") continue;
                var value = row.GetAttributeValue<object>(pair.Key);
                var matches = pair.Value switch
                {
                    EntityReference reference => value is EntityReference lookup &&
                        lookup.LogicalName == reference.LogicalName && lookup.Id == reference.Id,
                    OptionSetValue choice => value is OptionSetValue option && option.Value == choice.Value,
                    _ => Equals(pair.Value, value)
                };
                if (!matches) throw Conflict();
            }
            actual[index] = row;
            found++;
        }
        if (found == 0) return null;
        if (found != rows.Length) throw Conflict();
        var slot = actual[3];
        // 跨查詢若有其他提交，舊名額搭配新候選不可發布。競爭者回報版本不符，其餘讀取拒絕混合世代。
        ct.ThrowIfCancellationRequested();
        var fence = service.Retrieve(Slot, draft.SlotId, new ColumnSet("versionnumber", "new_tenantid"));
        if (fence.Id != draft.SlotId || fence.LogicalName != Slot ||
            fence.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != draft.ChurchId)
            throw Conflict();
        var latest = VersionOf(fence);
        if (expectedSlotVersion.HasValue && latest != expectedSlotVersion.Value) return null;
        if (latest != VersionOf(slot)) throw Conflict();
        var status = Choice(slot, "new_slotstatus");
        var rank = slot.GetAttributeValue<int>("new_currentrank");
        var accepted = slot.GetAttributeValue<EntityReference>("new_confirmedcontactid");
        if (rank is < 1 or > 3 || status is not (Pending or Accepted or Promoting or Unfilled) ||
            (status == Unfilled && rank != 3) || (status == Pending && rank != 1) || (status == Promoting && rank == 1) ||
            (status == Accepted ? accepted?.LogicalName != "contact" || accepted.Id != draft.Contact(rank)
                : accepted is not null) || slot.Contains("new_confirmedon") != (status == Accepted))
            throw Conflict();
        for (var i = 1; i <= 3; i++)
        {
            var row = actual[3 + i];
            var reply = Choice(row, "new_reply");
            if (i < rank || (i == rank && status == Unfilled))
            {
                if (reply is not (Declined or Skipped)) throw Conflict();
            }
            else if (reply != (i > rank ? Initial : status == Accepted ? Accepted : Pending))
                throw Conflict();
            if (row.Contains("new_invitedon") != (i <= rank) ||
                row.Contains("new_repliedon") != (reply is Accepted or Declined))
                throw Conflict();
        }
        var current = actual[3 + rank];
        var invited = current.GetAttributeValue<DateTime>("new_invitedon");
        if (invited == default) throw Conflict();
        return new ServiceRosterReceipt(draft, VersionOf(slot), VersionOf(current),
            rank < 3 ? VersionOf(actual[4 + rank]) : 0, rank,
            new DateTimeOffset(DateTime.SpecifyKind(invited, DateTimeKind.Utc)), accepted?.Id, status == Unfilled);
    }

    /// <summary>唯一在役順位於期限前可回覆，到期起只能遞補。鎖定名額及原順位、次順位各自的版本。</summary>
    internal static ExecuteTransactionRequest? BuildTransition(ServiceRosterDraft draft, ServiceRosterReceipt expected,
        ServiceInvitationAction action, DateTimeOffset now)
    {
        if (expected.Draft != draft || expected.Gap || expected.AcceptedContactId.HasValue ||
            expected.Rank is < 1 or > 3 || expected.SlotVersion <= 0 || expected.CandidateVersion <= 0 ||
            now < expected.InvitedAtUtc || action is not (ServiceInvitationAction.Accept or
                ServiceInvitationAction.Decline or ServiceInvitationAction.Expire) ||
            (now - expected.InvitedAtUtc >= TimeSpan.FromHours(24)) != (action == ServiceInvitationAction.Expire))
            return null;
        var transaction = new ExecuteTransactionRequest { Requests = new(), ReturnResponses = false };
        var rank = expected.Rank;
        var slot = Update(Slot, draft.SlotId, expected.SlotVersion);
        var current = Update(Candidate, draft.Candidate(rank), expected.CandidateVersion);
        var accept = action == ServiceInvitationAction.Accept;
        var expire = action == ServiceInvitationAction.Expire;
        current["new_reply"] = new OptionSetValue(accept ? Accepted : expire ? Skipped : Declined);
        if (!expire) current["new_repliedon"] = now.UtcDateTime;
        if (accept)
        {
            slot["new_slotstatus"] = new OptionSetValue(Accepted);
            slot["new_confirmedcontactid"] = new EntityReference("contact", draft.Contact(rank));
            slot["new_confirmedon"] = now.UtcDateTime;
        }
        else if (rank < 3)
        {
            if (expected.NextVersion <= 0) return null;
            slot["new_slotstatus"] = new OptionSetValue(Promoting);
            slot["new_currentrank"] = rank + 1;
            var next = Update(Candidate, draft.Candidate(rank + 1), expected.NextVersion);
            next["new_reply"] = new OptionSetValue(Pending);
            next["new_invitedon"] = now.UtcDateTime;
        }
        else slot["new_slotstatus"] = new OptionSetValue(Unfilled);
        return transaction;

        Entity Update(string table, Guid id, long version)
        {
            var row = new Entity(table, id) { RowVersion = version.ToString(CultureInfo.InvariantCulture) };
            transaction.Requests.Add(new UpdateRequest
            {
                Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            return row;
        }
    }

    /// <summary>只接受平台回傳的正整數版本，避免遺失版本時退化成無條件更新。</summary>
    private static long VersionOf(Entity row) =>
        row.GetAttributeValue<long>("versionnumber") is > 0 and var value ? value : throw Conflict();

    /// <summary>缺值或未知欄型不得視作選項零值，避免停用列繞過前置檢查。</summary>
    private static int Choice(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value
        ?? throw Conflict();

    /// <summary>拒絕不完整或跨教會資料，例外僅包含固定描述。</summary>
    private static InvalidOperationException Conflict() => new("服事草稿資料範圍或關聯不一致。");
}
