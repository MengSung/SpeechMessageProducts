/*
檔案整體說明
目的與定位：為 G1-9 LIFF 公告建立可供讀取器消費的當次受眾。沿用 F6 交付的已驗會友、
固定產品組織租約、F3 配發、F8 現行角色與 G1-8 匯入使用的正式小組 Lookup。
主要功能與流程：先核對教會的有效名額及固定 Messaging Channel，再核對有效 Contact 與同教會小組。
小組需經啟用的 list 及牧養節點證明歸屬，發布也借用同一規則。同工只接受部署已指定且現在有效的 F8 角色。
小組長沿 C-038 的有效指派及兩種帶領 Lookup。無有效配發或 Contact 不交付會友範圍。
使用邊界與維護：F6 actor 只供當次作業，不保留跨請求快取。部署角色代碼只代表分類映射，每筆指派
仍以同一 SDK 租約的當下資料為準。角色、他教會資料、LIFF token 及 SDK 物件不進回應或診斷。
取消時等待既有同步 SDK 返回，租約經單一擁有者在返回前歸還，真實故障交共用診斷。
合成測試核對來源不符、停用與查詢歸還，正式 T01 資料權限另驗。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>以既有 F6、F3、F8 及小組資料建立同組織會友受眾，只在當次操作持有資料。</summary>
internal sealed class D365BulletinViewerSource(IDataverseConnectionManager manager, MenuJobChannelAuthority channels,
    SchedulingOptions deployment, LiffOptions liff, string? coworkerRole, string? leaderRole) : IBulletinViewerSource
{
    /// <summary>由固定部署借用唯一當次 SDK 租約。缺少部署或有效權威範圍時回空。</summary>
    public ValueTask<BulletinViewer?> ResolveAsync(LiffActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        if (!liff.IsConfigured || deployment.Product != GoodShepherd2Product.Name)
            return ValueTask.FromResult<BulletinViewer?>(null);

        var result = GoodShepherd2SchedulingCrmLease.Execute<BulletinViewer?>(manager, deployment.OrganizationId,
            service => ReadVerifiedMember(service, actor, cancellationToken), cancellationToken);
        return ValueTask.FromResult(result);
    }

    /// <summary>從同一已驗組織租約重驗有效配發、會友與角色。呼叫端須先證明原 LIFF 或簽章事件的正式會友範圍。</summary>
    internal BulletinViewer? ReadVerifiedMember(IOrganizationService service, LiffActor actor, CancellationToken ct,
        Guid? expectedChannel = null)
    {
        if (channels.ReadCurrent(service, actor.TenantId, ct) is not { } assigned ||
            assigned.MessagingKey != liff.MessagingChannelKey || expectedChannel is { } id && assigned.Id != id)
            return null;

        var contact = service.Retrieve("contact", actor.ContactId,
            new ColumnSet("statecode", "parentcustomerid", "new_cell_list_contact"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
            church != actor.TenantId)
            return null;

        var group = ReadGroup(service, contact.GetAttributeValue<EntityReference>("new_cell_list_contact"), church, ct);
        var roles = D365RoleDirectory.ReadActiveRoleCodes(service, new Actor(actor.ContactId, church, deployment.Product), ct);
        var coworker = coworkerRole is not null && roles.Contains(coworkerRole, StringComparer.OrdinalIgnoreCase);
        var leader = leaderRole is not null && roles.Contains(leaderRole, StringComparer.OrdinalIgnoreCase) &&
            MenuGroupLeadership.Read(service, church, actor.ContactId, true, ct);
        return new BulletinViewer(church, actor.ContactId, coworker, leader, group);
    }

    /// <summary>只以原會友的正式小組 Lookup 授權指定小組，啟用名單及節點歸屬缺一時不加資格。</summary>
    internal static Guid? ReadGroup(IOrganizationService service, EntityReference? reference, Guid church, CancellationToken ct)
    {
        if (reference is not { LogicalName: "list", Id: var groupId } || groupId == Guid.Empty)
            return null;

        var group = service.Retrieve("list", groupId, new ColumnSet("statecode", "new_pastoralnodeid"));
        ct.ThrowIfCancellationRequested();
        if (group is not { LogicalName: "list" } || group.Id != groupId ||
            group.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            group.GetAttributeValue<EntityReference>("new_pastoralnodeid") is not { LogicalName: "new_pastoralnode", Id: var nodeId } ||
            nodeId == Guid.Empty)
            return null;

        var node = service.Retrieve("new_pastoralnode", nodeId, new ColumnSet("statecode", "new_isactive", "new_tenantid"));
        ct.ThrowIfCancellationRequested();
        return node is { LogicalName: "new_pastoralnode" } && node.Id == nodeId &&
            node.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
            node.GetAttributeValue<OptionSetValue>("new_isactive") is { Value: 100000001 } &&
            node.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var owner } &&
            owner == church ? groupId : null;
    }
}
