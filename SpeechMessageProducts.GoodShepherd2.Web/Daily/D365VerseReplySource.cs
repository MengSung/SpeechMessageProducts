/*
檔案整體說明
目的與定位：G2-1 簽到經文來源的暫定 Dataverse adapter，依 CR-B-011 暫定兩表欄鍵持久化 Contact 歷史與原事件結果。
主要功能與流程：每次先驗固定 goodshepherd20 的已發布 schema capability，再於固定組織租約重驗原教會目前 Channel，
優先讀取原 webhook 收據；沒有收據時讀 Contact 最近十節與有界 active 經文候選，依純協議規劃 Selected 或
NoVerseAvailable 終態。歷史 RowVersion CAS／首次 Create 與每事件 receipt Create 同一交易。未知結果丟棄原租約，
以新租約按同一原 OperationId 讀回，未確認時最多三次重新規劃，不換鍵、不重送相同 transaction。
使用邊界與維護：只允許固定 GoodShepherd2 goodshepherd20 組織；教會、Contact、Channel 由已驗 webhook scope、
本次 SDK WhoAmI 及 MenuJobChannelAuthority 共同界定。所有查詢有 TopCount，正文不進日志或共享快取。SDK lease
由共用 helper 唯一持有，傳輸未知或例外時 fault／Dispose 後才重新借用。收據保留期限待線 C 核定，故本檔不清理。
所有 D365 欄鍵皆屬 CR-B-011【暫定】，metadata gate 未精確通過即拒絕資料列存取；此候選不代表 schema 已發布。
*/
using System.Globalization;
using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>只在已發布暫定欄鍵完全符合時，為原簽到事件保存或還原經文回覆。</summary>
internal sealed class D365VerseReplySource(IDataverseConnectionManager manager, SchedulingOptions deployment,
    MenuJobChannelAuthority channels, TimeProvider timeProvider) : ICheckInVerseReplySource
{
    private const string HistoryTable = "new_gs2versehistory";
    private const string ReceiptTable = "new_gs2versereceipt";
    private const string VerseTable = "new_verse";
    private const int Active = 0;
    private const int Yes = 100000001;
    private const int MaximumAttempts = 3;
    private const int MaximumVerses = 2000;
    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly SchedulingOptions deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
    private readonly MenuJobChannelAuthority channels = channels ?? throw new ArgumentNullException(nameof(channels));
    private readonly TimeProvider timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>查詢固定測試組織已發布 schema 後，以同一原事件鍵提交並讀回經文終態。</summary>
    public Task<CheckInVerseReply?> GetOrCreateAsync(AttendanceScope scope, string channelId, Guid contactId,
        Guid operationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            scope.OrganizationId != deployment.OrganizationId || scope.ChurchId == Guid.Empty ||
            contactId == Guid.Empty || operationId == Guid.Empty || string.IsNullOrWhiteSpace(channelId))
            throw new InvalidOperationException("經文回覆資料端未設定為固定 goodshepherd20 有效範圍。");

        var readiness = D365VerseReplySchemaCapability.Read(manager, deployment.OrganizationId, cancellationToken);
        if (!readiness.IsReady)
            throw new InvalidOperationException("CR-B-011 暫定經文回覆結構未通過已發布 metadata gate。");

        Exception? lastUnknown = null;
        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var verse = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ExecuteAttempt(service, scope, channelId, contactId, operationId, cancellationToken),
                    cancellationToken);
                return Task.FromResult(verse);
            }
            catch (VerseReplyCommitUnknownException unknown)
            {
                lastUnknown = unknown.InnerException ?? unknown;
                cancellationToken.ThrowIfCancellationRequested();
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ReadOriginalReceipt(service, scope, channelId, contactId, operationId,
                        unknown.IntendedReceipt, cancellationToken), cancellationToken);
                if (recovered.Found)
                    return Task.FromResult(recovered.Verse);
            }
        }

        throw new InvalidOperationException("原經文事件仍待同鍵對帳，未重送交易。", lastUnknown);
    }

    /// <summary>執行一次原事件讀回或提交；呼叫端 lease helper 擁有並在返回前釋放 SDK。</summary>
    private CheckInVerseReply? ExecuteAttempt(IOrganizationService service, AttendanceScope scope, string channelId,
        Guid contactId, Guid operationId, CancellationToken ct)
    {
        var currentChannel = channels.ReadCurrent(service, scope.ChurchId, ct);
        if (currentChannel is not { } channel || channel.Id == Guid.Empty ||
            !string.Equals(channel.MessagingKey, channelId, StringComparison.Ordinal))
            throw InvalidScope();

        return ExecuteWithChannel(service, scope, channelId, channel.Id, contactId, operationId,
            timeProvider.GetUtcNow(), ct);
    }

    /// <summary>以呼叫端已驗的 Channel GUID 執行一次資料流程與原子交易，供合成 SDK 驗收。</summary>
    internal static CheckInVerseReply? ExecuteWithChannel(IOrganizationService service, AttendanceScope scope,
        string channelKey, Guid channelId, Guid contactId, Guid operationId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty || channelId == Guid.Empty ||
            string.IsNullOrWhiteSpace(channelKey) || contactId == Guid.Empty || operationId == Guid.Empty ||
            nowUtc.Offset != TimeSpan.Zero)
            throw InvalidScope();

        var existing = ReadReceipt(service, scope, channelKey, channelId, contactId, operationId, ct);
        if (existing is not null)
            return ReadVerseReply(service, existing, ct);

        var history = ReadHistory(service, scope, contactId, ct);
        var verses = ReadVerses(service, ct);
        var now = TruncateToSecond(nowUtc);
        var plan = VerseReplyPersistenceProtocol.Plan(scope, channelKey, contactId, operationId, now,
            verses.Select(verse => verse.Id).ToArray(), history, null);
        var receipt = plan.ReceiptToCommit ?? throw new InvalidOperationException("經文協議未產生原事件終態。");
        var requests = new OrganizationRequestCollection();
        if (plan.NextHistory is { } nextHistory)
            requests.Add(BuildHistoryMutation(nextHistory, plan.ExpectedHistoryRowVersion));
        requests.Add(new CreateRequest { Target = BuildReceiptEntity(receipt, channelId) });
        try
        {
            if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                is not ExecuteTransactionResponse)
                throw new InvalidOperationException("經文歷史與原事件收據交易回應型別不符。");
        }
        catch (Exception error)
        {
            throw new VerseReplyCommitUnknownException(receipt, error);
        }

        ct.ThrowIfCancellationRequested();
        var confirmed = ReadReceipt(service, scope, channelKey, channelId, contactId, operationId, ct);
        if (confirmed is null || confirmed.Receipt != receipt)
            throw new VerseReplyCommitUnknownException(receipt,
                new InvalidOperationException("經文交易完成後未讀回相同原事件收據。"));
        return ReadVerseReply(service, confirmed, ct);
    }

    /// <summary>新租約只按原鍵讀收據，不會再次提交交易；缺列表示仍待重規劃。</summary>
    private ReceiptReadback ReadOriginalReceipt(IOrganizationService service, AttendanceScope scope, string channelId,
        Guid contactId, Guid operationId, VerseReplyReceipt intended, CancellationToken ct)
    {
        var currentChannel = channels.ReadCurrent(service, scope.ChurchId, ct);
        if (currentChannel is not { } channel || channel.Id == Guid.Empty ||
            !string.Equals(channel.MessagingKey, channelId, StringComparison.Ordinal))
            throw InvalidScope();
        var receipt = ReadReceipt(service, scope, channelId, channel.Id, contactId, operationId, ct);
        if (receipt is null)
            return new ReceiptReadback(false, null);
        if (receipt.Receipt != intended)
            throw InvalidScope();
        return new ReceiptReadback(true, ReadVerseReply(service, receipt, ct));
    }

    /// <summary>依全組織唯一原事件鍵查收據，再驗證租戶、教會、Contact、Channel 與終態。</summary>
    private static ReceiptProjection? ReadReceipt(IOrganizationService service, AttendanceScope scope, string channelKey,
        Guid channelId, Guid contactId, Guid operationId, CancellationToken ct)
    {
        var query = new QueryExpression(ReceiptTable)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_channelid", "new_operationid",
                "new_selectionstatus", "new_verseid", "new_selectedon", "statecode")
        };
        query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, operationId.ToString("D"));
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidScope();
        if (rows.Entities.Count == 0)
            return null;

        var row = rows.Entities[0];
        var status = row.GetAttributeValue<OptionSetValue>("new_selectionstatus")?.Value switch
        {
            (int)VerseReplySelectionStatus.Selected => VerseReplySelectionStatus.Selected,
            (int)VerseReplySelectionStatus.NoVerseAvailable => VerseReplySelectionStatus.NoVerseAvailable,
            _ => (VerseReplySelectionStatus?)null
        };
        var verse = row.GetAttributeValue<EntityReference>("new_verseid");
        var selectedOn = row.GetAttributeValue<DateTime?>("new_selectedon");
        if (row.LogicalName != ReceiptTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var owner } ||
            owner != contactId ||
            row.GetAttributeValue<EntityReference>("new_channelid") is not { LogicalName: "new_linechannel", Id: var storedChannel } ||
            storedChannel != channelId ||
            row.GetAttributeValue<string>("new_operationid") != operationId.ToString("D") ||
            status is not { } finalStatus || selectedOn is null || selectedOn == default ||
            finalStatus == VerseReplySelectionStatus.Selected &&
                (verse is not { LogicalName: VerseTable, Id: var verseId } || verseId == Guid.Empty) ||
            finalStatus == VerseReplySelectionStatus.NoVerseAvailable && verse is not null)
            throw InvalidScope();

        var utc = DateTime.SpecifyKind(selectedOn.Value, DateTimeKind.Utc);
        var receipt = new VerseReplyReceipt(scope, channelKey, contactId, operationId, finalStatus,
            finalStatus == VerseReplySelectionStatus.Selected ? verse!.Id : null, new DateTimeOffset(utc));
        return new ReceiptProjection(receipt, finalStatus == VerseReplySelectionStatus.Selected ? verse!.Id : null);
    }

    /// <summary>讀取唯一 Contact 歷史並驗證 UserOwned 列實際所屬教會、Contact、狀態及版本。</summary>
    private static VerseHistorySnapshot? ReadHistory(IOrganizationService service, AttendanceScope scope,
        Guid contactId, CancellationToken ct)
    {
        var query = new QueryExpression(HistoryTable)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_recentverseids", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidScope();
        if (rows.Entities.Count == 0)
            return null;

        var row = rows.Entities[0];
        if (row.LogicalName != HistoryTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var owner } ||
            owner != contactId || string.IsNullOrWhiteSpace(row.RowVersion))
            throw InvalidScope();

        Guid[] recent;
        try
        {
            recent = JsonSerializer.Deserialize<Guid[]>(row.GetAttributeValue<string>("new_recentverseids") ?? "") ?? [];
        }
        catch (JsonException)
        {
            throw InvalidScope();
        }
        if (recent.Length > 10 || recent.Any(id => id == Guid.Empty) || recent.Distinct().Count() != recent.Length)
            throw InvalidScope();
        return new VerseHistorySnapshot(scope, contactId, recent, row.Id, row.RowVersion);
    }

    /// <summary>讀取最多 2000 筆啟用經文，拒絕截斷、缺正式 ID 或重複列身份。</summary>
    private static ReadOnlyCollection<VerseCandidate> ReadVerses(IOrganizationService service, CancellationToken ct)
    {
        var query = new QueryExpression(VerseTable)
        {
            TopCount = MaximumVerses + 1,
            ColumnSet = new ColumnSet("new_name", "new_text", "new_code", "new_isactive", "statecode")
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, Active);
        query.Criteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumVerses)
            throw InvalidScope();
        var candidates = new List<VerseCandidate>(rows.Entities.Count);
        var identities = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            var reference = row.GetAttributeValue<string>("new_name");
            var text = row.GetAttributeValue<string>("new_text");
            if (row.LogicalName != VerseTable || row.Id == Guid.Empty || !identities.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                row.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: Yes } ||
                string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(text))
                throw InvalidScope();
            candidates.Add(new VerseCandidate(row.Id, reference, text));
        }
        return candidates.AsReadOnly();
    }

    /// <summary>將精確最近十節及 RowVersion 映射成單筆 Create 或 IfRowVersionMatches Update。</summary>
    private static OrganizationRequest BuildHistoryMutation(VerseHistorySnapshot history, string? rowVersion)
    {
        var name = $"Gs2VerseHistory:{history.Scope.ChurchId:N}:{history.ContactId:N}";
        var target = new Entity(HistoryTable)
        {
            ["new_name"] = name,
            ["new_tenantid"] = new EntityReference("account", history.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", history.ContactId),
            ["new_recentverseids"] = JsonSerializer.Serialize(history.RecentVerseIds)
        };
        if (rowVersion is null && history.RowId is null)
            return new CreateRequest { Target = target };
        if (rowVersion is null || history.RowId is not { } rowId)
            throw InvalidScope();
        target.Id = rowId;
        target.RowVersion = rowVersion;
        return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>組裝新收據 Create；無經文終態刻意省略 nullable verse Lookup。</summary>
    private static Entity BuildReceiptEntity(VerseReplyReceipt receipt, Guid channelId)
    {
        var entity = new Entity(ReceiptTable)
        {
            ["new_name"] = $"Gs2VerseReceipt:{receipt.OperationId:N}",
            ["new_tenantid"] = new EntityReference("account", receipt.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", receipt.ContactId),
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_operationid"] = receipt.OperationId.ToString("D"),
            ["new_selectionstatus"] = new OptionSetValue((int)receipt.Status),
            ["new_selectedon"] = receipt.SelectedAtUtc.UtcDateTime
        };
        if (receipt.VerseId is { } verseId)
            entity["new_verseid"] = new EntityReference(VerseTable, verseId);
        return entity;
    }

    /// <summary>將已核對原 receipt 的正式經文 ID 對應回本次 Reply 純值。</summary>
    private static CheckInVerseReply? ReadVerseReply(IOrganizationService service, ReceiptProjection projection,
        CancellationToken ct)
    {
        if (projection.Receipt.Status == VerseReplySelectionStatus.NoVerseAvailable)
            return null;
        var id = projection.VerseId ?? throw InvalidScope();
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(VerseTable, id, new ColumnSet("new_name", "new_text", "new_isactive", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: VerseTable, Id: var actual } || actual != id ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: Yes } ||
            string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_name")) ||
            string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_text")))
            throw InvalidScope();
        return new CheckInVerseReply(id, row.GetAttributeValue<string>("new_name")!,
            row.GetAttributeValue<string>("new_text")!);
    }

    /// <summary>將 SDK UTC 值壓到秒精度，避免 UserLocal 欄位的毫秒取整令原意圖讀回不相同。</summary>
    private static DateTimeOffset TruncateToSecond(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        return new DateTimeOffset(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond)), TimeSpan.Zero);
    }

    /// <summary>錯誤訊息固定，不包含 Contact、教會、Channel、事件鍵或經文正文。</summary>
    private static InvalidOperationException InvalidScope() => new("經文回覆資料列的權威範圍或內容不一致。");

    /// <summary>一次交易結果未知時攜帶原意圖純值供新租約讀回，不保存 SDK response 或 lease。</summary>
    private sealed class VerseReplyCommitUnknownException(VerseReplyReceipt intendedReceipt, Exception innerException)
        : Exception("經文原事件交易結果未知。", innerException)
    {
        /// <summary>原交易待核對的教會、Contact、Channel、選擇狀態及時間。</summary>
        internal VerseReplyReceipt IntendedReceipt { get; } = intendedReceipt;
    }

    /// <summary>合成或正式 SDK 查詢後的已驗唯一 receipt 投影。</summary>
    private sealed record ReceiptProjection(VerseReplyReceipt Receipt, Guid? VerseId);
    /// <summary>未知交易同鍵唯讀恢復結果。</summary>
    private sealed record ReceiptReadback(bool Found, CheckInVerseReply? Verse);
    /// <summary>有界正式經文候選，不保留 SDK Entity。</summary>
    private sealed record VerseCandidate(Guid Id, string Reference, string Text);
}
