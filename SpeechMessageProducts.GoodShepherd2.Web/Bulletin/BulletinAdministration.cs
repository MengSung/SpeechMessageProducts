/*
檔案整體說明
目的與定位：G1-9 管理中心的公告草稿建立、發布與下架服務，將 Core 狀態規則接到既有 F8 和 D365 SDK 交易。
主要功能與流程：從當次已驗 LIFF actor 取得教會與會友，先重驗 F8 教會級 Create 或 Update；用固定組織租約讀回同教會
公告和已發布索引。以正式替代鍵建立草稿，或以原列版本更新原單。同一交易只附狀態、操作者與伺服器作業的 F8 稽核。原事件重送時以
原稽核、公告、前後狀態或草稿原始輸入比對回讀，不再寫入。指定小組公告建立及發布前重驗正式小組歸屬。
使用邊界與維護：管理路由從已驗教會的原票證還原事件及預期列版本，核發及提交都由本服務重驗教會級 F8。
只借用當次 SDK，取消須等待同步傳輸而後歸還；未知結果保留原始故障與原操作，沒有內部重送或背景工作。
過期後的唯讀對帳驗證同次操作者及正式稽核與公告，查無或欄位衝突時不產生任何交易。
無公告文字、機密或跨請求狀態寫入稽核或診斷。合成測試核對權限、RowVersion、交易成員與原事件讀回。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>以即時 F8 教會權限、正式公告鍵或列版本與同交易稽核，提交已授權的單次更改。</summary>
internal sealed partial class BulletinAdministration(IAccessPolicy access, IDataverseConnectionManager manager,
    TimeProvider clock, Guid organization)
{
    private const string EntityName = "new_bulletin";
    private const string AuditName = "new_auditentry";
    private const string StatusField = "new_bulletinstatus";

    /// <summary>同一教會級權限入口供清單、核發與提交使用。每次問 F8，原票證及 LIFF 角色快照都不代替當下決策。</summary>
    internal async Task<Actor> AuthorizeOperationAsync(LiffActor liff, AccessOperation operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(liff);
        if (organization == Guid.Empty || operation is not (AccessOperation.Create or AccessOperation.Update or AccessOperation.Read))
            throw InvalidState();
        ct.ThrowIfCancellationRequested();
        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        var decision = await access.AuthorizeAsync(actor, EntityName, operation,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (decision is not { Allowed: true, Scope: ScopeLevel.Tenant })
            throw new UnauthorizedAccessException("公告管理需要對應的教會級權限。");
        return actor;
    }

    /// <summary>以當次驗證的 LIFF actor 及伺服器原事件發布或下架。已提交的原事件只讀回正式列。</summary>
    internal async Task<BulletinRow> ChangeStatusAsync(LiffActor liff, Guid id, Guid operation,
        BulletinStatus desired, string expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(liff);
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operation, Guid.Empty);
        if (organization == Guid.Empty)
            throw InvalidState();
        if (desired is not (BulletinStatus.Published or BulletinStatus.Withdrawn) || !IsVersion(expectedVersion))
            throw new ArgumentException("公告狀態命令或列版本無效。");

        var actor = await AuthorizeOperationAsync(liff, AccessOperation.Update, ct).ConfigureAwait(false);

        var now = clock.GetUtcNow();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organization,
            service => Change(service, actor, id, operation, desired, expectedVersion, now, ct), ct);
    }

    /// <summary>
    /// 以當次驗證的 LIFF actor 及伺服器原事件建立草稿。上游須先核對原事件屬於當次操作者與教會；
    /// 同事件只讀回正式列。有並行競爭或回覆遺失時保留原事件，呼叫端可沿原事件再查。
    /// </summary>
    internal async Task<BulletinRow> CreateDraftAsync(LiffActor liff, Guid operation, string title, string? body,
        BulletinAudience audience, Guid? groupId, CancellationToken ct, DateTimeOffset? expiresAt = null)
    {
        ArgumentNullException.ThrowIfNull(liff);
        ArgumentOutOfRangeException.ThrowIfEqual(operation, Guid.Empty);
        if (organization == Guid.Empty)
            throw InvalidState();

        var actor = await AuthorizeOperationAsync(liff, AccessOperation.Create, ct).ConfigureAwait(false);

        // 可選全文的空字串依 Dataverse 空值儲存，其他文字保持原樣。時間採已發布欄位的 UTC 整秒精度。
        var now = clock.GetUtcNow();
        var expiry = expiresAt is { } end ? (DateTimeOffset?)WholeSecond(end) : null;
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organization,
            service => Create(service, actor, operation, title, body is "" ? null : body, audience, groupId, now, expiry, ct), ct);
    }

    /// <summary>
    /// 在固定組織的單次租約驗證受眾及前次提交。只在兩個原鍵都空白時嘗試交易；
    /// 兩個 Active 鍵保護跨程序競爭，取得確定結果前不在服務內重送。
    /// </summary>
    private static BulletinRow Create(IOrganizationService service, Actor actor, Guid operation, string title, string? body,
        BulletinAudience audience, Guid? groupId, DateTimeOffset now, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        VerifyWriteScope(service, actor, requireConcurrency: false, ct);
        BulletinGroup? group = null;
        if (groupId is { } selected)
        {
            if (selected == Guid.Empty ||
                D365PastoralGroupAuthority.ReadGroup(service, new EntityReference("list", selected), actor.TenantId, ct) != selected)
                throw new BulletinWriteConflictException();
            group = new BulletinGroup(actor.TenantId, selected);
        }

        var draft = BulletinService.PrepareDraft(actor.TenantId, operation, title, body, audience, group);
        if (ReadCommittedDraft(service, actor, draft, operation, expiresAt, ct) is { } committed)
            return committed;

        if (expiresAt <= now)
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "新公告的到期時間須晚於當下。");

        // 由伺服器預留主鍵供同一交易的稽核引用。競爭時以教會與固定代碼、事件唯一鍵讓整筆回復。
        var target = new Entity(EntityName, Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", draft.ChurchId),
            ["new_code"] = draft.Code,
            ["new_name"] = draft.Title,
            ["new_body"] = draft.Body,
            ["new_audience"] = new OptionSetValue((int)draft.Audience),
            ["new_audiencelistid"] = draft.GroupId is { } id ? new EntityReference("list", id) : null,
            ["new_expireson"] = expiresAt?.UtcDateTime,
            [StatusField] = new OptionSetValue((int)BulletinStatus.Draft)
        };
        var receipt = SettingsAuditWriter.PrepareBulletinStatus(actor, operation, now, target.Id, null, StatusText(BulletinStatus.Draft));
        Commit(service, new CreateRequest { Target = target }, receipt, ct);
        return new BulletinRow(target.Id, draft.ChurchId, draft.Title, BulletinStatus.Draft,
            draft.Audience, draft.GroupId, null, expiresAt);
    }

    /// <summary>查同一原事件而保持唯讀。缺少決定性稽核時只回未確認，不推定原寫入已失敗。</summary>
    internal async Task<BulletinRow?> ReconcileAsync(LiffActor liff, BulletinAdminCommand command, Guid operation, CancellationToken ct)
    {
        var actor = await AuthorizeOperationAsync(liff, command.RequiredPermission, ct).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute<BulletinRow?>(manager, organization, service =>
        {
            VerifyWriteScope(service, actor, requireConcurrency: false, ct);
            if (command.Action == "draft")
            {
                // 只比對原票證已綁定的群組 GUID 與正式列，群組後續調整不改寫原作業。
                BulletinGroup? group = command.GroupId is { } groupId ? new BulletinGroup(actor.TenantId, groupId) : null;
                var draft = BulletinService.PrepareDraft(actor.TenantId, operation, command.Title!,
                    command.Body is "" ? null : command.Body, command.Audience!.Value, group);
                return ReadCommittedDraft(service, actor, draft, operation,
                    command.ExpiresAt is { } end ? WholeSecond(end) : null, ct);
            }

            var eventKey = operation.ToString("D");
            var audit = ReadOriginalEvent(service, actor.TenantId, eventKey, ct);
            if (audit is null)
                return null;
            var desired = command.Action == "publish" ? BulletinStatus.Published : BulletinStatus.Withdrawn;
            var before = desired == BulletinStatus.Published ? BulletinStatus.Draft : BulletinStatus.Published;
            var (source, _) = ReadAnnouncement(service, actor.TenantId, command.Id!.Value, ct);
            var current = Project(source, actor.TenantId);
            VerifyCommittedEvent(audit, actor, current, eventKey, before, desired);
            return current;
        }, ct);
    }

    /// <summary>以唯一稽核及正式公告相互證明原草稿提交，單邊回執或不符欄位拒絕確認。</summary>
    private static BulletinRow? ReadCommittedDraft(IOrganizationService service, Actor actor, BulletinDraft draft,
        Guid operation, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        var eventKey = operation.ToString("D");
        var audit = ReadOriginalEvent(service, actor.TenantId, eventKey, ct);
        var source = ReadDraftByCode(service, draft, ct);
        if (audit is null && source is null)
            return null;
        if (source is null || audit is null ||
            !MatchesEventIdentity(audit, actor, source.Id, eventKey) ||
            audit.GetAttributeValue<string>("new_before") is not null ||
            audit.GetAttributeValue<string>("new_after") != StatusText(BulletinStatus.Draft) ||
            audit.GetAttributeValue<DateTime?>("new_at") is not { Kind: DateTimeKind.Utc } recorded)
            throw InvalidState();

        var current = Project(source, actor.TenantId);
        if (current.Title != draft.Title || current.Audience != draft.Audience || current.GroupId != draft.GroupId ||
            current.ExpiresAt != expiresAt || source.GetAttributeValue<string>("new_body") != draft.Body ||
            current.PublishedAt is { } published && published.UtcDateTime < recorded)
            throw InvalidState();
        return current;
    }

    /// <summary>以已驗教會及原操作的替代鍵讀取至多一筆，停用、異教會或格式不合都保留為衝突。</summary>
    private static Entity? ReadDraftByCode(IOrganizationService service, BulletinDraft draft, CancellationToken ct)
    {
        var query = new QueryExpression(EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_code", "new_name", "new_body", "new_audience",
                "new_audiencelistid", "new_publishon", "new_expireson", StatusField, "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, draft.ChurchId);
        query.Criteria.AddCondition("new_code", ConditionOperator.Equal, draft.Code);
        var row = ReadOptionalUnique(service, query, ct);
        if (row is not null && (row.LogicalName != EntityName || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != draft.ChurchId || row.GetAttributeValue<string>("new_code") != draft.Code ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 }))
            throw InvalidState();
        return row;
    }

    /// <summary>在原租約準備單次交易，真正成功或已證明的重送才返回。</summary>
    private static BulletinRow Change(IOrganizationService service, Actor actor, Guid id, Guid operation,
        BulletinStatus desired, string expectedVersion, DateTimeOffset now, CancellationToken ct)
    {
        VerifyWriteScope(service, actor, requireConcurrency: true, ct);

        var (source, version) = ReadAnnouncement(service, actor.TenantId, id, ct);
        var previous = Project(source, actor.TenantId);
        var eventKey = operation.ToString("D");
        var before = desired == BulletinStatus.Published ? BulletinStatus.Draft : BulletinStatus.Published;
        if (MatchesCommittedEvent(service, actor, previous, eventKey, before, desired, ct))
            return previous;
        if (version != expectedVersion || previous.Status != before)
            throw new BulletinWriteConflictException();

        if (desired == BulletinStatus.Published && previous.GroupId is { } group &&
            D365PastoralGroupAuthority.ReadGroup(service, new EntityReference("list", group), actor.TenantId, ct) != group)
            throw new BulletinWriteConflictException();

        var next = desired == BulletinStatus.Published
            ? BulletinService.Publish(actor.TenantId, previous, now)
            : BulletinService.Withdraw(actor.TenantId, previous);
        var at = WholeSecond(now);
        var target = new Entity(EntityName, id)
        {
            RowVersion = expectedVersion,
            [StatusField] = new OptionSetValue((int)next.Status)
        };
        // D365 以整秒讀回。期限仍由未截斷的 now 判定，避免在邊界發布已失效草稿。
        if (desired == BulletinStatus.Published)
        {
            target["new_publishon"] = at.UtcDateTime;
            next = next with { PublishedAt = at };
        }
        var update = new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        var audit = SettingsAuditWriter.PrepareBulletinStatus(actor, operation, at, id, StatusText(before), StatusText(desired));
        Commit(service, update, audit, ct);
        return next;
    }

    /// <summary>只從同教會正式公告欄讀取必要狀態。異範圍或非唯一結果不進入交易。</summary>
    private static (Entity Row, string Version) ReadAnnouncement(IOrganizationService service, Guid church, Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_name", "new_audience", "new_audiencelistid",
                "new_publishon", "new_expireson", StatusField, "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("new_bulletinid", ConditionOperator.Equal, id);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is { MoreRecords: false } && result.Entities.Count == 0)
            throw new BulletinWriteConflictException();
        if (result is null || result.MoreRecords || result.Entities.Count != 1 ||
            result.Entities[0] is not { } row || row.Id != id)
            throw InvalidState();
        return (row, VerifyAnnouncementRow(row, church));
    }

    /// <summary>使用原教會與原事件讀回唯一稽核。已發布後又下架仍返回權威現況，不重新發布。</summary>
    private static bool MatchesCommittedEvent(IOrganizationService service, Actor actor, BulletinRow current, string eventKey,
        BulletinStatus before, BulletinStatus desired, CancellationToken ct)
    {
        var row = ReadOriginalEvent(service, actor.TenantId, eventKey, ct);
        if (row is null)
            return false;

        VerifyCommittedEvent(row, actor, current, eventKey, before, desired);
        return true;
    }

    /// <summary>核對已提交狀態的原事件、操作者及原狀態轉換允許的目前資料。</summary>
    private static void VerifyCommittedEvent(Entity row, Actor actor, BulletinRow current, string eventKey,
        BulletinStatus before, BulletinStatus desired)
    {
        if (!MatchesEventIdentity(row, actor, current.Id, eventKey) ||
            row.GetAttributeValue<string>("new_before") != StatusText(before) ||
            row.GetAttributeValue<string>("new_after") != StatusText(desired) ||
            row.GetAttributeValue<DateTime?>("new_at") is not { Kind: DateTimeKind.Utc } recorded ||
            current.PublishedAt is not { } published || current.Status == BulletinStatus.Draft ||
            (desired == BulletinStatus.Published ? recorded != published.UtcDateTime :
                current.Status != BulletinStatus.Withdrawn || recorded < published.UtcDateTime))
            throw InvalidState();
    }

    /// <summary>核對既有測試會友與兩個唯一鍵。修改原公告另須證明列版本能力已啟用。</summary>
    private static void VerifyWriteScope(IOrganizationService service, Actor actor, bool requireConcurrency, CancellationToken ct)
    {
        D365BulletinReader.VerifyChurchMember(service, actor.TenantId, actor.ContactId, ct);
        D365TenantSettingsStore.VerifyPublishedKey(service, EntityName, "new_ak_bulletin", "new_code", requireConcurrency);
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, AuditName, "new_ak_auditevent", "new_eventid", requireConcurrency: false);
    }

    /// <summary>把公告和稽核交給同一 SDK 交易。呼叫方擁有租約並保留未知回覆供原事件讀回。</summary>
    private static void Commit(IOrganizationService service, OrganizationRequest mutation, CreateRequest audit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest
        {
            ReturnResponses = false, Requests = new OrganizationRequestCollection { mutation, audit }
        }) is not ExecuteTransactionResponse)
            throw InvalidState();
    }

    /// <summary>只讀同教會同伺服器原事件的稽核。授權、目標及實際狀態由不同業務操作再核對。</summary>
    private static Entity? ReadOriginalEvent(IOrganizationService service, Guid church, string eventKey, CancellationToken ct)
    {
        var query = new QueryExpression(AuditName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_entity", "new_recordid", "new_eventid", "new_tenantid", "new_actorcontactid",
                "new_field", "new_before", "new_after", "new_at")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventKey);
        return ReadOptionalUnique(service, query, ct);
    }

    /// <summary>只接受完整的零或一列，拒絕重複、分頁或不完整 SDK 回覆；取消之後捨棄已讀值。</summary>
    private static Entity? ReadOptionalUnique(IOrganizationService service, QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw InvalidState();
        return result.Entities.Count == 0 ? null : result.Entities[0] ?? throw InvalidState();
    }

    /// <summary>原稽核需精確對應正式公告、教會、操作者與伺服器事件，不能以同名或單一鍵認定。</summary>
    private static bool MatchesEventIdentity(Entity row, Actor actor, Guid id, string eventKey) =>
        row.LogicalName == AuditName && row.Id != Guid.Empty &&
        row.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var church } &&
        church == actor.TenantId &&
        row.GetAttributeValue<EntityReference>("new_actorcontactid") is { LogicalName: "contact", Id: var contact } &&
        contact == actor.ContactId &&
        row.GetAttributeValue<string>("new_eventid") == eventKey &&
        row.GetAttributeValue<string>("new_recordid") == id.ToString("D") &&
        row.GetAttributeValue<string>("new_entity") == EntityName && row.GetAttributeValue<string>("new_field") == StatusField;

    /// <summary>對齊 Dataverse 持久時間的整秒精度，跨時區輸入先換算為 UTC。</summary>
    private static DateTimeOffset WholeSecond(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    /// <summary>把正式狀態、範圍、有效時間及受眾投影為不引用 SDK 的純值。</summary>
    private static BulletinRow Project(Entity row, Guid church)
    {
        var publish = row.GetAttributeValue<DateTime?>("new_publishon");
        var expires = row.GetAttributeValue<DateTime?>("new_expireson");
        var group = row.GetAttributeValue<EntityReference>("new_audiencelistid");
        if (row.GetAttributeValue<string>("new_name") is not { Length: >= 1 and <= 100 } title ||
            string.IsNullOrWhiteSpace(title) ||
            row.GetAttributeValue<OptionSetValue>("new_audience") is not { Value: var audience } ||
            !Enum.IsDefined((BulletinAudience)audience) ||
            row.GetAttributeValue<OptionSetValue>(StatusField) is not { Value: var status } ||
            !Enum.IsDefined((BulletinStatus)status) ||
            publish is { Kind: not DateTimeKind.Utc } || expires is { Kind: not DateTimeKind.Utc } ||
            (status == (int)BulletinStatus.Draft) != (publish is null) ||
            group is not null && (group.LogicalName != "list" || group.Id == Guid.Empty) ||
            (audience == (int)BulletinAudience.Group) != (group is not null))
            throw InvalidState();
        return new BulletinRow(row.Id, church, title, (BulletinStatus)status,
            (BulletinAudience)audience, group?.Id, publish, expires);
    }

    /// <summary>Dataverse 列版本以原樣的正整數十進位字串進行條件比對。</summary>
    internal static bool IsVersion(string? value) => value is { Length: >= 1 and <= 20 } && value[0] != '0' &&
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    /// <summary>稽核固定使用已發布選項的十進位值，不依部署語系變動。</summary>
    private static string StatusText(BulletinStatus value) => ((int)value).ToString(CultureInfo.InvariantCulture);

    /// <summary>只回固定故障診斷，避免顯示公告內容、事件或會友／教會識別。</summary>
    private static InvalidOperationException InvalidState() => new("無法證明公告的原狀態、列版本或交易回執。");
}

/// <summary>目標不可讀或已變更時使用固定衝突結果，避免向管理者透露異教會公告是否存在。</summary>
internal sealed class BulletinWriteConflictException() : InvalidOperationException("公告狀態、版本或範圍已變更。");
