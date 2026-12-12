/*
檔案整體說明
目的與定位：好牧人 G2-1 代登及代禱在組裝業務交易前，從同一測試組織租約重讀可撤銷的權威資料。
主要功能與流程：確認 F6 當次已驗主體、啟用的測試教會配額、固定 Channel、角色指派與該角色的 F8 教會級 Update，
再核對兩位會友的正式小組與牧養節點。每次查詢至多兩列，逐欄重驗並代登交付十個帶原版本的條件更新。
代禱共用教會、名額、通道與本人綁定四項檢查，從已驗 Webhook 或 F6 取得原主體。
使用邊界與維護：DI 擁有請求範圍的身分來源，呼叫端擁有單一固定組織 SDK 租約與交易結果對帳。
所有讀取依序完成，取消在每次同步 SDK 前後檢查。原始主體與 SDK 物件只借用至方法返回，禁止跨請求快取。
授權缺項或歧義一律拒絕，傳輸故障交還租約擁有者。合成測試覆蓋版本與授權漂移，實機另驗
各表支援條件更新、同值寫入的外掛與稽核影響，以及撤權時整筆交易回滾。
*/
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using ToolUtilityNameSpace.Channels;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>在本次 F6 請求內建立代登條件更新，交易擁有者須將所有更新、週列和稽核一起提交。</summary>
/// <param name="accessor">借用當次 filter 發布的 actor，僅於同步方法內讀取。</param>
/// <param name="options">Host 固定的公開 Channel 映射。</param>
/// <param name="clock">伺服器時鐘，用於拒絕在查詢中到期的主體。</param>
/// <param name="verifiedIdentity">請求內 resolver 只向原 actor 實例交付已驗身分。</param>
internal sealed class D365ProxyAttendanceAuthorityFenceReader(IHttpContextAccessor accessor,
    LiffOptions options, IChurchClock clock, Func<LiffActor, LiffIdentity?> verifiedIdentity)
    : ID365ProxyAttendanceAuthorityFenceReader, ID365PrayerSubmissionAuthorityFenceReader
{
    private const int Yes = 100000001;

    /// <summary>在每一筆 CAS 取得前核對完整資料路徑。讀取期間的異動由提交時原版本條件阻擋。</summary>
    public IReadOnlyList<D365ProxyAuthorityFence> ReadFences(IOrganizationService service,
        D365ProxyAuthorityContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context?.Attendance is not { } attendance ||
            attendance.Scope.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            attendance.ContactId == Guid.Empty || attendance.ContactId == context.LeaderContactId ||
            context.GroupId == Guid.Empty || attendance.GroupId != context.GroupId ||
            !options.IsConfigured || context.ChannelId != options.MessagingChannelKey)
            throw new ProxyAttendanceDeniedException();

        var actor = ActorFor(context);
        var identity = IdentityFor(actor);
        var church = new EntityReference("account", actor.TenantId);
        var group = new EntityReference("list", context.GroupId);
        var read = new AuthorityRead(service, cancellationToken);
        var leader = read.One("contact", actor.ContactId, [],
            ("parentcustomerid", church), ("new_cell_list_contact", group), ("new_lineid", identity.UserId));
        var (tenant, slot, channel) = ReadChannel(read, church);
        var role = read.One("new_role", null, [], ("new_tenantid", church), ("new_code", "gs2.groupleader"));
        var roleRef = new EntityReference("new_role", role.Id);
        var assignment = read.One("new_roleassignment", null, [],
            ("new_contactid", new EntityReference("contact", actor.ContactId)), ("new_roleid", roleRef));
        var permission = read.One("new_rolepermission", null, [], ("new_roleid", roleRef),
            ("new_feature", D365ProxyAttendanceOwner.Feature), ("new_operation", 100000000 + (int)AccessOperation.Update),
            ("new_scope", 100000000 + (int)ScopeLevel.Tenant));
        var member = read.One("contact", attendance.ContactId, [],
            ("parentcustomerid", church), ("new_cell_list_contact", group));
        var list = read.One("list", group.Id, ["new_pastoralnodeid"]);
        var node = read.One("new_pastoralnode", Lookup(list, "new_pastoralnodeid", "new_pastoralnode"),
            [], ("new_isactive", Yes), ("new_tenantid", church));

        if (!ReferenceEquals(actor, ActorFor(context)) || IdentityFor(actor) != identity)
            throw new ProxyAttendanceDeniedException();
        cancellationToken.ThrowIfCancellationRequested();
        return
        [
            Fence(D365ProxyFenceKind.ChannelActorBinding, leader, "new_cell_list_contact"),
            Fence(D365ProxyFenceKind.Tenant, tenant, "new_istenant"),
            Fence(D365ProxyFenceKind.ChannelSlot, slot, "new_slotstatus"),
            Fence(D365ProxyFenceKind.Channel, channel, "new_channeltype"),
            Fence(D365ProxyFenceKind.LeaderRole, role, "new_code"),
            Fence(D365ProxyFenceKind.GroupLeaderAssignment, assignment, "new_roleid"),
            Fence(D365ProxyFenceKind.ProxyFeaturePermission, permission, "new_scope"),
            Fence(D365ProxyFenceKind.MemberContactBinding, member, "new_cell_list_contact"),
            Fence(D365ProxyFenceKind.PastoralGroupBinding, list, "new_pastoralnodeid"),
            Fence(D365ProxyFenceKind.PastoralNode, node, "new_isactive")
        ];
    }

    /// <summary>同一部署與租約核對原主體及配發。Webhook 由驗簽事件還原原鍵，LIFF 取當次 F6 身分。</summary>
    IReadOnlyList<D365PrayerAuthorityFence> ID365PrayerSubmissionAuthorityFenceReader.ReadFences(
        IOrganizationService service, D365PrayerAuthorityContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Scope.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            context.ContactId == Guid.Empty || context.Scope.ChurchId == Guid.Empty ||
            !options.IsConfigured || context.Origin.ChannelId != options.MessagingChannelKey)
            throw new DailyPrayerDeniedException();
        context.Origin.Validate(context.Scope.OrganizationId);
        try
        {
            var actor = context.Origin.WebhookEventId is null ? PrayerActor(context) : null;
            var subject = actor is null ? context.Origin.LineUserId! : IdentityFor(actor).UserId;
            var church = new EntityReference("account", context.Scope.ChurchId);
            var read = new AuthorityRead(service, cancellationToken);
            var member = read.One("contact", context.ContactId, [],
                ("parentcustomerid", church), ("new_lineid", subject));
            var (tenant, slot, channel) = ReadChannel(read, church);
            if (actor is not null && (!ReferenceEquals(actor, PrayerActor(context)) || IdentityFor(actor).UserId != subject))
                throw new DailyPrayerDeniedException();
            cancellationToken.ThrowIfCancellationRequested();
            return
            [
                new(D365PrayerFenceKind.CurrentSubjectBinding, ConditionalUpdate(member, "parentcustomerid")),
                new(D365PrayerFenceKind.CurrentChannelBinding, ConditionalUpdate(channel, "new_channeltype")),
                new(D365PrayerFenceKind.Tenant, ConditionalUpdate(tenant, "new_istenant")),
                new(D365PrayerFenceKind.ChannelSlot, ConditionalUpdate(slot, "new_slotstatus"))
            ];
        }
        catch (ProxyAttendanceDeniedException)
        {
            throw new DailyPrayerDeniedException();
        }
    }

    /// <summary>代禱表單限當前已驗本人及原教會，換人或重新選擇後拒絕先前的操作。</summary>
    private LiffActor PrayerActor(D365PrayerAuthorityContext context) =>
        accessor.HttpContext?.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.ContactId == context.ContactId && actor.TenantId == context.Scope.ChurchId
            ? actor : throw new DailyPrayerDeniedException();

    /// <summary>重驗租戶生命週期以及名額雙向關聯，確認部署通道仍能服務本次操作。</summary>
    private (Entity Tenant, Entity Slot, Entity Channel) ReadChannel(AuthorityRead read, EntityReference church)
    {
        var tenant = read.One("account", church.Id, ["new_channelslot", "new_lifecyclestatus"],
            ("new_istenant", Yes), ("new_istesttenant", Yes), ("new_product", GoodShepherd2Product.Name));
        if (!tenant.Attributes.TryGetValue("new_lifecyclestatus", out var lifecycle) ||
            lifecycle is not OptionSetValue { Value: 100000002 or 100000003 })
            throw new ProxyAttendanceDeniedException();
        var slot = read.One("new_channelslot", Lookup(tenant, "new_channelslot", "new_channelslot"),
            ["new_channel"], ("new_tenant", church), ("new_slotstatus", Yes));
        var channel = read.One("new_linechannel", null, ["new_channelstatus"],
            ("new_product", GoodShepherd2Product.Name), ("new_channelid", options.MessagingChannelKey),
            ("new_channeltype", Yes));
        if (Lookup(slot, "new_channel", "new_linechannel") != channel.Id ||
            !channel.Attributes.TryGetValue("new_channelstatus", out var status) ||
            status is not OptionSetValue { Value: (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full })
            throw new ProxyAttendanceDeniedException();

        return (tenant, slot, channel);
    }

    /// <summary>租戶與操作者須同時符合原 F6 請求，拒絕 HTTP 範圍外呼叫與換人。</summary>
    private LiffActor ActorFor(D365ProxyAuthorityContext context) =>
        accessor.HttpContext?.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.ContactId == context.LeaderContactId && actor.TenantId == context.Attendance.Scope.ChurchId
            ? actor : throw new ProxyAttendanceDeniedException();

    /// <summary>原 subject 僅進入本次 Contact 比對，不進入 CAS、稽核或錯誤訊息。</summary>
    private LiffIdentity IdentityFor(LiffActor actor) =>
        verifiedIdentity(actor) is { UserId.Length: > 0 and <= 128 } identity &&
        !string.IsNullOrWhiteSpace(identity.UserId) && !identity.UserId.Any(char.IsControl) &&
        identity.ExpiresAt > clock.UtcNow ? identity : throw new ProxyAttendanceDeniedException();

    /// <summary>只沿當次資料列正式查閱追溯下一筆權威列，拒絕空 ID 及同 ID 異型查閱。</summary>
    private static Guid Lookup(Entity row, string field, string table) =>
        row.Attributes.TryGetValue(field, out var value) && value is EntityReference reference &&
        reference.LogicalName == table && reference.Id != Guid.Empty ? reference.Id : throw new ProxyAttendanceDeniedException();

    /// <summary>僅複製單一已驗欄位原值，避免整列回寫。CAS 更新會影響修改時間與版本，必須和業務異動同交易。</summary>
    private static D365ProxyAuthorityFence Fence(D365ProxyFenceKind kind, Entity row, string field) =>
        new(kind, ConditionalUpdate(row, field));

    /// <summary>只交付獨立的原值副本與原列版本，避免將含身分的完整查詢投影送入交易。</summary>
    private static UpdateRequest ConditionalUpdate(Entity row, string field)
    {
        var target = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        target[field] = row[field] switch
        {
            EntityReference lookup => new EntityReference(lookup.LogicalName, lookup.Id),
            OptionSetValue option => new OptionSetValue(option.Value),
            string code => code,
            _ => throw new ProxyAttendanceDeniedException()
        };
        return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>同步堆疊借用的查詢上下文，租約歸還及服務故障淘汰由呼叫端負責。</summary>
    private readonly ref struct AuthorityRead(IOrganizationService service, CancellationToken ct)
    {
        /// <summary>只接受一筆啟用且版本一致的權威列，逐一重驗 SDK 回應以防寬鬆字串比較或未套用篩選。</summary>
        internal Entity One(string table, Guid? id, string[] columns, params (string Field, object Value)[] expected)
        {
            var query = new QueryExpression(table) { TopCount = 2, ColumnSet = new ColumnSet("statecode", "versionnumber") };
            query.ColumnSet.AddColumns(columns);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            if (id.HasValue)
                query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id.Value);
            foreach (var (field, value) in expected)
            {
                query.ColumnSet.AddColumn(field);
                query.Criteria.AddCondition(field, ConditionOperator.Equal, value is EntityReference lookup ? lookup.Id : value);
            }

            ct.ThrowIfCancellationRequested();
            var response = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (response is not { MoreRecords: false, Entities.Count: 1 } ||
                response.Entities[0] is not { } row || row.LogicalName != table || row.Id == Guid.Empty ||
                id.HasValue && row.Id != id.Value ||
                !row.Attributes.TryGetValue("statecode", out var state) || state is not OptionSetValue { Value: 0 } ||
                !row.Attributes.TryGetValue("versionnumber", out var version) || version is not long number ||
                number <= 0 || row.RowVersion != number.ToString(CultureInfo.InvariantCulture))
                throw new ProxyAttendanceDeniedException();

            foreach (var (field, value) in expected)
            {
                if (!row.Attributes.TryGetValue(field, out var actual) || !Matches(actual, value))
                    throw new ProxyAttendanceDeniedException();
            }
            return row;
        }

        /// <summary>嚴格核對平台選項、查閱目標型別與正式主鍵及原始字串，拒絕以顯示值推定授權。</summary>
        private static bool Matches(object actual, object expected) => expected switch
        {
            int option => actual is OptionSetValue choice && choice.Value == option,
            EntityReference lookup => actual is EntityReference value && value.Id == lookup.Id &&
                value.LogicalName == lookup.LogicalName,
            string text => actual is string value && value == text,
            _ => false
        };
    }
}
