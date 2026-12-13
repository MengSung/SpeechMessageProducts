/*
檔案整體說明
目的與定位：G2-3 在 F6 與 F8 核對後讀取受指派者的開放任務及原操作指定的單筆終態，供 LIFF 清單與重送對帳使用。
主要功能與流程：以教會、本人與狀態限制單次查詢，外部聯結保留已失效關係的原任務，核對原節點、
現任名單與帶領者後才將完整集合轉成值快照。缺少權威回拒絕，截斷、鍵衝突與版次異常則拋出固定錯誤。
使用邊界與維護：服務與同步租約由呼叫端持有，最多讀取 201 列，SDK 返回後及每筆檢查取消。
沒有跨請求狀態、追蹤實體、自由文字或背景工作。驗證須涵蓋跨年週、同名不同 ID、改派與重複資料。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>限定本次已授權的帶領節點；不以管理員統計權限或歷史指派替代現任關係。</summary>
internal static class D365CareAssignedReader
{
    /// <summary>依正式指派取全量有界清單。外部聯結的有效條件只放在 LinkCriteria，避免隱去失效任務。</summary>
    internal static QueryExpression Query(AttendanceScope scope, Guid assignee, int limit, Guid? taskId = null)
    {
        var query = new QueryExpression("new_caretask")
        {
            TopCount = limit + 1,
            ColumnSet = new ColumnSet("statecode", "new_tenantid", "new_contactid", "new_assigneecontactid",
                "new_originalgroupid", "new_triggerweek", "new_reason", "new_taskstatus", "new_escalationlevel",
                "createdon", "new_dueon", "versionnumber")
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("new_assigneecontactid", ConditionOperator.Equal, assignee);
        if (taskId.HasValue)
            query.Criteria.AddCondition("new_caretaskid", ConditionOperator.Equal, taskId.Value);
        else
            query.Criteria.AddCondition("new_taskstatus", ConditionOperator.In, (int)CareTaskStatus.Pending,
                (int)CareTaskStatus.InProgress, (int)CareTaskStatus.Escalated);
        query.AddOrder("new_dueon", OrderType.Ascending);
        query.AddOrder("new_caretaskid", OrderType.Ascending);
        var person = query.AddLink("contact", "new_contactid", "contactid", JoinOperator.LeftOuter);
        person.EntityAlias = "person";
        person.Columns = new ColumnSet("contactid", "new_cell_list_contact");
        person.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, scope.ChurchId);
        person.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var team = person.AddLink("list", "new_cell_list_contact", "listid", JoinOperator.LeftOuter);
        team.EntityAlias = "team";
        team.Columns = new ColumnSet("listid", "new_pastoralnodeid", "new_contact_family_leader_list");
        team.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var original = query.AddLink("new_pastoralnode", "new_originalgroupid", "new_pastoralnodeid", JoinOperator.LeftOuter);
        Node(original, "original", scope.ChurchId);
        var area = original.AddLink("new_pastoralnode", "new_parentnodeid", "new_pastoralnodeid", JoinOperator.LeftOuter);
        Node(area, "area", scope.ChurchId);
        Node(area.AddLink("new_pastoralnode", "new_parentnodeid", "new_pastoralnodeid", JoinOperator.LeftOuter),
            "pastor", scope.ChurchId);
        return query;
    }

    /// <summary>每層均鎖定啟用中的同教會節點，避免只檢查葉節點而接受外教會的上層。</summary>
    private static void Node(LinkEntity link, string alias, Guid tenant)
    {
        link.EntityAlias = alias;
        link.Columns = new ColumnSet("new_pastoralnodeid", "new_leadercontactid", "new_parentnodeid");
        link.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        link.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, 100000001);
        link.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
    }

    /// <summary>所有列核對成功才發布唯讀快照；無法確立本人當下帶領權限時，拒絕整批。</summary>
    internal static IReadOnlyList<CareTaskSnapshot>? Project(EntityCollection rows, AttendanceScope scope,
        Guid assignee, Guid leaderNode, int limit, CancellationToken ct, Guid? taskId = null)
    {
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > limit || limit is < 1 or > 200)
            throw Invalid();
        var ids = new HashSet<Guid>();
        var tasks = new List<CareTaskSnapshot>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: "new_caretask" } || !ids.Add(row.Id) || taskId.HasValue && row.Id != taskId ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<long?>("versionnumber") is not long version || version <= 0 ||
                row.RowVersion is not null && row.RowVersion != version.ToString(CultureInfo.InvariantCulture) ||
                row.GetAttributeValue<OptionSetValue>("new_reason") is not { Value: >= 100000000 and <= 100000003 } reason ||
                row.GetAttributeValue<OptionSetValue>("new_taskstatus") is not { Value: >= 100000000 and <= 100000004 } status ||
                row.GetAttributeValue<int?>("new_escalationlevel") is not (>= 0 and <= 2))
                throw Invalid();
            var closed = status.Value is (int)CareTaskStatus.Closed or (int)CareTaskStatus.AutoClosed;
            if (closed && !taskId.HasValue) throw Invalid();
            var level = (CareEscalationLevel)row.GetAttributeValue<int>("new_escalationlevel");
            if (Lookup(row, "new_tenantid", "account") != scope.ChurchId ||
                Lookup(row, "new_assigneecontactid", "contact") != assignee ||
                Lookup(row, "new_contactid", "contact") is not Guid contact || contact == assignee ||
                Alias(row, "person", "contact", "contactid") is not Guid person || person != contact ||
                Alias(row, "person", "contact", "new_cell_list_contact") is not EntityReference { LogicalName: "list" } list ||
                list.Id == Guid.Empty || Alias(row, "team", "list", "listid") is not Guid group || group != list.Id ||
                Lookup(row, "new_originalgroupid", "new_pastoralnode") is not Guid original ||
                Alias(row, "team", "list", "new_pastoralnodeid") is not EntityReference { LogicalName: "new_pastoralnode" } node ||
                node.Id != original || !Leads(row, original, leaderNode, level, assignee))
                return null;
            var week = row.GetAttributeValue<string>("new_triggerweek");
            var key = new CareTaskKey(scope, contact, (CareTaskReason)reason.Value, Sunday(week));
            var opened = Utc(row, "createdon") ?? throw Invalid();
            var due = Utc(row, "new_dueon");
            if (key.GetStorageWeek() != week || key.GetTaskId() != row.Id ||
                (level == CareEscalationLevel.Pastor ? due.HasValue : !closed && (!due.HasValue || due <= opened)) ||
                level == CareEscalationLevel.Group && status.Value == (int)CareTaskStatus.Escalated)
                throw Invalid();
            tasks.Add(new CareTaskSnapshot(row.Id, key, group, assignee, (CareTaskStatus)status.Value,
                level, opened, due, version));
        }
        return tasks.AsReadOnly();
    }

    /// <summary>沿原小組逐層驗父鍵與帶領者；小組同時要求名單負責人，牧者暫限上兩層的根節點。</summary>
    private static bool Leads(Entity row, Guid original, Guid leaderNode, CareEscalationLevel level, Guid assignee)
    {
        string[] aliases = ["original", "area", "pastor"];
        var expected = original;
        var seen = new HashSet<Guid>();
        for (var index = 0; index <= (int)level; index++)
        {
            var alias = aliases[index];
            if (Alias(row, alias, "new_pastoralnode", "new_pastoralnodeid") is not Guid id ||
                id != expected || !seen.Add(id)) return false;
            if (index == (int)level)
                return id == leaderNode &&
                    Alias(row, alias, "new_pastoralnode", "new_leadercontactid") is EntityReference
                        { LogicalName: "contact", Id: var leader } && leader == assignee &&
                    (level != CareEscalationLevel.Pastor || !row.Contains("pastor.new_parentnodeid")) &&
                    (level != CareEscalationLevel.Group ||
                        Alias(row, "team", "list", "new_contact_family_leader_list") is EntityReference
                            { LogicalName: "contact", Id: var owner } && owner == assignee);
            if (Alias(row, alias, "new_pastoralnode", "new_parentnodeid") is not EntityReference
                { LogicalName: "new_pastoralnode" } parent || parent.Id == Guid.Empty) return false;
            expected = parent.Id;
        }
        return false;
    }

    /// <summary>依 Core 週四年分逆推星期日，呼叫端再以原格式往返核對第 53 週。</summary>
    private static DateTime Sunday(string? week)
    {
        if (week is not { Length: 8 } || week[4..6] != "-W" ||
            !int.TryParse(week.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(week.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            year is < 2 or > 9998 || number is < 1 or > 53) throw Invalid();
        var first = new DateTime(year, 1, 1);
        var offset = ((int)DayOfWeek.Thursday - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + (number - 1) * 7 - 4);
    }

    /// <summary>SDK 的 UserLocal 由伺服器傳回 UTC；拒絕本機時間，避免依執行機器重算期限。</summary>
    private static DateTimeOffset? Utc(Entity row, string field)
    {
        if (row.GetAttributeValue<DateTime?>(field) is not DateTime value) return null;
        if (value == default || value.Kind == DateTimeKind.Local) throw Invalid();
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    /// <summary>只接受指定實體且有正式主鍵的參照，避免相同 GUID 在不同表間誤認。</summary>
    private static Guid? Lookup(Entity row, string field, string table) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference &&
        reference.LogicalName == table && reference.Id != Guid.Empty ? reference.Id : null;

    /// <summary>核對聯結別名及欄位來源，防止相同欄名在不同層級間混用。</summary>
    private static object? Alias(Entity row, string alias, string table, string field) =>
        row.GetAttributeValue<AliasedValue>(alias + "." + field) is { } value &&
        value.EntityLogicalName == table && value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>錯誤內容不包含人名、教會與個人識別。</summary>
    private static InvalidOperationException Invalid() => new("關懷任務清單不完整或正式鍵、版次及時序不符。");
}
