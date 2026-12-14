/*
檔案整體說明
目的與定位：G1-9 的 D365 佈告唯讀來源，使用固定 GoodShepherd2 組織和已驗會友範圍。
主要功能與流程：借用既有組織租約，於同一租約重驗正式會友與測試教會，再以教會、啟用、
發布時間、期限與受眾下推查詢。回應先逐列檢查身份與時間，交給 Core 驗重及挑選最新五則。全文只由同範圍和正式佈告主鍵取得。
使用邊界與維護：呼叫端須先驗事件或 LIFF 身分、正式 Channel 所屬以及受眾資格。本檔不以
部署選項或請求自報範圍取代外層授權。只借當次同步 SDK 租約，取消時完整等候 SDK 並歸還；
超量、異範圍或歧義拒絕整批，不寫 D365 或保留跨請求狀態。合成測試以嚴格 SDK 替身驗證，
營運盤點要求指定主鍵存在，僅回傳全教會受眾筆數，與會友查詢共用發布期間及歸屬驗證。管理交易沿用會友及測試教會檢查；正式讀回另走 G1-9 驗收。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>在已授權會友範圍內讀取權威佈告摘要及全文；只返回與 SDK 資源分離的純值。</summary>
internal sealed class D365BulletinReader(IDataverseConnectionManager manager, Guid organization)
{
    private const string EntityName = "new_bulletin";
    private const int Yes = 100000001;

    /// <summary>使用已認證的伺服器會友範圍讀最新佈告，租約歸還成功後才回傳快照。</summary>
    internal IReadOnlyList<BulletinRow> ReadLatest(BulletinViewer viewer, DateTimeOffset asOf, CancellationToken ct)
    {
        ValidateViewer(viewer, ct);

        return GoodShepherd2SchedulingCrmLease.Execute(manager, organization,
            service => ReadLatest(service, viewer, asOf, ct), ct);
    }

    /// <summary>依已驗身份及指定主鍵取一筆可見全文。不存在或當前受眾不符時回相同空值。</summary>
    internal BulletinDetail? ReadDetail(BulletinViewer viewer, Guid bulletinId, DateTimeOffset asOf, CancellationToken ct)
    {
        ValidateViewer(viewer, ct);
        if (bulletinId == Guid.Empty)
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute<BulletinDetail?>(manager, organization, service =>
        {
            VerifyChurchMember(service, viewer.ChurchId, viewer.ContactId, ct);
            var query = BuildQuery(viewer, asOf.UtcDateTime);
            query.TopCount = 2;
            query.Criteria.AddCondition("new_bulletinid", ConditionOperator.Equal, bulletinId);
            query.ColumnSet.AddColumn("new_body");
            var result = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (result is null || result.MoreRecords || result.Entities.Count > 1)
                throw InvalidScope();
            if (result.Entities.Count == 0)
                return null;

            var source = result.Entities[0];
            var row = Project(source, viewer.ChurchId, asOf);
            if (row.Id != bulletinId)
                throw InvalidScope();
            if (AudienceFilter.Latest([row], viewer, asOf, cancellationToken: ct).Count == 0)
                return null;

            var body = source.GetAttributeValue<string>("new_body");
            if (body is { Length: > 4000 })
                throw InvalidScope();
            return new BulletinDetail(row.Id, row.Title, body);
        }, ct);
    }

    /// <summary>租約建立前拒絕缺少正式部署或會友範圍的呼叫。</summary>
    private void ValidateViewer(BulletinViewer viewer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organization == Guid.Empty || viewer.ChurchId == Guid.Empty || viewer.ContactId == Guid.Empty)
            throw InvalidScope();
    }

    /// <summary>從同一組織租約重驗有效會友、教會、測試旗標及產品；不信任請求提供的範圍。</summary>
    internal static void VerifyChurchMember(IOrganizationService service, Guid churchId, Guid contactId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", contactId, new ColumnSet("statecode", "parentcustomerid"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var memberChurch } ||
            memberChurch != churchId)
            throw InvalidScope();

        var account = service.Retrieve("account", churchId,
            new ColumnSet("new_istenant", "new_istesttenant", "new_product", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != churchId ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name)
            throw InvalidScope();
    }

    /// <summary>同一次租約內重驗資料範圍、查詢、逐筆映射及組成完整結果。</summary>
    internal static IReadOnlyList<BulletinRow> ReadLatest(IOrganizationService service, BulletinViewer viewer,
        DateTimeOffset asOf, CancellationToken ct)
    {
        VerifyChurchMember(service, viewer.ChurchId, viewer.ContactId, ct);

        var result = service.RetrieveMultiple(BuildQuery(viewer, asOf.UtcDateTime));
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > AudienceFilter.MaximumCandidates)
            throw new InvalidOperationException("D365 未回傳完整而有界的佈告批次。");

        var rows = new List<BulletinRow>(result.Entities.Count);
        foreach (var row in result.Entities)
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(Project(row, viewer.ChurchId, asOf));
        }
        return AudienceFilter.Latest(rows, viewer, asOf, cancellationToken: ct);
    }

    /// <summary>在已驗組織租約與測試教會內盤點全教會公告。只取公開受眾，拒絕截斷、重複及異範圍資料，指定主鍵缺席則拒絕回傳。</summary>
    internal static int CountPublishedForEveryone(IOrganizationService service, Guid church, DateTime now, Guid requiredId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (church == Guid.Empty || now.Kind != DateTimeKind.Utc)
            throw InvalidScope();
        var result = service.RetrieveMultiple(BuildQuery(church, false, false, null, now));
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > AudienceFilter.MaximumCandidates)
            throw InvalidScope();
        var ids = new HashSet<Guid>();
        foreach (var entity in result.Entities)
        {
            ct.ThrowIfCancellationRequested();
            var row = Project(entity, church, now);
            if (row.Audience != BulletinAudience.Everyone || !ids.Add(row.Id))
                throw InvalidScope();
        }
        if (!ids.Contains(requiredId))
            throw InvalidScope();
        return ids.Count;
    }

    /// <summary>只將本次已驗會友的角色及小組交給共用查詢。</summary>
    private static QueryExpression BuildQuery(BulletinViewer viewer, DateTime now) =>
        BuildQuery(viewer.ChurchId, viewer.IsCoworker, viewer.IsGroupLeader, viewer.GroupId, now);

    /// <summary>使用固定正式欄位，於 D365 先限制歸屬、發布期間與可見對象。</summary>
    private static QueryExpression BuildQuery(Guid church, bool coworker, bool leader, Guid? groupId, DateTime now)
    {
        var query = new QueryExpression(EntityName)
        {
            TopCount = AudienceFilter.MaximumCandidates + 1,
            ColumnSet = new ColumnSet("new_tenantid", "new_name", "new_audience", "new_audiencelistid",
                "new_publishon", "new_expireson", "new_bulletinstatus", "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_bulletinstatus", ConditionOperator.Equal, (int)BulletinStatus.Published);
        query.Criteria.AddCondition("new_publishon", ConditionOperator.LessEqual, now);
        var expiry = query.Criteria.AddFilter(LogicalOperator.Or);
        expiry.AddCondition("new_expireson", ConditionOperator.Null);
        expiry.AddCondition("new_expireson", ConditionOperator.GreaterThan, now);

        var audience = query.Criteria.AddFilter(LogicalOperator.Or);
        var roles = new List<object> { (int)BulletinAudience.Everyone };
        if (coworker)
            roles.Add((int)BulletinAudience.Coworkers);
        if (leader)
            roles.Add((int)BulletinAudience.GroupLeaders);
        var open = audience.AddFilter(LogicalOperator.And);
        open.AddCondition("new_audience", ConditionOperator.In, roles.ToArray());
        open.AddCondition("new_audiencelistid", ConditionOperator.Null);
        if (groupId is { } group && group != Guid.Empty)
        {
            var membership = audience.AddFilter(LogicalOperator.And);
            membership.AddCondition("new_audience", ConditionOperator.Equal, (int)BulletinAudience.Group);
            membership.AddCondition("new_audiencelistid", ConditionOperator.Equal, group);
        }
        return query;
    }

    /// <summary>驗證 SDK 交付的正式資料形狀，拒絕異教會、無效身分及無法證明時間的列。</summary>
    private static BulletinRow Project(Entity row, Guid churchId, DateTimeOffset asOf)
    {
        if (row is not { LogicalName: EntityName } || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != churchId || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<OptionSetValue>("new_bulletinstatus")?.Value != (int)BulletinStatus.Published ||
            row.GetAttributeValue<OptionSetValue>("new_audience") is not { Value: var audience } ||
            !Enum.IsDefined((BulletinAudience)audience) ||
            row.GetAttributeValue<string>("new_name") is not { Length: >= 1 and <= 100 } title ||
            string.IsNullOrWhiteSpace(title) ||
            row.GetAttributeValue<DateTime?>("new_publishon") is not { Kind: DateTimeKind.Utc } published ||
            published > asOf.UtcDateTime)
            throw InvalidScope();

        var expires = row.GetAttributeValue<DateTime?>("new_expireson");
        if (expires is { } end && (end.Kind != DateTimeKind.Utc || end <= asOf.UtcDateTime))
            throw InvalidScope();
        var group = row.GetAttributeValue<EntityReference>("new_audiencelistid");
        if (group is not null && (group.LogicalName != "list" || group.Id == Guid.Empty) ||
            (audience == (int)BulletinAudience.Group) != (group is not null))
            throw InvalidScope();

        return new BulletinRow(row.Id, churchId, title, BulletinStatus.Published, (BulletinAudience)audience,
            group?.Id, published, expires);
    }

    /// <summary>固定診斷不帶佈告內容、資料列、教會名稱或私人識別。</summary>
    private static InvalidOperationException InvalidScope() => new("D365 佈告的正式範圍或資料形狀不符。");
}

/// <summary>同一次授權與正式主鍵查詢返回的單筆純值全文。</summary>
/// <param name="Id">佈告的正式主鍵。</param>
/// <param name="Title">伺服器保存的已發布標題。</param>
/// <param name="Body">可選的已發布原文，只供該會友的當次顯示。</param>
internal sealed record BulletinDetail(Guid Id, string Title, string? Body)
{
    /// <summary>固定診斷名稱，避免一般插值輸出公告正文或正式主鍵。</summary>
    public override string ToString() => nameof(BulletinDetail);
}
