/*
檔案整體說明
目的與定位：M1 機器預演的好牧人 c001 推播正向與合成非會員負向驗收。
主要功能與流程：同輪先核對 F12 已確認租戶、T01 與唯一測試會友，再保全兩次發送事件；透過共用 F5 Gateway，依獨立 HTTP 觀察與正式列建立清理候選。跨程序清理須重驗原意圖、兩份終態收據及當下資料版本。一次同組織交易只刪原兩筆，寫前落檔；交易後由獨立租約以正式主鍵及批次鍵核對零殘留才落確認。
使用邊界與維護：呼叫端持測試資源鎖，以已核身的 T01 與固定測試組織組合依賴。輸出不保留 LINE 身分或內容；未知提交保留證據，禁止同輪重送。準備入口只讀；清理入口限既有兩筆機器預演資料，不重送、不修改租戶或呼叫 LINE。未知結果保留寫前收據，不自動再次刪除。
資源與隔離：收據各自有容量上限，單次讀完即關閉檔案；唯讀 SDK 租約於讀回後釋放，不與發送共用。呼叫端持有有界傳輸及取消期限，等 SDK 返回後才收回租約；Gateway 與觀察器由呼叫端單輪持有和排空。清理交易結束先關寫入租約，再以獨立有界期限驗回，已回應的交易不因 caller 晚取消而漏驗。離線測試驗寫前證據、兩筆原子條件刪除及殘留拒絕，不作為實機通過證據。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定 c001 的兩階段機器預演，清理交易由外層驗收執行。</summary>
internal static class M1ShepherdMachinePush
{
    private const string OrganizationName = "goodshepherd20";
    private const string TenantCode = "c001";
    private const string Product = F5PushLiveRecordProof.Product;
    private const string Channel = F5PushLiveRecordProof.Channel;
    private const string IntentSuffix = ".machine-push-intent.json";
    private const string AcceptedSuffix = ".machine-push-accepted.json";
    private const string RejectedSuffix = ".machine-push-rejected.json";
    private const string CleanupIntentSuffix = ".machine-push-cleanup-intent.json";
    private const string CleanupConfirmedSuffix = ".machine-push-cleanup-confirmed.json";

    /// <summary>只接受完整收據；像 HTTP 零次或 null 雜湊等有效預設值也必須有欄位。</summary>
    private static readonly JsonSerializerOptions ReceiptJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true
    };

    /// <summary>合成外部會友只用於預期拒絕的固定案例，須先確認 c001 內沒有此身分。</summary>
    private const string SyntheticNonMember = "U00000000000000000000000000000000";

    /// <summary>
    /// 先在新的唯讀租約核實測試租戶與兩個收件範圍，再依固定事件順序使用原 Gateway。
    /// 呼叫端須獨占已釘住 T01 的觀察器與本輪傳輸，持有資源鎖直到回收所有租約。
    /// 任一未知提交、讀回不全或取消即停止，寫前收據保留以便按原批次鍵對帳。
    /// </summary>
    internal static async Task<DeleteRequest[]> RunAsync(string evidenceRoot, string tenantRoot, Guid run,
        OrganizationDefinition target, Guid organization, string phone, IOrganizationConnector connector,
        ILinePushGateway gateway, BLinePushLiveObservation observation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(observation);
        ct.ThrowIfCancellationRequested();
        RequireScope(evidenceRoot, tenantRoot, run, target, organization);
        if (phone is not { Length: 33 } || phone[0] != 'U' ||
            !phone.Skip(1).All(char.IsAsciiHexDigitLower) || phone == SyntheticNonMember)
            throw Rejected();

        var token = run.ToString("N");
        var intent = token + IntentSuffix;
        var acceptedReceipt = token + AcceptedSuffix;
        var rejectedReceipt = token + RejectedSuffix;
        foreach (var name in new[] { intent, acceptedReceipt, rejectedReceipt })
        {
            var path = Path.Combine(evidenceRoot, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path)) throw new IOException("M1 machine push evidence already exists.");
        }
        if (observation.Snapshot.Attempts != 0) throw Rejected();

        var manifest = ReadManifest(tenantRoot);
        var contacts = manifest.Records.Where(row => row.EntityLogicalName == "contact").Take(2).ToArray();
        if (contacts.Length != 1) throw Rejected();

        using (var lease = OpenVerified(connector, target, organization, ct))
            VerifyRecipients(new ReadOnlyOrganizationService(lease.Service), manifest.TenantId, contacts[0].Id, phone, tenantRoot, ct);

        var accepted = MakeOperation(token, manifest.TenantId, PushRejectedReason.None);
        var rejected = MakeOperation(token, manifest.TenantId, PushRejectedReason.ForeignRecipient);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(evidenceRoot, intent, new Intent(run, organization, Product, Channel, accepted, rejected));

        var scope = new PushScope(Product, Channel, manifest.TenantId, "", null);
        var acceptedDelete = await SendAndReadAsync(accepted, phone, acceptedReceipt, Guid.Empty).ConfigureAwait(false);
        var rejectedDelete = await SendAndReadAsync(rejected, SyntheticNonMember, rejectedReceipt, acceptedDelete.Target.Id).ConfigureAwait(false);
        return [acceptedDelete, rejectedDelete];

        async Task<DeleteRequest> SendAndReadAsync(Operation operation, string recipient, string receipt, Guid knownRecord)
        {
            ct.ThrowIfCancellationRequested();
            var before = observation.Snapshot.Attempts;
            var result = await gateway.SendAsync(scope, [recipient], [new TextMessage("三大產品共通層 M1 測試")],
                MessageCategory.Transactional, operation.Correlation, ct).ConfigureAwait(false);
            var after = observation.Snapshot;
            var attempts = after.Attempts - before;
            string? requestHash = null;
            Guid record;
            if (operation.Reason == PushRejectedReason.None)
            {
                var proof = F9ApprovalLiveEvidence.RequireDelivery(result.AcceptedRecipientCount, result.RequiresReconciliation,
                    result.RejectedReason, result.Batches, attempts, after.Status, after.RequestIds);
                record = proof.RecordId;
                requestHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(proof.RequestId)));
            }
            else if (result.RejectedReason != operation.Reason ||
                !F7PublicLogoFailurePolicy.TryGetRejectedRecord(result.AcceptedRecipientCount, result.RequiresReconciliation,
                    result.RejectedReason, result.Batches, attempts, out record))
                throw Rejected();

            if (record == Guid.Empty || record == knownRecord) throw Rejected();

            // Gateway 已確認。用獨立有界期限保全正式結果，晚到取消在下一次發送前生效。
            using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var readLease = OpenVerified(connector, target, organization, readDeadline.Token);
            var delete = ReadBatch(new ReadOnlyOrganizationService(readLease.Service), operation, record, readDeadline.Token);
            _ = SchemaFiles.WriteNew(evidenceRoot, receipt, new Receipt(run, organization, Product, Channel, operation,
                record, delete.Target.RowVersion, attempts, requestHash));
            return delete;
        }
    }

    /// <summary>
    /// 從操作開始前的意圖及兩份終態收據重建原回合候選。全套收據先恢復至已確認的 F12 租戶範圍，
    /// 再借獨占唯讀租約校驗當下正式列。呼叫端持有測試資源鎖及有界 SDK 傳輸期限。
    /// 任一步驟異常不回傳部分候選，也不執行刪除或重新發送。
    /// </summary>
    internal static DeleteRequest[] PrepareCleanup(string evidenceRoot, string tenantRoot, Guid run,
        OrganizationDefinition target, Guid organization, IOrganizationConnector connector, CancellationToken ct) =>
        PrepareCleanupCore(evidenceRoot, tenantRoot, run, target, organization, connector, ct)
            .Select(static item => item.Request).ToArray();

    /// <summary>
    /// 手機階段結束後，由持測試資源鎖的 M1 呼叫端清理 c001 的機器預演兩筆發送紀錄。
    /// 只接受原始產物和目前正式列；先保存兩筆精確候選，再做一次同組織條件交易。
    /// 寫前收據存在時一律不再送出，異常交由原回合對帳，不代替其餘 M1 記錄及租戶清理。
    /// </summary>
    internal static void DeleteMachineRecords(string evidenceRoot, string tenantRoot, Guid run,
        OrganizationDefinition target, Guid organization, IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        RequireScope(evidenceRoot, tenantRoot, run, target, organization);
        var attempt = run.ToString("N") + CleanupIntentSuffix;
        var completion = run.ToString("N") + CleanupConfirmedSuffix;
        foreach (var name in new[] { attempt, completion })
        {
            var path = Path.Combine(evidenceRoot, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path)) throw Rejected();
        }

        var candidates = PrepareCleanupCore(evidenceRoot, tenantRoot, run, target, organization, connector, ct);
        var request = new ExecuteTransactionRequest
        {
            Requests = new OrganizationRequestCollection { candidates[0].Request, candidates[1].Request },
            ReturnResponses = true
        };
        var evidence = new
        {
            Run = run, Organization = organization, Product, Channel,
            Records = candidates.Select(static item => new
            {
                item.Request.Target.Id, item.Request.Target.RowVersion, item.BatchKey
            }).ToArray()
        };

        using (var write = OpenVerified(connector, target, organization, ct))
        {
            ct.ThrowIfCancellationRequested();
            _ = SchemaFiles.WriteNew(evidenceRoot, attempt, evidence);
            ct.ThrowIfCancellationRequested();
            var result = write.Service.Execute(request);
            if (result is not ExecuteTransactionResponse transaction ||
                transaction.Responses is not { Count: 2 } responses || responses.Any(static item => item is not DeleteResponse))
                throw Rejected();
        }

        // 已送交易不可依 caller 晚取消宣稱未寫入。只用新的唯讀租約在獨立期限內核對，未知結果不重送。
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        using (var verification = OpenVerified(connector, target, organization, deadline.Token))
        {
            var service = new ReadOnlyOrganizationService(verification.Service);
            foreach (var candidate in candidates)
                RequireAbsent(service, candidate.Request.Target.Id, candidate.BatchKey, deadline.Token);
        }
        _ = SchemaFiles.WriteNew(evidenceRoot, completion, evidence);
    }

    /// <summary>一次載入兩份原發送終態；只在資料鍵、組織、租戶及發送時版本全等時，交付兩份清理候選。</summary>
    private static CleanupCandidate[] PrepareCleanupCore(string evidenceRoot, string tenantRoot, Guid run,
        OrganizationDefinition target, Guid organization, IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        RequireScope(evidenceRoot, tenantRoot, run, target, organization);
        var manifest = ReadManifest(tenantRoot);
        var token = run.ToString("N");
        var accepted = MakeOperation(token, manifest.TenantId, PushRejectedReason.None);
        var rejected = MakeOperation(token, manifest.TenantId, PushRejectedReason.ForeignRecipient);
        var intent = ReadEvidence<Intent>(evidenceRoot, token + IntentSuffix);
        if (!InScope(intent.Run, intent.Organization, intent.Product, intent.Channel) ||
            intent.Accepted != accepted || intent.Rejected != rejected)
            throw Rejected();

        var sent = ReadEvidence<Receipt>(evidenceRoot, token + AcceptedSuffix);
        var refused = ReadEvidence<Receipt>(evidenceRoot, token + RejectedSuffix);
        if (!MatchesReceipt(sent, accepted, 1) || !MatchesReceipt(refused, rejected, 0) ||
            sent.Record == refused.Record ||
            sent.RequestIdSha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigitUpper) ||
            refused.RequestIdSha256 is not null)
            throw Rejected();

        using var lease = OpenVerified(connector, target, organization, ct);
        var service = new ReadOnlyOrganizationService(lease.Service);
        var sentDelete = ReadOriginal(sent, accepted);
        var refusedDelete = ReadOriginal(refused, rejected);
        ct.ThrowIfCancellationRequested();
        return [sentDelete, refusedDelete];

        bool InScope(Guid receiptRun, Guid receiptOrg, string receiptProduct, string receiptChannel) =>
            receiptRun == run && receiptOrg == organization && receiptProduct == Product && receiptChannel == Channel;

        bool MatchesReceipt(Receipt receipt, Operation operation, int attempts) =>
            InScope(receipt.Run, receipt.Organization, receipt.Product, receipt.Channel) &&
            receipt.Operation == operation && receipt.Record != Guid.Empty && receipt.HttpAttempts == attempts &&
            IsRowVersion(receipt.RowVersion);

        CleanupCandidate ReadOriginal(Receipt receipt, Operation operation)
        {
            var candidate = ReadBatch(service, operation, receipt.Record, ct);
            if (candidate.Target.RowVersion != receipt.RowVersion) throw Rejected();
            return new(candidate, operation.BatchKey);
        }
    }

    /// <summary>以主鍵或批次鍵查殘留，偵測替換正式 ID 的同批資料；不用刪除回應代替獨立讀回。</summary>
    internal static void RequireAbsent(ReadOnlyOrganizationService service, Guid record, string batchKey, CancellationToken ct)
    {
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_sendrecordid"),
            Criteria = new FilterExpression(LogicalOperator.Or)
        };
        query.Criteria.AddCondition("new_sendrecordid", ConditionOperator.Equal, record);
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, batchKey);
        ct.ThrowIfCancellationRequested();
        var remaining = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (remaining is null || remaining.MoreRecords || remaining.Entities.Count != 0) throw Rejected();
    }

    /// <summary>只接受核定測試端點、組織主鍵、非空回合及正式絕對目錄。</summary>
    private static void RequireScope(string evidenceRoot, string tenantRoot, Guid run, OrganizationDefinition target, Guid organization)
    {
        if (target is not { Name: OrganizationName, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
            organization == Guid.Empty || run == Guid.Empty || !Path.IsPathFullyQualified(evidenceRoot) ||
            !Path.IsPathFullyQualified(tenantRoot))
            throw Rejected();
    }

    /// <summary>讀取固定 c001 的 F12 清冊，直到確證建立才可當作本輪的正式租戶來源。</summary>
    private static TestTenantManifest ReadManifest(string tenantRoot)
    {
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantRoot, "test-tenants"));
        var manifest = TestTenantManifest.Load(tenantRoot, OrganizationName, TenantCode);
        if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed)
            throw Rejected();
        return manifest;
    }

    /// <summary>從核定目錄讀取單一完整收據，拒絕連結、遺失、重複欄位與超限。離開即釋放檔案。</summary>
    private static T ReadEvidence<T>(string root, string fileName) where T : class
    {
        var path = Path.Combine(root, fileName);
        SchemaDeploymentCli.EnsureNoLinks(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var document = JsonDocument.Parse(stream,
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            return document.RootElement.Deserialize<T>(ReceiptJson) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw new InvalidDataException("M1 machine push evidence could not be read.", failure);
        }
    }

    /// <summary>每次建立新租約宜短且獨佔。驗證失敗也必須處置，保留底層主要故障與清理故障。</summary>
    internal static OrganizationLease OpenVerified(IOrganizationConnector connector, OrganizationDefinition target,
        Guid organization, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lease = connector.Connect(OrganizationName);
        try
        {
            var service = new ReadOnlyOrganizationService(lease.Service);
            ProductionGuard.VerifyServer(service, target, ct);
            var response = service.Execute(new WhoAmIRequest());
            ct.ThrowIfCancellationRequested();
            if (response is not WhoAmIResponse who || who.OrganizationId != organization || who.UserId == Guid.Empty)
                throw Rejected();
            return lease;
        }
        catch (Exception failure)
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    /// <summary>核實正式會友與租戶之前不進入發送。只比對核定手機值，所查資料不持久化或跨輪保留。</summary>
    private static void VerifyRecipients(ReadOnlyOrganizationService service, Guid tenant, Guid contactId,
        string phone, string tenantRoot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", tenant,
            new ColumnSet("accountid", "new_tenantcode", "statecode", "new_istenant", "new_istesttenant"));
        if (account is null || account.LogicalName != "account" || account.Id != tenant ||
            !Matches(account, "accountid", tenant) || !Matches(account, "new_tenantcode", TenantCode) ||
            !Choice(account, "statecode", 0) || !Choice(account, "new_istenant", 100000001) ||
            !Choice(account, "new_istesttenant", 100000001) ||
            new TestTenantService(service, OrganizationName, Product, tenantRoot).ReadChannelKey(TenantCode, ct) != Channel)
            throw Rejected();

        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", contactId,
            new ColumnSet("contactid", "parentcustomerid", "statecode", "new_lineid"));
        if (contact is null || contact.LogicalName != "contact" || contact.Id != contactId ||
            !Matches(contact, "contactid", contactId) || !ParentIs(contact, "parentcustomerid", tenant) ||
            !Choice(contact, "statecode", 0) || !Matches(contact, "new_lineid", phone))
            throw Rejected();

        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("contact") { TopCount = 1, ColumnSet = new ColumnSet("contactid") };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, SyntheticNonMember);
        var foreign = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (foreign is null || foreign.MoreRecords || foreign.Entities.Count != 0) throw Rejected();
    }

    /// <summary>只使用具名事件與原正式租戶，負案使用 F5 專用的 -1 批次並要求零 HTTP。</summary>
    private static Operation MakeOperation(string run, Guid tenant, PushRejectedReason reason)
    {
        var index = reason == PushRejectedReason.None ? 0 : -1;
        var phase = reason == PushRejectedReason.None ? "accepted" : "foreign";
        var correlation = "m1-" + run + "-c001-" + phase;
        return new(tenant, correlation, SendBatchKeys.Create(Product, Channel, tenant, correlation, index), index, reason);
    }

    /// <summary>只讀精確批次。完整驗證後以它當下的正式版本產生候選，任何缺列或重複均拒絕。</summary>
    internal static DeleteRequest ReadBatch(ReadOnlyOrganizationService service, Operation operation, Guid record, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName) { TopCount = 2, ColumnSet = F5PushLiveRecordProof.Columns() };
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, operation.BatchKey);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 1) throw Rejected();

        var row = result.Entities[0];
        var accepted = operation.Reason == PushRejectedReason.None;
        var outcome = accepted ? SendRecordOutcome.Accepted : SendRecordOutcome.Rejected;
        if (row is null || row.LogicalName != F5PushLiveRecordProof.EntityName || row.Id != record ||
            !Matches(row, "new_sendrecordid", record) || !ParentIs(row, "new_tenant", operation.Tenant) ||
            !Matches(row, "new_product", Product) || !Matches(row, "new_channelkey", Channel) ||
            !Matches(row, "new_batchindex", operation.Index) || !Matches(row, "new_batchcount", 1) ||
            !Matches(row, "new_correlationid", operation.Correlation) || !Matches(row, "new_batchkey", operation.BatchKey) ||
            !Matches(row, "new_recipientcount", 1) || !Matches(row, "new_messagecount", 1) ||
            !Choice(row, "new_category", (int)MessageCategory.Transactional) ||
            !Choice(row, "new_result", (int)outcome) || !Matches(row, "new_attempts", accepted ? 1 : 0) ||
            !Equals(row.Attributes.TryGetValue("new_errorcode", out var error) ? error : null, accepted ? null : operation.Reason.ToString()) ||
            !IsRowVersion(row.RowVersion))
            throw Rejected();

        return new DeleteRequest
        {
            Target = new EntityReference(F5PushLiveRecordProof.EntityName, record) { RowVersion = row.RowVersion },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>僅接受正式正整數版本；保留原字串做 CAS，拒絕補零或缺值。</summary>
    private static bool IsRowVersion(string? version) =>
        version is { Length: >= 1 and <= 20 } && version[0] != '0' &&
        ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) && serial != 0;

    /// <summary>欄位須實際存在並全等，拒絕把未投影的整數當成功。</summary>
    private static bool Matches<T>(Entity row, string field, T expected) =>
        row.Attributes.TryGetValue(field, out var value) && Equals(value, expected);

    /// <summary>只認 SDK 的已知選項型別，避免缺值與零互換。</summary>
    private static bool Choice(Entity row, string field, int expected) =>
        row.Attributes.TryGetValue(field, out var value) && value is OptionSetValue choice && choice.Value == expected;

    /// <summary>lookup 實體及正式 ID 均須核對，不以顯示名稱繫結。</summary>
    private static bool ParentIs(Entity row, string field, Guid tenant) =>
        row.Attributes.TryGetValue(field, out var value) && value is EntityReference { LogicalName: "account" } parent && parent.Id == tenant;

    /// <summary>固定診斷不回顯收件人或資料列。</summary>
    private static InvalidDataException Rejected() => new("M1 Shepherd machine push scope or evidence is incomplete.");

    /// <summary>本輪正式租戶與固定操作鍵，提供只讀對帳，不持有聯絡資料或 SDK 資源。</summary>
    internal sealed record Operation(Guid Tenant, string Correlation, string BatchKey, int Index, PushRejectedReason Reason);

    /// <summary>同一筆資料的正式條件刪除與權威批次鍵，只活在當次驗收，不持有租約。</summary>
    private sealed record CleanupCandidate(DeleteRequest Request, string BatchKey);

    /// <summary>首筆發送前保存的固定組織及兩個事件。不保留手機、憑據或執行資源。</summary>
    private sealed record Intent(Guid Run, Guid Organization, string Product, string Channel, Operation Accepted, Operation Rejected);

    /// <summary>單筆已獨立讀回的終態；HTTP 原收據不落檔，拒絕案只保留零嘗試與空雜湊。</summary>
    private sealed record Receipt(Guid Run, Guid Organization, string Product, string Channel, Operation Operation,
        Guid Record, string RowVersion, int HttpAttempts, string? RequestIdSha256);
}
