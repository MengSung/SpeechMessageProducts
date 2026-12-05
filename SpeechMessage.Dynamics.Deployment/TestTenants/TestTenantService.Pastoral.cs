/*
檔案整體說明
目的與定位：F12 的好牧人 M2 牧養資料清理。只有既有 F12 服務核對測試教會後才呼叫。
主要功能與流程：以版控彩排腳本定義的本輪建立清冊，核對遠端牧養節點、設定、稽核及小組正式身分。
小組要查直接會友關聯及靜態成員，節點另查跨教會下層。確認範圍、版本及相依順序後交給單一交易。
使用邊界與維護：唯讀清冊限該測試教會固定路徑及 64 KiB，讀完即關閉。SDK 由外層持鎖借入，
候選只存到當次交易及讀回結束。每次同步 SDK 呼叫返回後檢查取消，沒有快取、連線租約或背景工作。
失敗與驗證：缺清冊、異組織／異教會、遺漏列、動態名單與不完整讀回都在 LINE 清理前拒絕。
正式列以 RowVersion 保護資料交易，合成測試驗證成功、漏查及異租戶情境。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.TestTenants;

/// <summary>F12 測試教會服務的牧養清理部分，與主要流程共用單一 SDK 租約。</summary>
internal sealed partial class TestTenantService
{
    private const string PastoralNode = "new_pastoralnode";
    private const string PastoralSetting = "new_tenantsetting";
    private const string PastoralAudit = "new_auditentry";
    private const string PastoralGroup = "list";

    /// <summary>核對建立清冊與同教會牧養資料，回傳按相依順序排好的條件刪除候選。</summary>
    private OrganizationRequest[] ReadRehearsalPastoralDeletes(string code, Guid tenant, HashSet<Guid> contacts, CancellationToken ct)
    {
        var inventory = ReadPastoralInventory(code, tenant);
        var nodeQuery = new QueryExpression(PastoralNode)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_parentnodeid", "new_level", "new_leadercontactid"),
            TopCount = MaximumRows + 1
        };
        nodeQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        var nodes = ReadPastoralRows(nodeQuery, ct).ToDictionary(row => row.Id);
        var nodeIds = nodes.Keys.Select(id => (object)id).ToArray();

        var settings = new QueryExpression(PastoralSetting)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_settingkey"), TopCount = 2
        };
        settings.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        settings.Criteria.AddCondition("new_settingkey", ConditionOperator.Equal, "pastoral-structure");
        var revisions = ReadPastoralRows(settings, ct);
        if (revisions.Count > 1 || revisions.Any(row => Reference(row, "new_tenantid", "account") != tenant ||
            row.GetAttributeValue<string>("new_settingkey") != "pastoral-structure")) throw ScopeFailure();

        foreach (var row in nodes.Values)
        {
            var level = row.GetAttributeValue<int?>("new_level");
            if (Reference(row, "new_tenantid", "account") != tenant || level is not (>= 1 and <= MaximumRows))
                throw ScopeFailure();
            if (row.GetAttributeValue<EntityReference>("new_parentnodeid") is { } parent)
            {
                if (parent.LogicalName != PastoralNode || !nodes.TryGetValue(parent.Id, out var parentRow) ||
                    parentRow.GetAttributeValue<int?>("new_level") is not int parentLevel || parentLevel != level - 1)
                    throw ScopeFailure();
            }
            else if (level != 1) throw ScopeFailure();
            if (row.GetAttributeValue<EntityReference>("new_leadercontactid") is { } leader &&
                (leader.LogicalName != "contact" || !contacts.Contains(leader.Id))) throw ScopeFailure();
        }

        if (ReadPastoralLinks(PastoralNode, "new_parentnodeid", nodeIds, ct).Any(row => !nodes.ContainsKey(row.Id)))
            throw ScopeFailure();
        var groups = ReadPastoralLinks(PastoralGroup, "new_pastoralnodeid", nodeIds, ct,
            "new_pastoralnodeid", "type", "createdfromcode");
        var groupCleanup = VerifyPastoralGroups(groups, nodes, contacts, ct);
        var audits = ReadPastoralAudits(tenant, nodes, contacts, ct);
        var rows = audits.Concat(groups).Concat(nodes.Values.OrderByDescending(row => row.GetAttributeValue<int>("new_level")))
            .Concat(revisions).ToArray();
        var actual = rows.Select(row => (row.LogicalName, row.Id)).ToHashSet();
        if (actual.Count == 0)
        {
            VerifyPastoralInventoryAbsent(inventory, ct);
            return [];
        }
        if (!actual.SetEquals(inventory)) throw ScopeFailure();
        return groupCleanup.Concat(rows.Select(row =>
        {
            var version = row.RowVersion;
            if (!long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
                throw ScopeFailure();
            return (OrganizationRequest)new DeleteRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = version }
            };
        })).ToArray();
    }

    /// <summary>核對靜態小組成員及直接會友關聯，準備交易內的解除命令。異教會、動態及有獨立業務依賴的名單拒絕。</summary>
    private List<OrganizationRequest> VerifyPastoralGroups(List<Entity> groups, Dictionary<Guid, Entity> nodes, HashSet<Guid> contacts, CancellationToken ct)
    {
        foreach (var group in groups)
        {
            if (!nodes.ContainsKey(Reference(group, "new_pastoralnodeid", PastoralNode)) ||
                group.GetAttributeValue<bool?>("type") != false ||
                group.GetAttributeValue<OptionSetValue>("createdfromcode")?.Value != 2) throw ScopeFailure();
        }

        if (groups.Count == 0) return [];
        var groupIds = groups.Select(row => (object)row.Id).ToArray();
        var allowedGroupIds = groups.Select(row => row.Id).ToHashSet();
        // 既有小組同時供出席、門訓、信件與佈告使用。這些欄位依 goodshepherd20 匯出確認，
        // 只要還有這類業務參照，就保留小組交原功能清理，避免由刪除關聯造成資料異動。
        (string Entity, string Attribute)[] businessReferences =
        [
            ("new_bulletin", "new_audiencelistid"),
            ("appointment", "new_list_appointment"),
            ("contact", "new_deciple_group_list_contact"),
            ("letter", "new_list_letter"),
            ("letter", "new_list_letter_group"),
            ("new_disciple_lessons", "new_list_new_disciple_lessons"),
            ("new_disciple_lessons", "new_list_new_disciple_lessons_avialib"),
            ("new_group_present_weekly_report", "new_deciple_list_group_present_weekly"),
            ("new_group_present_weekly_report", "new_list_group_present_weekly_report"),
            ("new_present_record", "new_list_new_present_record"),
            ("new_roll_card", "new_list_new_roll_card"),
            ("new_virtual_contactor", "new_list_new_virtual_contactor")
        ];
        foreach (var (entity, attribute) in businessReferences)
            if (ReadPastoralLinks(entity, attribute, groupIds, ct).Count != 0) throw ScopeFailure();

        var operations = new List<OrganizationRequest>();
        foreach (var row in ReadPastoralLinks("contact", "new_cell_list_contact", groupIds, ct, "new_cell_list_contact"))
        {
            if (!contacts.Contains(row.Id) || !allowedGroupIds.Contains(Reference(row, "new_cell_list_contact", PastoralGroup)) ||
                !long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)
                throw ScopeFailure();
            operations.Add(new UpdateRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = new Entity("contact", row.Id) { RowVersion = row.RowVersion, ["new_cell_list_contact"] = null }
            });
        }
        var members = new HashSet<(Guid Group, Guid Contact)>();
        foreach (var row in ReadPastoralLinks("listmember", "listid", groupIds, ct, "listid", "entityid"))
        {
            var group = Reference(row, "listid", PastoralGroup);
            row.Attributes.TryGetValue("entityid", out var value);
            var contact = value switch
            {
                Guid guid => guid,
                EntityReference { LogicalName: "contact" } reference => reference.Id,
                _ => Guid.Empty
            };
            if (!allowedGroupIds.Contains(group) || !contacts.Contains(contact) || !members.Add((group, contact)))
                throw ScopeFailure();
            operations.Add(new RemoveMemberListRequest { ListId = group, EntityId = contact });
        }
        return operations;
    }


    /// <summary>依教會和節點雙向盤點 G1-6 稽核事件，拒絕錯置操作者或未列入的業務紀錄。</summary>
    private List<Entity> ReadPastoralAudits(Guid tenant, Dictionary<Guid, Entity> nodes, HashSet<Guid> contacts, CancellationToken ct)
    {
        var query = new QueryExpression(PastoralAudit)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_actorcontactid", "new_entity", "new_recordid", "new_eventid", "new_field"),
            TopCount = MaximumRows + 1
        };
        query.Criteria.AddCondition("new_entity", ConditionOperator.Equal, PastoralNode);
        var ownership = query.Criteria.AddFilter(LogicalOperator.Or);
        ownership.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        if (nodes.Count != 0)
            ownership.AddCondition("new_recordid", ConditionOperator.In, nodes.Keys.Select(id => (object)id.ToString("D")).ToArray());
        var eventIds = new HashSet<Guid>();
        var rows = ReadPastoralRows(query, ct);
        foreach (var row in rows)
        {
            if (Reference(row, "new_tenantid", "account") != tenant ||
                !contacts.Contains(Reference(row, "new_actorcontactid", "contact")) ||
                row.GetAttributeValue<string>("new_entity") != PastoralNode ||
                row.GetAttributeValue<string>("new_field") is not (PastoralNode or "new_parentnodeid") ||
                !Guid.TryParseExact(row.GetAttributeValue<string>("new_recordid"), "D", out var subject) || !nodes.ContainsKey(subject) ||
                !Guid.TryParseExact(row.GetAttributeValue<string>("new_eventid"), "D", out var eventId) ||
                eventId == Guid.Empty || !eventIds.Add(eventId)) throw ScopeFailure();
        }
        return rows;
    }

    /// <summary>只查固定 lookup 的非空正式主鍵集合，限制掃描與回傳欄位。</summary>
    private List<Entity> ReadPastoralLinks(string entity, string field, object[] values, CancellationToken ct, params string[] columns)
    {
        if (values.Length == 0) return [];
        var query = new QueryExpression(entity) { TopCount = MaximumRows + 1, ColumnSet = new ColumnSet(columns) };
        query.Criteria.AddCondition(field, ConditionOperator.In, values);
        return ReadPastoralRows(query, ct);
    }

    /// <summary>同步借用一次 SDK 呼叫，確認完整集合後才交回本次清理。</summary>
    private List<Entity> ReadPastoralRows(QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = ValidateCollection(service.RetrieveMultiple(query), query.EntityName);
        ct.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>續跑只接受清冊中的正式主鍵全部查無，避免將搬移或漏查當成既已清除。</summary>
    private void VerifyPastoralInventoryAbsent(IEnumerable<(string Entity, Guid Id)> inventory, CancellationToken ct)
    {
        foreach (var (entity, id) in inventory)
        {
            ct.ThrowIfCancellationRequested();
            if (Get(entity, id) is not null) throw ScopeFailure();
        }
        ct.ThrowIfCancellationRequested();
    }


    /// <summary>讀取同一輪清理比對器使用的建立清冊，僅接受當次測試教會的四種牧養資料身份。</summary>
    private HashSet<(string Entity, Guid Id)> ReadPastoralInventory(string code, Guid tenant)
    {
        var path = Path.Combine(artifactRoot, "test-tenants", code + ".m2-created.json");
        Schema.SchemaDeploymentCli.EnsureNoLinks(path);
        if (!File.Exists(path)) return [];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 65536) throw ScopeFailure();
        try
        {
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            Schema.SchemaFiles.RejectDuplicateProperties(root);
            if (root.GetProperty("organization").GetString() != organization ||
                root.GetProperty("organizationId").GetGuid() != Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916") ||
                root.GetProperty("runId").GetGuid() == Guid.Empty ||
                !root.GetProperty("capturedAt").TryGetDateTimeOffset(out _) ||
                root.GetProperty("tenants").GetProperty(code).GetGuid() != tenant) throw ScopeFailure();
            var records = root.GetProperty("records");
            if (records.GetArrayLength() is < 1 or > 256) throw ScopeFailure();
            var expected = new HashSet<(string Entity, Guid Id)>();
            var foundTenant = false;
            foreach (var record in records.EnumerateArray())
            {
                if (record.GetProperty("tenantCode").GetString() != code) continue;
                var entity = record.GetProperty("entity").GetString();
                var id = record.GetProperty("id").GetGuid();
                if (entity == "account")
                {
                    if (foundTenant || id != tenant) throw ScopeFailure();
                    foundTenant = true;
                }
                if (entity is not (PastoralNode or PastoralSetting or PastoralAudit or PastoralGroup)) continue;
                if (id == Guid.Empty || !expected.Add((entity, id))) throw ScopeFailure();
            }
            return foundTenant ? expected : throw ScopeFailure();
        }
        catch (Exception failure) when (failure is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw ScopeFailure();
        }
    }
}
