/*
檔案整體說明
目的與定位：為 G1-4 的換版及單人切換讀取同教會宮格的授權主體。歷史連結須由供應商另行查證。
主要功能與流程：在已驗組織、教會及 Channel 的短期 Dataverse 租約內，換版查本教會的有效名單，
單人切換查指定 Contact 含停用狀態。角色同步可辨認正式 Contact 沒有 LINE 綁定或其他教會仍有優先權。
兩者皆按 LINE 身分查同 Channel 的有效綁定。
共用帳號只有目前選擇指向本次 Contact 才能使用。停用 Contact 仍有有效綁定時拒絕解除，
避免覆蓋其他教會的宮格；沒有有效綁定時，下游仍須證明目前 LINE 連結屬於本教會。
使用邊界與維護：分頁以正式主鍵排序，重複資料、越界投影或不完整分頁整次拒絕。
完成 Dataverse 及歸還租約後才讀平台選擇索引，並重驗 Channel。識別只留在本次工作，
不上日誌、不建立快取、背景程序或額外連線 owner。同步 I/O 必須完整返回才歸還 SDK，
選擇讀取沿既有合作式取消。替身測試會驗證同 Channel 隔離、選擇及排空。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>相同教會中一筆已驗證的 Contact 與其正式 LINE 主體識別。</summary>
internal sealed record MenuJobMember(Guid ContactId, string UserId);

/// <summary>一次單人切換的已驗識別及 Contact 狀態，供下游重新確認角色和宮格版本。</summary>
/// <param name="ContactId">本教會正式 Contact 主鍵。</param>
/// <param name="UserId">僅供此 Channel 呼叫的正式 LINE 身分。</param>
/// <param name="Enabled">當次讀回的 Contact 是否啟用。停用仍須由下游核對既有連結歸屬。</param>
internal sealed record MenuJobSwitchMember(Guid ContactId, string UserId, bool Enabled);

/// <summary>單次 D365 查詢的候選及授權還需要查證的條件，SDK 資源不離開原租約。</summary>
/// <param name="Member">已核對本教會與同 Channel 的單人投影。</param>
/// <param name="HasOtherActiveBinding">同 Channel 存在另一個有效教會綁定。</param>
internal sealed record MenuJobSwitchCandidate(MenuJobSwitchMember Member, bool HasOtherActiveBinding);

/// <summary>在已驗證的 F4 教會和 Channel 範圍取目前會員。只借用短期租約及既有選擇索引。</summary>
internal sealed class MenuJobMemberRoster(MenuJobChannelAuthority authority, ICurrentTenantSelectionStore selection)
{
    private const int PageSize = 250;
    internal const int MaximumMembers = 5000;

    /// <summary>查詢目前會友。多教會主體只有明確選擇本教會時才可切換宮格。</summary>
    internal async Task<IReadOnlyList<string>> ReadAsync(JobScope scope, MenuJobChannel channel, CancellationToken ct)
    {
        var candidates = authority.ReadMemberCandidates(scope, channel, ct);
        var eligible = new List<string>(candidates.Members.Count);
        foreach (var member in candidates.Members)
        {
            ct.ThrowIfCancellationRequested();
            if (!candidates.MultipleCandidates.Contains(member.UserId) ||
                await selection.GetAsync(scope.Product, candidates.Channel.MessagingKey, member.UserId, ct)
                    .ConfigureAwait(false) == member.ContactId)
                eligible.Add(member.UserId);
        }
        if (authority.ResolveCurrent(scope, ct) != channel)
            throw InvalidRoster();
        return eligible.AsReadOnly();
    }

    /// <summary>在 D365 租約歸還後檢查共用身分的目前選擇。停用且仍有其他有效綁定時拒絕所有單人操作。</summary>
    internal async Task<MenuJobSwitchMember> ReadSwitchMemberAsync(JobScope scope, MenuJobChannel channel,
        Guid contactId, CancellationToken ct) =>
        await ReadMemberAsync(scope, channel, contactId, allowNoAction: false, ct).ConfigureAwait(false) ?? throw InvalidRoster();

    /// <summary>角色同步若確認沒有可異動的綁定便回空。歸屬或投影無法驗證時仍回報故障。</summary>
    internal Task<MenuJobSwitchMember?> ReadRoleSyncMemberAsync(JobScope scope, MenuJobChannel channel, Guid contactId,
        CancellationToken ct) => ReadMemberAsync(scope, channel, contactId, allowNoAction: true, ct);

    /// <summary>共用綁定及目前教會查詢。角色同步在回空前也要重新確認配發未改變。</summary>
    private async Task<MenuJobSwitchMember?> ReadMemberAsync(JobScope scope, MenuJobChannel channel, Guid contactId,
        bool allowNoAction, CancellationToken ct)
    {
        var candidate = authority.ReadSwitchCandidate(scope, channel, contactId, allowNoAction, ct);
        var member = candidate?.Member;
        if (candidate is { HasOtherActiveBinding: true } && member is not null && (!member.Enabled ||
            await selection.GetAsync(scope.Product, channel.MessagingKey, member.UserId, ct).ConfigureAwait(false) != contactId))
        {
            if (!allowNoAction)
                throw InvalidRoster();
            member = null;
        }
        if (authority.ResolveCurrent(scope, ct) != channel)
            throw InvalidRoster();
        return member;
    }

    /// <summary>精確讀回單一 Contact，再核對同一 LINE 身分之有界有效綁定，拒絕重複教會或前後狀態不符。</summary>
    internal static MenuJobSwitchCandidate? ReadSwitchCandidate(IOrganizationService service, Guid church, Guid channelId,
        Guid contactId, bool allowUnbound, CancellationToken ct)
    {
        var target = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode"),
            TopCount = 2
        };
        target.Criteria.AddCondition("contactid", ConditionOperator.Equal, contactId);
        target.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(target);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 1 ||
            result.Entities[0] is not { LogicalName: "contact", Id: var id } row || id != contactId ||
            row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } ||
            owner != church ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value is not (0 or 1))
            throw InvalidRoster();
        if (allowUnbound && (!row.Attributes.TryGetValue("new_lineid", out var lineId) || lineId is null))
            return null;
        var enabled = row.GetAttributeValue<OptionSetValue>("statecode").Value == 0;
        var user = RequireBoundIdentity(row, out _);

        var linked = SameChannelQuery(channelId);
        linked.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, user);
        var owners = new HashSet<Guid>();
        foreach (var active in ReadRows(service, linked, MaximumMembers, ct))
        {
            if (RequireBoundMember(active, out var activeOwner) != user || !owners.Add(activeOwner) ||
                !MatchesChannel(active, activeOwner, channelId) || (activeOwner == church && active.Id != contactId))
                throw InvalidRoster();
        }
        if (owners.Contains(church) != enabled)
            throw InvalidRoster();
        return new MenuJobSwitchCandidate(new MenuJobSwitchMember(contactId, user, enabled),
            owners.Count > (enabled ? 1 : 0));
    }

    /// <summary>同一次已驗證的租約內取本教會與同 Channel 的相關有效 Contact。權威候選不完整即拋錯。</summary>
    internal static MenuJobMemberCandidates ReadCandidates(IOrganizationService service, Guid church,
        MenuJobChannel channel, CancellationToken ct)
    {
        var query = ContactQuery();
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.NotNull);
        var members = new Dictionary<string, MenuJobMember>(StringComparer.Ordinal);
        foreach (var row in ReadRows(service, query, MaximumMembers, ct))
        {
            var user = RequireBoundMember(row, out var owner);
            if (owner != church || !members.TryAdd(user, new MenuJobMember(row.Id, user)))
                throw InvalidRoster();
        }

        var multiple = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in members.Keys.Chunk(PageSize))
        {
            var expected = batch.ToHashSet(StringComparer.Ordinal);
            var sameChannel = SameChannelQuery(channel.Id);
            sameChannel.Criteria.AddCondition("new_lineid", ConditionOperator.In, batch.Cast<object>().ToArray());

            var seen = new HashSet<(string User, Guid Church)>();
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in ReadRows(service, sameChannel, PageSize * 20, ct))
            {
                var user = RequireBoundMember(row, out var owner);
                if (!expected.Contains(user) || !seen.Add((user, owner)) || !MatchesChannel(row, owner, channel.Id))
                    throw InvalidRoster();
                if (owner != church)
                    multiple.Add(user);
                else if (members[user].ContactId != row.Id || !found.Add(user))
                    throw InvalidRoster();
            }
            if (!expected.SetEquals(found))
                throw InvalidRoster();
        }
        return new MenuJobMemberCandidates(channel, members.Values.ToArray(), multiple);
    }

    /// <summary>兩種宮格工作共用同 Channel 的有效綁定查詢，結果須再驗正式主鍵、反向歸屬及欄位來源。</summary>
    private static QueryExpression SameChannelQuery(Guid channelId)
    {
        var query = ContactQuery();
        var account = query.AddLink("account", "parentcustomerid", "accountid", JoinOperator.Inner);
        account.EntityAlias = "tenant";
        account.Columns = new ColumnSet("accountid", "statecode", "new_istenant", "new_channelslot");
        account.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        account.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, 100000001);
        var slot = account.AddLink("new_channelslot", "new_channelslot", "new_channelslotid", JoinOperator.Inner);
        slot.EntityAlias = "slot";
        slot.Columns = new ColumnSet("new_channelslotid", "new_channel", "new_tenant", "statecode", "new_slotstatus");
        slot.LinkCriteria.AddCondition("new_channel", ConditionOperator.Equal, channelId);
        slot.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        slot.LinkCriteria.AddCondition("new_slotstatus", ConditionOperator.Equal, 100000001);
        return query;
    }

    /// <summary>建立按正式主鍵排序的啟用 Contact 查詢，結果仍需逐欄重驗。</summary>
    private static QueryExpression ContactQuery()
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode"),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 }
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("contactid", OrderType.Ascending);
        return query;
    }

    /// <summary>只在原租約內遍歷有界資料，拒絕重複列、停滯分頁或超出可服務上限。</summary>
    private static IEnumerable<Entity> ReadRows(IOrganizationService service, QueryExpression query, int maximum,
        CancellationToken ct)
    {
        var identities = new HashSet<Guid>();
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.Entities.Count > PageSize)
                throw InvalidRoster();
            foreach (var row in page.Entities)
            {
                if (row is null || row.LogicalName != "contact" || row.Id == Guid.Empty ||
                    !identities.Add(row.Id) || identities.Count > maximum)
                    throw InvalidRoster();
                yield return row;
            }
            if (!page.MoreRecords)
                yield break;
            if (page.Entities.Count == 0 || query.PageInfo.PageNumber >= maximum / PageSize ||
                page.PagingCookie is not { Length: > 0 and <= 32768 } cookie || !cookies.Add(cookie))
                throw InvalidRoster();
            query.PageInfo.PagingCookie = cookie;
            query.PageInfo.PageNumber++;
        }
    }

    /// <summary>驗證 Contact 啟用狀態、正式教會 lookup 與 LINE 識別格式。</summary>
    private static string RequireBoundMember(Entity row, out Guid church)
    {
        if (row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidRoster();
        return RequireBoundIdentity(row, out church);
    }

    /// <summary>驗證正式教會 lookup 與 LINE 識別格式。啟用狀態由不同工作按用途單獨核對。</summary>
    private static string RequireBoundIdentity(Entity row, out Guid church)
    {
        if (row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } ||
            owner == Guid.Empty || row.GetAttributeValue<string>("new_lineid") is not { Length: 33 } user ||
            user[0] != 'U' || !user.Skip(1).All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw InvalidRoster();
        church = owner;
        return user;
    }

    /// <summary>確認聯結的正式教會和反向名額權威。只用純識別比較，不讀其他教會的設定或名稱。</summary>
    private static bool MatchesChannel(Entity row, Guid church, Guid channel) =>
        Equals(Alias(row, "tenant", "account", "accountid"), church) &&
        Alias(row, "tenant", "account", "statecode") is OptionSetValue { Value: 0 } &&
        Alias(row, "tenant", "account", "new_istenant") is OptionSetValue { Value: 100000001 } &&
        Alias(row, "tenant", "account", "new_channelslot") is EntityReference { LogicalName: "new_channelslot", Id: var slot } &&
        slot != Guid.Empty && Equals(Alias(row, "slot", "new_channelslot", "new_channelslotid"), slot) &&
        Alias(row, "slot", "new_channelslot", "statecode") is OptionSetValue { Value: 0 } &&
        Alias(row, "slot", "new_channelslot", "new_slotstatus") is OptionSetValue { Value: 100000001 } &&
        Alias(row, "slot", "new_channelslot", "new_tenant") is EntityReference { LogicalName: "account", Id: var owner } &&
        owner == church &&
        Alias(row, "slot", "new_channelslot", "new_channel") is EntityReference { LogicalName: "new_linechannel", Id: var id } &&
        id == channel;

    /// <summary>別名欄位只接受指定實體和欄位提供的原始值。</summary>
    private static object? Alias(Entity row, string alias, string entityName, string field) =>
        row.GetAttributeValue<AliasedValue>(alias + "." + field) is { } value &&
        value.EntityLogicalName == entityName && value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>固定診斷文字，拒絕時不公開會員、其他教會或 Channel 識別。</summary>
    private static InvalidOperationException InvalidRoster() => new("The authoritative menu member roster is incomplete or inconsistent.");
}
