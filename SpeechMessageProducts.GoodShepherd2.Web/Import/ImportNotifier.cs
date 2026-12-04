/*
檔案整體說明
目的與定位：G1-8 會友匯入完成通知的固定 F5 轉接。業務交易完成後才解析當前教會的有效管理員。
主要流程：同一查詢核對正式指派身分、管理旗標、兩端租戶與有效狀態，完整排序後送 F5 B 類通知。
只送新增、更新、略過筆數。正式匯入批次 ID 是唯一事件鍵，因此同檔重送仍沿用 F5 的持久發送紀錄。
使用邊界與維護：角色、會友與 LINE ID 都從借用的固定組織 SDK 取得。收件候選只在此次請求存在，
查詢租約由呼叫端先歸還，F5 自有發送租約。無背景工作或共享名冊；未知結果由 F5 紀錄供對帳。
*/
using System.Buffers;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Import;

namespace SpeechMessageProducts.GoodShepherd2.Web.Import;

/// <summary>固定產品的收件查詢與 F5 通知，外層業務服務只傳已提交的摘要及已驗教會。</summary>
internal sealed class ImportNotifier(ILinePushGateway gateway, LiffOptions options)
{
    private const int MaxAssignments = 1000;
    private const int Administrator = 100000001;
    private static readonly SearchValues<char> LineIdSuffix = SearchValues.Create("0123456789abcdef");

    /// <summary>使用同一正式批次 ID 發送或讀回接受狀態，由 F5 再驗組織、名額、Channel 及收件名單。</summary>
    internal async Task<string> SendAsync(Guid tenant, ImportSummary summary, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        if (summary.JobId == Guid.Empty || tenant == Guid.Empty || summary.Issues.Count > 0)
            throw new InvalidOperationException("An authoritative completed member import is required.");
        if (recipients.Count == 0) return "no-recipients";
        if (!options.IsConfigured) return "unavailable";

        var scope = new PushScope(GoodShepherd2Product.Name, options.MessagingChannelKey, tenant, "", null);
        var message = FormattableString.Invariant(
            $"會友匯入完成。新增 {summary.CreatedCount} 筆，更新 {summary.UpdatedCount} 筆，略過 {summary.SkippedCount} 筆。");
        var result = await gateway.SendAsync(scope, recipients, [new TextMessage(message)], MessageCategory.Operational,
            $"member-import:{summary.JobId:N}", ct).ConfigureAwait(false);
        if (result.RequiresReconciliation || result.RejectedReason == PushRejectedReason.PayloadConflict)
            return "reconciliation";
        return result.RejectedReason == PushRejectedReason.None && result.AcceptedRecipientCount == recipients.Count
            ? "accepted" : "unavailable";
    }

    /// <summary>一次讀取有上限的所有有效管理指派。只有身份、租戶和兩端狀態完全吻合才採用資料。</summary>
    internal static string[] ReadRecipients(IOrganizationService service, Guid tenant, CancellationToken ct)
    {
        if (tenant == Guid.Empty) throw new InvalidOperationException("Member import tenant is unavailable.");
        var query = new QueryExpression("new_roleassignment")
        {
            TopCount = MaxAssignments + 1,
            ColumnSet = new ColumnSet("new_roleid", "new_contactid", "statecode")
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var roles = query.AddLink("new_role", "new_roleid", "new_roleid", JoinOperator.Inner);
        roles.EntityAlias = "role";
        roles.Columns = new ColumnSet("new_roleid", "new_tenantid", "new_isadmin", "statecode");
        roles.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        roles.LinkCriteria.AddCondition("new_isadmin", ConditionOperator.Equal, Administrator);
        roles.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var contacts = query.AddLink("contact", "new_contactid", "contactid", JoinOperator.Inner);
        contacts.EntityAlias = "contact";
        contacts.Columns = new ColumnSet("contactid", "parentcustomerid", "new_lineid", "statecode");
        contacts.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, tenant);
        contacts.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        contacts.LinkCriteria.AddCondition("new_lineid", ConditionOperator.NotNull);

        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaxAssignments) throw InvalidRoster();

        var assignmentIds = new HashSet<Guid>();
        var contactIds = new Dictionary<Guid, string>();
        var recipientIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "new_roleassignment" } || row.Id == Guid.Empty || !assignmentIds.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !SameReference(row.GetAttributeValue<EntityReference>("new_roleid"), "new_role",
                    Alias(row, "role", "new_role", "new_roleid")) ||
                !SameReference(Alias(row, "role", "new_role", "new_tenantid"), "account", tenant) ||
                Alias(row, "role", "new_role", "new_isadmin") is not OptionSetValue { Value: Administrator } ||
                Alias(row, "role", "new_role", "statecode") is not OptionSetValue { Value: 0 } ||
                Alias(row, "contact", "contact", "contactid") is not Guid contact ||
                !SameReference(row.GetAttributeValue<EntityReference>("new_contactid"), "contact", contact) ||
                !SameReference(Alias(row, "contact", "contact", "parentcustomerid"), "account", tenant) ||
                Alias(row, "contact", "contact", "statecode") is not OptionSetValue { Value: 0 } ||
                Alias(row, "contact", "contact", "new_lineid") is not string line || !ValidUser(line))
                throw InvalidRoster();

            if (contactIds.TryGetValue(contact, out var known))
            {
                if (!string.Equals(known, line, StringComparison.Ordinal)) throw InvalidRoster();
                continue;
            }

            contactIds.Add(contact, line);
            if (!recipientIds.Add(line)) throw InvalidRoster();
        }

        return recipientIds.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>檢查 join 別名的正式實體與屬性，以免錯欄投影通過範圍驗證。</summary>
    private static object? Alias(Entity row, string alias, string entity, string field)
    {
        var value = row.GetAttributeValue<AliasedValue>($"{alias}.{field}");
        return value is not null && value.EntityLogicalName == entity && value.AttributeLogicalName == field
            ? value.Value : null;
    }

    /// <summary>正式關聯必須同時符合主鍵及實體型別。</summary>
    private static bool SameReference(object? value, string entity, object? identity) =>
        identity is Guid id && id != Guid.Empty && value is EntityReference reference &&
        reference.LogicalName == entity && reference.Id == id;

    /// <summary>拒絕非正規 LINE ID，避免錯誤投影成 F5 收件人。</summary>
    private static bool ValidUser(string value) => value is { Length: 33 } && value[0] == 'U' &&
        value.AsSpan(1).IndexOfAnyExcept(LineIdSuffix) < 0;

    /// <summary>診斷只記固定錯誤，無角色、教會或使用者原始值。</summary>
    private static InvalidOperationException InvalidRoster() =>
        new("Member import administrator roster is inconsistent.");
}
