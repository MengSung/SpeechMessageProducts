/*
檔案整體說明
目的與定位：G1-9 簽章事件的佈告權威讀取器，將固定測試頻道的 LINE 主體解析為正式會友。
主要功能與流程：由已驗簽事件取得頻道和主體，在固定組織用有界聯結查啟用會友、測試教會及有效配發。
同頻道跨教會主體依原 F6 選擇解析。歸還第一租約後讀選擇，再於第二租約重驗原範圍、受眾、公告及第二、
三張卡的權威來源，最後重驗配發候選和共用選擇。缺少完整來源或範圍變動均不交付快照。
使用邊界與維護：傳入頻道須和部署固定 LIFF 相符，只有 dispatcher 的已驗事件可用。所有候選只活一次事件，
沒有跨事件快取。每次同步 SDK 完整返回才歸還租約，SQL 選擇讀取不持有 SDK。取消向下游傳遞，
合成測試驗證異頻道、共用主體、選擇改變、來源缺項與租約歸還。實際頻道及角色資料另走工作包驗收。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>佈告第二、三張卡的核定權威來源，借用當次已驗組織與會友。</summary>
internal interface IBulletinReplySupplementSource
{
    /// <summary>同教會週行事曆與本人通知均有權威結果才交付純值，來源缺項時回空。</summary>
    BulletinReplySupplement? Read(IOrganizationService service, BulletinNoticeScope scope, DateTimeOffset asOf, CancellationToken ct);
}

/// <summary>已確認來源的第二、三張卡候選。本人通知的零列須來自已啟用來源的成功查詢。</summary>
internal sealed record BulletinReplySupplement(IReadOnlyList<BulletinCalendarRow> Calendar, IReadOnlyList<MyNoticeRow> Notices, bool RegistrationOnlyNotices = false)
{
    /// <summary>固定診斷名稱，排除行事曆與個人事項。</summary>
    public override string ToString() => nameof(BulletinReplySupplement);
}

/// <summary>以固定測試組織及已驗簽頻道建立 Reply 快照，任何授權或資料不完整時都不交付。</summary>
internal sealed class D365BulletinReplyReader(IDataverseConnectionManager manager, SchedulingOptions deployment,
    LiffOptions liff, ICurrentTenantSelectionStore selection, D365BulletinViewerSource viewers,
    IBulletinReplySupplementSource supplement, TimeProvider clock) : IBulletinReplyReader
{
    private const int MaximumBindings = 128;
    private const int Yes = 100000001;
    private const string Slot = "new_channelslot";
    private const string Channel = "new_linechannel";

    /// <summary>同頻道多教會須選定一筆正式會友，選擇讀取與 SDK 租約各自完成清理後才可交付。</summary>
    public async ValueTask<BulletinReplySnapshot?> ReadAsync(string channelKey, string subject, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        ct.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name || !liff.IsConfigured || liff.MessagingChannelKey != channelKey ||
            subject is not { Length: 33 } || subject[0] != 'U' || subject.Skip(1).Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return null;

        var candidates = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => ReadBindings(service, subject, channelKey, ct), ct);
        if (candidates.Count == 0)
            return null;
        var chosen = candidates.Count == 1 ? candidates.Single().Contact :
            await selection.GetAsync(deployment.Product, channelKey, subject, ct).ConfigureAwait(false);
        var binding = candidates.SingleOrDefault(candidate => candidate.Contact == chosen);
        if (binding == default)
            return null;

        var asOf = clock.GetUtcNow();
        var snapshot = GoodShepherd2SchedulingCrmLease.Execute<BulletinReplySnapshot?>(manager, deployment.OrganizationId, service =>
        {
            if (!ReadBindings(service, subject, channelKey, ct).SetEquals(candidates))
                return null;

            var actor = new LiffActor(binding.Contact, binding.Church, []);
            if (viewers.ReadVerifiedMember(service, actor, ct, binding.Channel) is not { } viewer ||
                supplement.Read(service, new BulletinNoticeScope(viewer, binding.Channel, subject), asOf, ct) is not { } other)
                return null;

            var announcements = D365BulletinReader.ReadLatest(service, viewer, asOf, ct);
            if (!ReadBindings(service, subject, channelKey, ct).SetEquals(candidates))
                return null;
            return new BulletinReplySnapshot(channelKey, subject, viewer, asOf, liff.LiffId, announcements, other.Calendar, other.Notices, other.RegistrationOnlyNotices);
        }, ct);

        if (snapshot is not null && candidates.Count > 1 &&
            await selection.GetAsync(deployment.Product, channelKey, subject, ct).ConfigureAwait(false) != binding.Contact)
            return null;
        ct.ThrowIfCancellationRequested();
        return snapshot;
    }

    /// <summary>以 LINE 主體及固定產品頻道限縮聯結，逐列確認反向租戶／名額／頻道及正式主鍵。</summary>
    private static HashSet<MemberBinding> ReadBindings(IOrganizationService service, string subject, string channelKey, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = MaximumBindings + 1,
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode")
        };
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, subject);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var tenant = query.AddLink("account", "parentcustomerid", "accountid", JoinOperator.Inner);
        tenant.EntityAlias = "tenant";
        tenant.Columns = new ColumnSet("accountid", Slot, "statecode", "new_istenant", "new_istesttenant", "new_product");
        tenant.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        tenant.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        var slot = tenant.AddLink(Slot, Slot, "new_channelslotid", JoinOperator.Inner);
        slot.EntityAlias = "slot";
        slot.Columns = new ColumnSet("new_channelslotid", "new_tenant", "new_channel", "new_slotstatus", "statecode");
        slot.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        slot.LinkCriteria.AddCondition("new_slotstatus", ConditionOperator.Equal, Yes);
        var channel = slot.AddLink(Channel, "new_channel", "new_linechannelid", JoinOperator.Inner);
        channel.EntityAlias = "channel";
        channel.Columns = new ColumnSet("new_linechannelid", "new_channelid", "new_product", "new_channeltype", "new_channelstatus", "statecode");
        channel.LinkCriteria.AddCondition("new_channelid", ConditionOperator.Equal, channelKey);
        channel.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        channel.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        channel.LinkCriteria.AddCondition("new_channeltype", ConditionOperator.Equal, Yes);
        channel.LinkCriteria.AddCondition("new_channelstatus", ConditionOperator.In, (int)DirectoryChannelStatus.Operating, (int)DirectoryChannelStatus.Full);

        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumBindings)
            throw InvalidBinding();
        var contacts = new HashSet<Guid>(result.Entities.Count);
        var churches = new HashSet<Guid>(result.Entities.Count);
        var bindings = new HashSet<MemberBinding>(result.Entities.Count);
        Guid? channelId = null;
        foreach (var row in result.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty || !contacts.Add(row.Id) ||
                row.GetAttributeValue<string>("new_lineid") != subject ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
                church == Guid.Empty || !churches.Add(church) ||
                !MatchesTenant(row, church) || !TryGetChannel(row, church, channelKey, out var assignedChannel) ||
                channelId is { } previous && previous != assignedChannel)
                throw InvalidBinding();
            channelId = assignedChannel;
            bindings.Add(new MemberBinding(row.Id, church, assignedChannel));
        }
        return bindings;
    }

    /// <summary>確認別名教會的正式主鍵、產品與有效測試旗標。</summary>
    private static bool MatchesTenant(Entity row, Guid church) =>
        Equals(Alias(row, "tenant", "account", "accountid"), church) &&
        Equals(Alias(row, "tenant", "account", "new_product"), GoodShepherd2Product.Name) &&
        Alias(row, "tenant", "account", "statecode") is OptionSetValue { Value: 0 } &&
        Alias(row, "tenant", "account", "new_istenant") is OptionSetValue { Value: Yes } &&
        Alias(row, "tenant", "account", "new_istesttenant") is OptionSetValue { Value: Yes };

    /// <summary>確認教會所持名額及反向聯結，交付同一產品和公開鍵的有效頻道正式主鍵。</summary>
    private static bool TryGetChannel(Entity row, Guid church, string key, out Guid channelId)
    {
        channelId = Guid.Empty;
        if (Alias(row, "tenant", "account", Slot) is not EntityReference { LogicalName: Slot, Id: var slot } ||
            slot == Guid.Empty || !Equals(Alias(row, "slot", Slot, "new_channelslotid"), slot) ||
            Alias(row, "slot", Slot, "new_tenant") is not EntityReference { LogicalName: "account", Id: var owner } ||
            owner != church || Alias(row, "slot", Slot, "statecode") is not OptionSetValue { Value: 0 } ||
            Alias(row, "slot", Slot, "new_slotstatus") is not OptionSetValue { Value: Yes } ||
            Alias(row, "slot", Slot, "new_channel") is not EntityReference { LogicalName: Channel, Id: var id } ||
            id == Guid.Empty || !Equals(Alias(row, "channel", Channel, "new_linechannelid"), id) ||
            !Equals(Alias(row, "channel", Channel, "new_channelid"), key) ||
            !Equals(Alias(row, "channel", Channel, "new_product"), GoodShepherd2Product.Name) ||
            Alias(row, "channel", Channel, "statecode") is not OptionSetValue { Value: 0 } ||
            Alias(row, "channel", Channel, "new_channeltype") is not OptionSetValue { Value: Yes } ||
            Alias(row, "channel", Channel, "new_channelstatus") is not OptionSetValue
                { Value: (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full })
            return false;
        channelId = id;
        return true;
    }

    /// <summary>同時匹配查詢別名、來源表與原屬性才可採信聯結值。</summary>
    private static object? Alias(Entity row, string alias, string entity, string field) =>
        row.GetAttributeValue<AliasedValue>(alias + "." + field) is { } value &&
        value.EntityLogicalName == entity && value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>固定錯誤碼語意，不將 LINE 識別、教會或正式主鍵交給日誌。</summary>
    private static InvalidOperationException InvalidBinding() => new("佈告事件的有效會友或頻道投影不完整。");

    /// <summary>當次已驗 Contact、教會及正式頻道，原始 SDK 資料不離開租約。</summary>
    private readonly record struct MemberBinding(Guid Contact, Guid Church, Guid Channel);
}
