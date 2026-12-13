/*
檔案整體說明
目的與定位：G2-1 CR-B-014 Prayer 的固定 goodshepherd20 Dataverse 資料端候選，實作 Core IPrayerSubmissionWriter。
主要功能與流程：每次以 Published metadata gate 起始，在同一教會 lease 取得已驗 F6／Webhook 提交時 authority
fences，先按全組織 OperationId 查原提交，再以 Tenant／Contact／UTC 十分鐘窗口做有界 Submission 查重，最後
將 Window generation RowVersion CAS／Create 與原 Submission Create 及 fence 放進單一交易。
未知提交先 fault／歸還原 lease，再以新 lease 只讀原 OperationId 及現有窗口；查無則回報原作業待對帳。
Window 僅存 generation，不重複保存代禱正文或時間。
使用邊界與維護：部署組織固定 goodshepherd20；scope／Contact／Channel／LINE 主體之授權必須由注入的
ID365PrayerSubmissionAuthorityFenceReader 在同一 service 讀取並回傳正確 RowVersion CAS。此介面沒有正式實作時
Host 不註冊本 writer。查重最多讀取 1001 列，超過 1000 即拒絕，避免把個資集合無界載入記憶體。D365 資料表欄鍵
仍屬 CR-B-014 暫定，GS-D15 保存期限未核定前不設 TTL、不清理。manager／pool 由 Host 擁有，lease 由共用 helper
逐次 fault／Dispose；本文、身份與 SDK 物件不跨呼叫保存。合成 SDK 測試不等同 Published readback 或 LiveGS2。
*/
using System.Globalization;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>固定測試組織的 CR-B-014 Prayer writer；未提供同交易 authority reader 時不得建構。</summary>
internal sealed class D365PrayerSubmissionWriter
    : IPrayerSubmissionWriter
{
    private const string SubmissionTable = "new_gs2prayersubmission";
    private const string WindowTable = "new_gs2prayerwindow";
    private const int MaximumRecentSubmissions = 1000;
    private const int Active = 0;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;
    private readonly ID365PrayerSubmissionAuthorityFenceReader authorityFences;

    /// <summary>借用 Host 組織 manager／時鐘及提交時權威讀取器；本服務不擁有其生命週期。</summary>
    internal D365PrayerSubmissionWriter(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IChurchClock clock, ID365PrayerSubmissionAuthorityFenceReader authorityFences)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.authorityFences = authorityFences ?? throw new ArgumentNullException(nameof(authorityFences));
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("Prayer writer 僅允許固定 goodshepherd20 部署。");
    }

    /// <summary>沿原 OperationId 寫入一次 Prayer；相同事件或十分鐘內相同 Contact 正文回傳 false。</summary>
    public Task<bool> TrySubmitAsync(PrayerSubmission submission, DateTimeOffset replayFromUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSubmission(submission, replayFromUtc);
        var now = clock.UtcNow.ToUniversalTime();
        if (submission.SubmittedAtUtc > now.AddSeconds(1) || replayFromUtc > submission.SubmittedAtUtc ||
            submission.SubmittedAtUtc - replayFromUtc != TimeSpan.FromMinutes(10))
            throw InvalidSubmission();

        // Dataverse UserLocal 讀回為秒級時，提交時刻與窗口下界必須同精度，否則整秒邊界會漏掉有效重送。
        submission = submission with { SubmittedAtUtc = NormalizeToSecond(submission.SubmittedAtUtc) };
        replayFromUtc = NormalizeToSecond(replayFromUtc);

        try
        {
            var created = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => ExecuteAttempt(service, submission, replayFromUtc, cancellationToken), cancellationToken);
            return Task.FromResult(created);
        }
        catch (PrayerCommitUnknownException unknown)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cause = unknown.InnerException ?? unknown;
            try
            {
                var confirmed = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => RecoverOriginalOperation(service, unknown.IntendedValue, cancellationToken), cancellationToken);
                if (confirmed)
                    return Task.FromResult(true);
            }
            catch (Exception readFailure) when (!cancellationToken.IsCancellationRequested)
            {
                cause = new AggregateException(cause, readFailure);
            }
            cancellationToken.ThrowIfCancellationRequested();
            throw new DailyPrayerReconciliationRequiredException(cause);
        }
    }

    /// <summary>在 metadata／資料列 I/O 前驗固定組織、已驗來源與精確十分鐘 UTC 窗口。</summary>
    private static void ValidateSubmission(PrayerSubmission submission, DateTimeOffset replayFromUtc)
    {
        if (submission is null || submission.Scope.OrganizationId != D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization ||
            submission.Scope.ChurchId == Guid.Empty || submission.ContactId == Guid.Empty ||
            submission.OperationId == Guid.Empty || submission.Origin is null ||
            submission.Origin.OperationId != submission.OperationId ||
            string.IsNullOrWhiteSpace(submission.Body) || submission.Body.Length > 2000 ||
            submission.Body.Any(char.IsControl) || submission.SubmittedAtUtc == default ||
            submission.SubmittedAtUtc.Offset != TimeSpan.Zero || replayFromUtc.Offset != TimeSpan.Zero ||
            replayFromUtc != submission.SubmittedAtUtc.AddMinutes(-10))
            throw InvalidSubmission();
        if (submission.Scope.OrganizationId == Guid.Empty || submission.Scope.ChurchId == Guid.Empty)
            throw InvalidSubmission();
        submission.Origin.Validate(submission.Scope.OrganizationId);
    }

    /// <summary>每次嘗試在一筆 lease 中重驗 schema／權限、讀原事件及窗口，再原子保存 fence、CAS 與提交列。</summary>
    private bool ExecuteAttempt(IOrganizationService service, PrayerSubmission submission,
        DateTimeOffset replayFromUtc, CancellationToken cancellationToken)
    {
        RequireReadySchema(service);
        var fences = authorityFences.ReadFences(service, CreateAuthorityContext(submission), cancellationToken);
        D365G2WriterTransactionCandidates.EnsurePrayerAuthorityFences(fences);
        var plan = PlanRows(service, submission, replayFromUtc, cancellationToken);
        if (plan is null)
            return false;
        var (value, windowMutation, submissionCreate) = plan.Value;
        try
        {
            PersistAuthorized(service, value, fences, windowMutation,
                submissionCreate, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PrayerCommitUnknownException(value, error);
        }
        return true;
    }

    /// <summary>
    /// 在已驗部署及租約內讀取原鍵並規劃兩筆相依異動。只回傳候選，不執行交易或授予權限。
    /// 產品呼叫端必須先驗權威並將四個版本條件與這兩筆操作一起提交。重送時不產生異動。
    /// </summary>
    internal static (D365PrayerTransactionValue Value, OrganizationRequest Window, CreateRequest Submission)?
        PlanRows(IOrganizationService service, PrayerSubmission submission, DateTimeOffset replayFromUtc,
            CancellationToken cancellationToken)
    {
        ValidateSubmission(submission, replayFromUtc);
        var existing = ReadSubmission(service, submission.Scope, submission.ContactId, submission.Origin,
            submission.Body, cancellationToken);
        if (existing is not null)
            return null;

        if (HasRecentMatchingBody(service, submission, replayFromUtc, cancellationToken))
            return null;

        var window = ReadWindow(service, submission.Scope.ChurchId, submission.ContactId, cancellationToken);
        var previous = window?.Generation;
        if (previous == long.MaxValue)
            throw InvalidSubmission();
        var generation = previous is null ? 1 : previous.Value + 1;
        var value = CreateValue(submission, generation, previous);
        return (value, CreateWindowMutation(value, window), CreateSubmission(value));
    }

    /// <summary>只憑相同原操作收據和已推進的窗口確認提交。相同本文可能來自別的事件，不能替代原鍵。</summary>
    private bool RecoverOriginalOperation(IOrganizationService service, D365PrayerTransactionValue value,
        CancellationToken cancellationToken)
    {
        RequireReadySchema(service);
        var currentFences = authorityFences.ReadFences(service,
            new D365PrayerAuthorityContext(value.Scope, value.ContactId, value.Origin), cancellationToken);
        D365G2WriterTransactionCandidates.EnsurePrayerAuthorityFences(currentFences);
        var existing = ReadSubmission(service, value.Scope, value.ContactId, value.Origin,
            value.Body, cancellationToken);
        return existing is not null &&
            ReadWindow(service, value.Scope.ChurchId, value.ContactId, cancellationToken)?.Generation >= value.Generation;
    }

    /// <summary>確認兩張表及父關聯完全符合 CR-B-014 暫定 Published metadata gate。</summary>
    private void RequireReadySchema(IOrganizationService service)
    {
        var schema = D365PrayerSubmissionSchemaCapability.Read(service, deployment.OrganizationId);
        if (!schema.IsReady)
            throw new InvalidOperationException("CR-B-014 Prayer Published metadata gate 未就緒。");
    }

    /// <summary>以全組織 OperationId 讀原提交並逐欄比對，未知或範圍衝突不以新鍵續建。</summary>
    internal static Entity? ReadSubmissionForStorage(IOrganizationService service, D365PrayerTransactionValue value,
        CancellationToken cancellationToken) => ReadSubmission(service, value.Scope, value.ContactId, value.Origin,
            value.Body, cancellationToken);

    private static Entity? ReadSubmission(IOrganizationService service, AttendanceScope scope, Guid contactId,
        PrayerSubmissionOrigin origin, string body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(SubmissionTable)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_operationid", "new_tenantid", "new_contactid",
                "new_channelid", "new_body", "new_submittedon", "statecode")
        };
        query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, origin.OperationId.ToString("D"));
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidSubmission();
        if (rows.Entities.Count == 0)
            return null;

        var row = rows.Entities[0];
        if (!MatchesSubmission(row, scope, contactId, origin, body))
            throw InvalidSubmission();
        return row;
    }

    /// <summary>由 D365 依教會、Contact 與 UTC 下界篩選，最多讀一千筆，再以 ordinal 本文比對。</summary>
    private static bool HasRecentMatchingBody(IOrganizationService service, PrayerSubmission submission,
        DateTimeOffset replayFromUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(SubmissionTable)
        {
            TopCount = MaximumRecentSubmissions + 1,
            ColumnSet = new ColumnSet("new_operationid", "new_tenantid", "new_contactid", "new_channelid",
                "new_body", "new_submittedon", "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, submission.Scope.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, submission.ContactId);
        query.Criteria.AddCondition("new_submittedon", ConditionOperator.GreaterEqual, replayFromUtc.UtcDateTime);
        query.Criteria.AddCondition("new_submittedon", ConditionOperator.LessEqual, submission.SubmittedAtUtc.UtcDateTime);
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumRecentSubmissions)
            throw InvalidSubmission();

        var identities = new HashSet<Guid>();
        var bodyMatched = false;
        foreach (var row in rows.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operationText = row.GetAttributeValue<string>("new_operationid");
            if (!Guid.TryParseExact(operationText, "D", out var operationId) || operationId == Guid.Empty ||
                operationText != operationId.ToString("D") || !identities.Add(row.Id) ||
                row.Id == Guid.Empty || row.LogicalName != SubmissionTable ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: "account", Id: var tenant } || tenant != submission.Scope.ChurchId ||
                row.GetAttributeValue<EntityReference>("new_contactid") is not
                    { LogicalName: "contact", Id: var contact } || contact != submission.ContactId ||
                row.GetAttributeValue<string>("new_channelid") is not { Length: > 0 and <= 20 } channel ||
                channel.Any(character => character is < '0' or > '9') ||
                row.GetAttributeValue<DateTime?>("new_submittedon") is not { } submittedOn ||
                submittedOn == default || submittedOn.Kind == DateTimeKind.Local ||
                row.GetAttributeValue<string>("new_body") is not { Length: > 0 and <= 2000 } storedBody)
                throw InvalidSubmission();

            var storedUtc = DateTime.SpecifyKind(submittedOn, DateTimeKind.Utc);
            if (storedUtc > submission.SubmittedAtUtc.UtcDateTime.AddSeconds(1))
                throw InvalidSubmission();
            if (storedUtc < replayFromUtc.UtcDateTime)
                throw InvalidSubmission();
            bodyMatched |= string.Equals(storedBody, submission.Body, StringComparison.Ordinal);
        }
        return bodyMatched;
    }

    /// <summary>讀 Contact Window 唯一 Active row，嚴格驗證固定鍵、正 D19 版本及 SDK RowVersion。</summary>
    internal static PrayerWindow? ReadWindow(IOrganizationService service, Guid churchId, Guid contactId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(WindowTable)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_contactid", "new_generation", "statecode",
                "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidSubmission();
        if (rows.Entities.Count == 0)
            return null;

        var row = rows.Entities[0];
        var generationText = row.GetAttributeValue<string>("new_generation");
        if (row.LogicalName != WindowTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenant } || tenant != churchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not
                { LogicalName: "contact", Id: var contact } || contact != contactId ||
            row.GetAttributeValue<string>("new_name") != $"Gs2PrayerWindow:{churchId:N}:{contactId:N}" ||
            !TryReadGeneration(generationText, out var generation) ||
            row.RowVersion is not { Length: > 0 and <= 19 } rowVersion)
            throw InvalidSubmission();
        return new PrayerWindow(row.Id, rowVersion, generation);
    }

    /// <summary>建立或 RowVersion CAS 更新只含 Name／Tenant／Contact／generation 的 Window mutation。</summary>
    private static OrganizationRequest CreateWindowMutation(D365PrayerTransactionValue value, PrayerWindow? existing)
    {
        var row = new Entity(WindowTable)
        {
            ["new_name"] = $"Gs2PrayerWindow:{value.Scope.ChurchId:N}:{value.ContactId:N}",
            ["new_tenantid"] = new EntityReference("account", value.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", value.ContactId),
            ["new_generation"] = value.Generation.ToString("D19", CultureInfo.InvariantCulture)
        };
        if (existing is null)
            return new CreateRequest { Target = row };
        row.Id = existing.Id;
        row.RowVersion = existing.RowVersion;
        return new UpdateRequest
        {
            Target = row,
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>新意圖以唯一原 OperationId 建立；資料列 Audit=true，故不另保存正文副本於 Window。</summary>
    private static CreateRequest CreateSubmission(D365PrayerTransactionValue value)
    {
        var target = new Entity(SubmissionTable)
        {
            ["new_name"] = $"Gs2PrayerSubmission:{value.Origin.OperationId:N}",
            ["new_operationid"] = value.Origin.OperationId.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", value.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", value.ContactId),
            ["new_channelid"] = value.Origin.ChannelId,
            ["new_body"] = value.Body,
            ["new_submittedon"] = NormalizeToSecond(value.SubmittedAtUtc).UtcDateTime
        };
        return new CreateRequest { Target = target };
    }

    /// <summary>確認原事件列與當次資料完全一致，防止以碰撞 operation key 洩露或改寫其他 Contact 的本文。</summary>
    private static bool MatchesSubmission(Entity row, AttendanceScope scope, Guid contactId,
        PrayerSubmissionOrigin origin, string body)
    {
        if (row.LogicalName != SubmissionTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<string>("new_name") != $"Gs2PrayerSubmission:{origin.OperationId:N}" ||
            row.GetAttributeValue<string>("new_operationid") != origin.OperationId.ToString("D") ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenant } || tenant != scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not
                { LogicalName: "contact", Id: var owner } || owner != contactId ||
            row.GetAttributeValue<string>("new_channelid") != origin.ChannelId ||
            row.GetAttributeValue<string>("new_body") != body ||
            row.GetAttributeValue<DateTime?>("new_submittedon") is not { } submittedOn ||
            submittedOn == default || submittedOn.Kind == DateTimeKind.Local)
            return false;
        return true;
    }

    /// <summary>組成符合 CR-B-014 builder 的純候選；業務 generation 與 SDK RowVersion 保持分離。</summary>
    private static D365PrayerTransactionValue CreateValue(PrayerSubmission submission, long generation,
        long? previousGeneration) => new(submission.Scope, submission.ContactId, submission.Origin, submission.Body,
        NormalizeToSecond(submission.SubmittedAtUtc), generation, previousGeneration);

    /// <summary>建立不含正文的 fence reader context，避免授權層接觸或保留個人提交內容。</summary>
    private static D365PrayerAuthorityContext CreateAuthorityContext(PrayerSubmission submission) =>
        new(submission.Scope, submission.ContactId, submission.Origin);

    /// <summary>只接受恰 19 個 ASCII 數字、正值且無溢位的 D19 generation。</summary>
    private static bool TryReadGeneration(string? value, out long generation)
    {
        generation = 0;
        return value is { Length: 19 } && value.All(character => character is >= '0' and <= '9') &&
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out generation) && generation > 0 &&
            value == generation.ToString("D19", CultureInfo.InvariantCulture);
    }

    /// <summary>統一 D365 UserLocal 秒級讀回，並保留 UTC offset=0。</summary>
    private static DateTimeOffset NormalizeToSecond(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        var ticks = utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond;
        return new DateTimeOffset(new DateTime(ticks, DateTimeKind.Utc));
    }

    /// <summary>固定錯誤訊息不輸出祈禱正文、Contact、教會、Channel 或 OperationId。</summary>
    private static InvalidOperationException InvalidSubmission() =>
        new("Prayer submission scope, key, generation, or stored row is inconsistent.");

    /// <summary>交易已送入 SDK 但無法確認終態；只攜帶當次 operation 於同步 recovery 使用。</summary>
    private sealed class PrayerCommitUnknownException(D365PrayerTransactionValue intendedValue, Exception innerException)
        : Exception("Prayer submission awaits original-operation reconciliation.", innerException)
    {
        /// <summary>唯讀復原用的本次操作候選，不保留 SDK service、lease 或跨請求狀態。</summary>
        internal D365PrayerTransactionValue IntendedValue { get; } = intendedValue;
    }

    /// <summary>已讀回的 Contact Window 正式 ID、RowVersion 與業務 generation。</summary>
    internal sealed record PrayerWindow(Guid Id, string RowVersion, long Generation);

    /// <summary>將真實 authority fences、Window CAS/Create 與原 OperationId Submission Create 原子提交並讀回。</summary>
    private static void PersistAuthorized(IOrganizationService service, D365PrayerTransactionValue value,
        IReadOnlyList<D365PrayerAuthorityFence> fences, OrganizationRequest windowMutation,
        CreateRequest submissionCreate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        var transaction = D365G2WriterTransactionCandidates.BuildPrayer(value, fences, submissionCreate, windowMutation);
        PersistTransaction(service, transaction, value, cancellationToken);
    }

    /// <summary>
    /// 只供受鎖 LiveGS2 驗證 Prayer 自有資料列的持久交易與讀回。
    /// 本方法不驗證或授予產品授權，不接受 request 身分作 authority，也不供 Host 或業務流程呼叫。
    /// 產品 writer 仍只能沿 TrySubmitAsync 先讀真實 authority，再使用 PersistAuthorized。
    /// </summary>
    internal static void PersistOwnedRowsForVerification(IOrganizationService service,
        D365PrayerTransactionValue value, OrganizationRequest windowMutation, CreateRequest submissionCreate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Scope.OrganizationId != D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization ||
            value.Scope.ChurchId == Guid.Empty || value.ContactId == Guid.Empty ||
            value.Origin.OperationId == Guid.Empty)
            throw new InvalidOperationException("Prayer persistence verification is limited to the fixed goodshepherd20 test organization.");
        var requests = new OrganizationRequestCollection { windowMutation, submissionCreate };
        var transaction = new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
        PersistTransaction(service, transaction, value, cancellationToken);
    }

    /// <summary>交易成功後以原 OperationId 與 Contact Window 讀回確認，結果未知交上層原鍵對帳。</summary>
    private static void PersistTransaction(IOrganizationService service, ExecuteTransactionRequest transaction,
        D365PrayerTransactionValue value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (service.Execute(transaction) is not ExecuteTransactionResponse)
            throw new InvalidOperationException("Prayer atomic transaction response type is invalid.");
        cancellationToken.ThrowIfCancellationRequested();
        var submitted = D365PrayerSubmissionWriter.ReadSubmissionForStorage(service, value, cancellationToken);
        var currentWindow = D365PrayerSubmissionWriter.ReadWindow(service, value.Scope.ChurchId,
            value.ContactId, cancellationToken);
        if (submitted is null || currentWindow is null || currentWindow.Generation < value.Generation)
            throw new InvalidOperationException("Prayer submission or its window generation was not read back.");
    }
}
