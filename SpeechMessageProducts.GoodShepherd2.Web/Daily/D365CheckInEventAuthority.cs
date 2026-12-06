/*
檔案整體說明
目的與定位：好牧人 2.0 G2-1 簽到入口的 Dataverse 會友權威，供 ChurchMessageDispatcher 所選的簽到處理器使用。
主要功能與流程：僅接受本產品已配置的教會 Messaging Channel 及原驗簽事件中的個人主體。在固定組織租約中，
有界查詢有效 Contact、教會及 F3 配發。每教會僅可有一筆有效綁定。跨教會時沿用 F6 目前選擇，以產品、
原頻道及原主體的完整鍵讀取，在第二租約重驗完整候選及配發，再確認選擇未變。小組只採同教會的有效牧養節點。
使用邊界與維護：事件、LINE 主體與候選僅在本次 queue 處理期限內使用，不讀取或保存 Session、憑證或跨事件快取。
SQL 選擇讀取不持有 SDK 租約。每個同步 SDK 操作沿用原傳輸期限，取消時等待返回，租約邊界負責淘汰及歸還，
成功歸還後才可交付純值。資料缺失或選擇變動拒絕；重複身分與真實故障交原 queue 診斷。寫入端仍須重驗自身範圍。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>將原教會事件投影為同一已驗組織、教會、有效 Contact 與可選小組，所有授權只在本次呼叫有效。</summary>
/// <param name="manager">借用由 Host 擁有的固定產品 Dataverse 管理器，依既有租約邊界確定歸還。</param>
/// <param name="channels">既有 F3 目前配發讀取器，核對教會所屬名額的反向教會與正式頻道。</param>
/// <param name="deployment">Host 的固定產品及組織部署設定，欄位不能由事件覆寫。</param>
/// <param name="liff">部署設定中的教會 Messaging Channel 對應，只用於精確比對原驗簽頻道。</param>
/// <param name="selection">既有 F6 目前 Contact 選擇索引，只有有效候選才可用它消歧。</param>
internal sealed class D365CheckInEventAuthority(IDataverseConnectionManager manager, MenuJobChannelAuthority channels,
    SchedulingOptions deployment, LiffOptions liff, ICurrentTenantSelectionStore selection) : ICheckInEventAuthority
{
    private const int MaximumBindings = 128;
    private const int Yes = 100000001;
    private const int ProductPool = 100000001;

    /// <summary>只交付原事件的有效會友。F6 跨教會選擇讀取期間先釋放 SDK，再以新租約重驗。</summary>
    /// <param name="envelope">由教會 Webhook 驗簽後借出的原始單筆事件。</param>
    /// <param name="subject">簽到處理器從原事件抽出的個人 LINE 識別，必須和 envelope 內容精確比對。</param>
    /// <param name="ct">原 queue 取消訊號；同步 SDK 必須完成歸還才傳播取消。</param>
    /// <returns>已脫離 SDK 的範圍及正式主鍵，缺少唯一授權來源時為空。</returns>
    public async ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ct.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name || !liff.IsConfigured ||
            envelope.ChannelId != liff.MessagingChannelKey || envelope.ReplyToken is null ||
            !MatchesSubject(envelope.Event, subject))
            return null;

        var (bindings, single) = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var candidates = ReadBindings(service, envelope.ChannelId, subject, ct);
            var member = candidates is { Count: 1 } ? ReadMember(service, candidates.Single(), ct) : null;
            return (candidates, member);
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (bindings is null || bindings.Count <= 1)
            return single;

        var chosen = await selection.GetAsync(deployment.Product, envelope.ChannelId, subject, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var binding = bindings.SingleOrDefault(candidate => candidate.Contact == chosen);
        if (binding == default)
            return null;

        var selected = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var candidates = ReadBindings(service, envelope.ChannelId, subject, ct);
            return candidates is not null && candidates.SetEquals(bindings) ? ReadMember(service, binding, ct) : null;
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (selected is null)
            return null;

        var verifiedChoice = await selection.GetAsync(deployment.Product, envelope.ChannelId, subject, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return verifiedChoice == chosen ? selected : null;
    }

    /// <summary>拒絕缺少或重複的來源欄位。組群或房間事件即使含有效格式的 userId 也不能授權個人簽到。</summary>
    private static bool MatchesSubject(JsonElement value, string subject)
    {
        if (subject is not { Length: 33 } || subject[0] != 'U' ||
            subject.Skip(1).Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            !value.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
            return false;

        var fields = 0;
        var typeFound = false;
        var userFound = false;
        foreach (var property in source.EnumerateObject())
        {
            if (++fields > 20)
                return false;
            if (property.NameEquals("type"))
            {
                if (typeFound || property.Value.ValueKind != JsonValueKind.String || !property.Value.ValueEquals("user"))
                    return false;
                typeFound = true;
            }
            else if (property.NameEquals("userId"))
            {
                if (userFound || property.Value.ValueKind != JsonValueKind.String || !property.Value.ValueEquals(subject))
                    return false;
                userFound = true;
            }
        }

        return typeFound && userFound;
    }

    /// <summary>以 F6 相同主體及 F3 有效配發條件限縮候選，投影只保留本次授權需要的正式主鍵。</summary>
    private static HashSet<MemberBinding>? ReadBindings(IOrganizationService service, string channelKey, string subject,
        CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = MaximumBindings + 1,
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode", "new_cell_list_contact")
        };
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, subject);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var tenant = query.AddLink("account", "parentcustomerid", "accountid", JoinOperator.Inner);
        tenant.EntityAlias = "tenant";
        tenant.Columns = new ColumnSet("accountid", "new_product");
        tenant.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        tenant.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);

        var slot = tenant.AddLink("new_channelslot", "new_channelslot", "new_channelslotid", JoinOperator.Inner);
        slot.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        slot.LinkCriteria.AddCondition("new_slotstatus", ConditionOperator.Equal, Yes);

        var channel = slot.AddLink("new_linechannel", "new_channel", "new_linechannelid", JoinOperator.Inner);
        channel.EntityAlias = "channel";
        channel.Columns = new ColumnSet("new_linechannelid");
        channel.LinkCriteria.AddCondition("new_channelid", ConditionOperator.Equal, channelKey);
        channel.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        channel.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        channel.LinkCriteria.AddCondition("new_channeltype", ConditionOperator.Equal, ProductPool);
        channel.LinkCriteria.AddCondition("new_channelstatus", ConditionOperator.In,
            (int)DirectoryChannelStatus.Operating, (int)DirectoryChannelStatus.Full);

        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumBindings)
            throw InvalidBinding();

        var contacts = new HashSet<Guid>(rows.Entities.Count);
        var churches = new HashSet<Guid>(rows.Entities.Count);
        var candidates = new HashSet<MemberBinding>(rows.Entities.Count);
        Guid? assigned = null;
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                !string.Equals(row.GetAttributeValue<string>("new_lineid"), subject, StringComparison.Ordinal) ||
                row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
                church == Guid.Empty || !Equals(Alias(row, "tenant", "account", "accountid"), church) ||
                !Equals(Alias(row, "tenant", "account", "new_product"), GoodShepherd2Product.Name) ||
                Alias(row, "channel", "new_linechannel", "new_linechannelid") is not Guid channelId || channelId == Guid.Empty)
                return null;

            if (!contacts.Add(row.Id) || !churches.Add(church) || assigned is { } previous && previous != channelId)
                throw InvalidBinding();

            assigned = channelId;
            Guid? group = row.GetAttributeValue<EntityReference>("new_cell_list_contact") is
                { LogicalName: "list", Id: var groupId } && groupId != Guid.Empty ? groupId : null;
            candidates.Add(new MemberBinding(row.Id, church, channelId, group));
        }

        return candidates;
    }

    /// <summary>同租約再次查配發，使用完整的反向租戶核對。小組缺少有效歸屬時只保留會友資格。</summary>
    private CheckInMember? ReadMember(IOrganizationService service, MemberBinding binding, CancellationToken ct)
    {
        if (channels.ReadCurrent(service, binding.Church, ct) is not { } current ||
            current.Id != binding.Channel || current.MessagingKey != liff.MessagingChannelKey)
            return null;

        var lookup = binding.Group is { } groupId ? new EntityReference("list", groupId) : null;
        var group = D365PastoralGroupAuthority.ReadGroup(service, lookup, binding.Church, ct);
        return new CheckInMember(new AttendanceScope(deployment.OrganizationId, binding.Church), binding.Contact, group);
    }

    /// <summary>聯結欄位須符合別名、原實體及欄名，以避免誤採其他資料列的值。</summary>
    private static object? Alias(Entity row, string alias, string entity, string field) =>
        row.GetAttributeValue<AliasedValue>(alias + "." + field) is { } value &&
        value.EntityLogicalName == entity && value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>交既有診斷的固定錯誤，不包含 LINE 主體、其他教會或 CRM 主鍵。</summary>
    private static InvalidOperationException InvalidBinding() => new("出席事件的有效會友或頻道投影不唯一。");

    /// <summary>當次候選的純資料庫識別。小組未通過牧養權威查證前只代表待驗 Lookup。</summary>
    private readonly record struct MemberBinding(Guid Contact, Guid Church, Guid Channel, Guid? Group);
}
