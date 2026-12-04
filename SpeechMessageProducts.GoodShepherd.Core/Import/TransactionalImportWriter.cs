/*
檔案整體說明
目的與定位：G1-8 的 Dataverse 會友匯入實作。由已驗證權限的主機或彩排入口同步借用目標組織 SDK。
主要流程：驗格式、驗操作人歸屬、核對同教會會友及牧養參照。確認以單一 ExecuteTransaction 寫入完成批次、
會友新增及帶原始 RowVersion 的既有小組欄位更新。新批次以租戶、類型與 SHA-256 唯一鍵擋並行重送。
使用邊界與維護：SDK 權威讀回須精確符合伺服器提供的教會及正式 ID。會友資料與建立候選限當次同步操作，
無跨使用者或租戶快取、原檔儲存、背景工作或自行建立的連線。呼叫端擁有逾時及連線釋放。
取消在 SDK 入場前檢查，已入場交易須等返回；原始失敗向主機傳遞，僅在明確唯一鍵衝突後讀回同檔完成批次。
驗證：合成 SDK 驗證原子交易、惡意跨租戶回應及重送，實機另驗交易限制與清理。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>無狀態的會友匯入核心，將業務資料與完成批次綁在同一個交易。</summary>
public sealed class TransactionalImportWriter : IImportEngine
{
    private const string Job = "new_importjob";
    private const string Parent = "parentcustomerid";
    private const string Group = "new_cell_list_contact";
    private const int MemberChoice = 100000000;
    private const int CompletedChoice = 100000003;
    private const int DuplicateAlternateKey = unchecked((int)0x80060892);
    private const int CandidatePageLimit = 5000;
    private readonly int rowLimit;

    /// <summary>以主機配置的正整數限制 CSV 資料列。預覽與確認共用相同限制。</summary>
    public TransactionalImportWriter(int rowLimit = MemberImportTemplate.DefaultRowLimit)
    {
#if NETFRAMEWORK
        if (rowLimit < 1) throw new ArgumentOutOfRangeException(nameof(rowLimit));
#else
        ArgumentOutOfRangeException.ThrowIfLessThan(rowLimit, 1);
#endif
        this.rowLimit = rowLimit;
    }

    /// <summary>只讀權威資料並回傳純值摘要，不交付候選個資。</summary>
    public ImportPreview Preview(IOrganizationService service, Guid tenant, Guid actor, byte[] file, CancellationToken ct = default)
    {
        var preview = ImportValidator.Validate(file, rowLimit, ct);
        if (!preview.IsValid) return preview;
        RequireActor(service, tenant, actor, ct);
        return Prepare(service, tenant, preview, ct, out _).Detach();
    }

    /// <summary>以同一檔案的經核對摘要建立單次交易，重送先讀取相同租戶的完成批次。</summary>
    public ImportSummary Confirm(IOrganizationService service, Guid tenant, Guid actor, byte[] file,
        string expectedSha256, CancellationToken ct = default)
    {
        var preview = ImportValidator.Validate(file, rowLimit, ct);
        if (!preview.IsValid) return ImportSummary.Reject(preview);
        if (!string.Equals(expectedSha256, preview.FileSha256, StringComparison.Ordinal))
            return ImportSummary.Reject(ImportPreview.Rejected(preview.FileSha256, 0, "preview-hash-mismatch"));

        RequireActor(service, tenant, actor, ct);
        var recorded = ReadCompleted(service, tenant, preview, ct);
        if (recorded is not null) return recorded;

        var accepted = Prepare(service, tenant, preview, ct, out var changes);
        if (!accepted.IsValid) return ImportSummary.Reject(accepted);

        var created = changes.Count(change => change is CreateRequest);
        var updated = changes.Count - created;
        var result = new ImportSummary(Guid.NewGuid(), preview.FileSha256, created, updated,
            preview.AcceptedCount - changes.Count, false, Array.Empty<ImportIssue>());
        var job = new Entity(Job, result.JobId)
        {
            ["new_name"] = "會友匯入",
            ["new_tenantid"] = new EntityReference("account", tenant),
            ["new_importtype"] = new OptionSetValue(MemberChoice),
            ["new_filehash"] = result.FileSha256,
            ["new_rowcount"] = preview.AcceptedCount,
            ["new_errorcount"] = 0,
            ["new_jobstatus"] = new OptionSetValue(CompletedChoice),
            ["new_summary"] = result.EncodeCounts(),
            ["new_requestedbycontactid"] = new EntityReference("contact", actor),
            ["new_completedon"] = DateTime.UtcNow
        };
        var requests = new OrganizationRequestCollection { new CreateRequest { Target = job } };
        foreach (var change in changes) requests.Add(change);

        ct.ThrowIfCancellationRequested();
        try
        {
            if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                is not ExecuteTransactionResponse)
                throw new InvalidOperationException("Member import transaction response is unavailable.");
            return result;
        }
        catch (FaultException failure) when (IsJobConflict(failure))
        {
            var winner = ReadCompleted(service, tenant, preview, ct);
            if (winner is not null) return winner;
            throw;
        }
    }

    /// <summary>確認教會及操作人非空。即使呼叫端已授權，借來的 SDK 仍要驗本人 Contact 的教會關聯。</summary>
    private static void RequireActor(IOrganizationService service, Guid tenant, Guid actor, CancellationToken ct)
    {
        if (tenant == Guid.Empty || actor == Guid.Empty)
            throw new InvalidOperationException("Member import requires a validated tenant and actor.");
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", actor, new ColumnSet(Parent));
        ct.ThrowIfCancellationRequested();
        if (contact?.LogicalName != "contact" || contact.Id != actor || !IsTenant(contact.GetAttributeValue<EntityReference>(Parent), tenant))
            throw new InvalidOperationException("Member import actor is outside the tenant.");
    }

    /// <summary>以替代鍵欄位讀回已完成批次，任何重複或未完成狀態都關閉寫入路徑。</summary>
    private static ImportSummary? ReadCompleted(IOrganizationService service, Guid tenant, ImportPreview preview, CancellationToken ct)
    {
        var query = new QueryExpression(Job) { TopCount = 2, ColumnSet = new ColumnSet(
            "new_tenantid", "new_importtype", "new_filehash", "new_jobstatus", "new_rowcount", "new_errorcount", "new_summary") };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_importtype", ConditionOperator.Equal, MemberChoice);
        query.Criteria.AddCondition("new_filehash", ConditionOperator.Equal, preview.FileSha256);

        var rows = Read(service, query, ct);
        if (rows.Count == 0) return null;
        if (rows.Count != 1 || rows[0] is not { Id: var id, LogicalName: Job } job || id == Guid.Empty ||
            !IsTenant(job.GetAttributeValue<EntityReference>("new_tenantid"), tenant) ||
            job.GetAttributeValue<OptionSetValue>("new_importtype")?.Value != MemberChoice ||
            job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != CompletedChoice ||
            !string.Equals(job.GetAttributeValue<string>("new_filehash"), preview.FileSha256, StringComparison.Ordinal) ||
            job.GetAttributeValue<int?>("new_errorcount") != 0 ||
            job.GetAttributeValue<int?>("new_rowcount") != preview.AcceptedCount)
            throw new InvalidOperationException("Member import job identity or state is inconsistent.");

        return ImportSummary.Replay(id, preview.FileSha256, preview.AcceptedCount, job.GetAttributeValue<string>("new_summary"));
    }

    /// <summary>逐列驗證候選、歸屬及正式身分。唯一符合的既有會友只更新明確給定的小組。</summary>
    private static ImportPreview Prepare(IOrganizationService service, Guid tenant, ImportPreview preview, CancellationToken ct,
        out List<OrganizationRequest> changes)
    {
        changes = new List<OrganizationRequest>();
        var groups = new Dictionary<string, EntityReference>(StringComparer.Ordinal);
        var memberIndex = ReadMembers(service, tenant, preview, ct);
        var targetIds = new HashSet<Guid>();
        foreach (var row in preview.Rows)
        {
            ct.ThrowIfCancellationRequested();
            EntityReference? group = null;
            if (row.PastoralCode.Length > 0 && !groups.TryGetValue(row.PastoralCode, out group))
            {
                group = ReadGroup(service, tenant, row.PastoralCode, ct);
                if (group is null) return ImportPreview.Rejected(preview.FileSha256, row.Line, "invalid-pastoral-reference");
                groups.Add(row.PastoralCode, group);
            }

            if (!memberIndex.TryGetValue((row.Name, row.Phone), out var matches))
            {
                var target = new Entity("contact", Guid.NewGuid())
                {
                    ["lastname"] = row.Name,
                    ["mobilephone"] = row.Phone,
                    [Parent] = new EntityReference("account", tenant)
                };
                if (group is not null) target[Group] = group;
                changes.Add(new CreateRequest { Target = target });
                continue;
            }

            if (matches.Count != 1 || !targetIds.Add(matches[0].Id))
                return ImportPreview.Rejected(preview.FileSha256, row.Line, "ambiguous-member");

            var contact = matches[0];
            if (group is null || SameReference(contact.GetAttributeValue<EntityReference>(Group), group)) continue;
            if (string.IsNullOrWhiteSpace(contact.RowVersion))
                return ImportPreview.Rejected(preview.FileSha256, row.Line, "member-version-missing");

            var patch = new Entity("contact", contact.Id) { RowVersion = contact.RowVersion, [Group] = group };
            changes.Add(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }
        return preview;
    }

    /// <summary>批次讀取同教會的候選姓名，按正規化電話組索引，保留相同姓名但不同正式身分的資料。</summary>
    private static Dictionary<(string Name, string Phone), List<Entity>> ReadMembers(IOrganizationService service, Guid tenant,
        ImportPreview preview, CancellationToken ct)
    {
        var names = preview.Rows.Select(row => row.Name).Distinct(StringComparer.Ordinal).ToArray();
        var keys = new HashSet<(string Name, string Phone)>(preview.Rows.Select(row => (row.Name, row.Phone)));
        var result = new Dictionary<(string Name, string Phone), List<Entity>>();
        var identities = new HashSet<Guid>();
        const int namesPerQuery = 100;
        for (var start = 0; start < names.Length; start += namesPerQuery)
        {
            var query = new QueryExpression("contact")
            {
                ColumnSet = new ColumnSet("fullname", "mobilephone", Parent, Group, "versionnumber"),
                PageInfo = new PagingInfo { Count = CandidatePageLimit, PageNumber = 1 }
            };
            var batch = names.Skip(start).Take(namesPerQuery).Cast<object>().ToArray();
            query.Criteria.AddCondition(Parent, ConditionOperator.Equal, tenant);
            query.Criteria.AddCondition("fullname", ConditionOperator.In, batch);
            foreach (var contact in Read(service, query, ct))
            {
                if (contact.LogicalName != "contact" || contact.Id == Guid.Empty ||
                    !IsTenant(contact.GetAttributeValue<EntityReference>(Parent), tenant))
                    throw new InvalidOperationException("Member import contact is outside the tenant.");

                var name = contact.GetAttributeValue<string>("fullname")?.Trim();
                var phone = ImportValidator.NormalizePhone(contact.GetAttributeValue<string>("mobilephone") ?? string.Empty);
                if (name is null || phone is null || !keys.Contains((name, phone))) continue;
                if (!identities.Add(contact.Id))
                    throw new InvalidOperationException("Member import contact identity was repeated.");
                if (!result.TryGetValue((name, phone), out var matches))
                    result.Add((name, phone), matches = new List<Entity>());
                matches.Add(contact);
            }
        }
        return result;
    }

    /// <summary>小組以 DB 正式 ID 及與教會節點的連結讀回，檔案代碼無法擴張教會範圍。</summary>
    private static EntityReference? ReadGroup(IOrganizationService service, Guid tenant, string code, CancellationToken ct)
    {
        var query = new QueryExpression("list") { TopCount = 2, ColumnSet = new ColumnSet("new_pastoralnodeid") };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var node = query.AddLink("new_pastoralnode", "new_pastoralnodeid", "new_pastoralnodeid", JoinOperator.Inner);
        node.EntityAlias = "node";
        node.Columns = new ColumnSet("new_tenantid", "new_code", "new_pastoralnodeid");
        node.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        node.LinkCriteria.AddCondition("new_code", ConditionOperator.Equal, code);
        node.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, 100000001);

        var matches = Read(service, query, ct);
        if (matches.Count != 1 || matches[0] is not { Id: var id, LogicalName: "list" } group ||
            id == Guid.Empty || group.GetAttributeValue<EntityReference>("new_pastoralnodeid") is not
                { LogicalName: "new_pastoralnode", Id: var nodeId } || nodeId == Guid.Empty ||
            !Equals(group.GetAttributeValue<AliasedValue>("node.new_pastoralnodeid")?.Value, nodeId) ||
            group.GetAttributeValue<AliasedValue>("node.new_tenantid")?.Value is not EntityReference reference ||
            !IsTenant(reference, tenant) ||
            !string.Equals(group.GetAttributeValue<AliasedValue>("node.new_code")?.Value as string, code, StringComparison.Ordinal))
            return null;
        return group.ToEntityReference();
    }

    /// <summary>每次唯讀查詢設有固定預算。超出時拒絕整批，避免根據不完整候選寫入。</summary>
    private static DataCollection<Entity> Read(IOrganizationService service, QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > (query.TopCount ?? CandidatePageLimit))
            throw new InvalidOperationException("Member import query exceeds its bounded result.");
        return result.Entities;
    }

    /// <summary>唯一鍵衝突只接受交易第一筆的完成批次，禁止掩蓋會友寫入失敗。</summary>
    private static bool IsJobConflict(FaultException failure)
    {
        var detail = failure switch
        {
            FaultException<ExecuteTransactionFault> direct => direct.Detail,
            FaultException<OrganizationServiceFault> organization => organization.Detail,
            _ => null
        };
        return detail is ExecuteTransactionFault { FaultedRequestIndex: 0 } &&
            (detail.ErrorCode == DuplicateAlternateKey || detail.InnerFault?.ErrorCode == DuplicateAlternateKey);
    }

    /// <summary>租戶比對同時驗正式實體和 ID，拒絕以其他 lookup 型別替代 account。</summary>
    private static bool IsTenant(EntityReference? reference, Guid tenant) =>
        reference is { LogicalName: "account" } && reference.Id == tenant;

    /// <summary>正式小組等值時保留既有會友版本，不發出多餘的更新。</summary>
    private static bool SameReference(EntityReference? left, EntityReference right) =>
        left is not null && left.Id == right.Id && string.Equals(left.LogicalName, right.LogicalName, StringComparison.Ordinal);
}
