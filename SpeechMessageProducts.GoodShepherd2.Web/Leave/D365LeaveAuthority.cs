/*
 * 檔案整體說明
 * 每日帳本及派送列使用共用單列組裝方法，實機容量測試直接使用相同映射，授權與同案檢查仍由外層交易負責。
 *
 * 目的與定位：G3-4 的 goodshepherd20 差勤資料端，實作 Core ILeaveAuthority 並以 D365 同交易保存請假、每日明細、
 * F9 收據、額度分錄、稽核及 F4/F5/Calendar outbox。假別與工作日曆僅讀取教會已確認且有完整版本的正式資料。
 * 主要流程：每次操作先取得固定組織短期 lease，逐次驗 Published schema 與測試教會，再建立只屬本次回呼的交易候選。
 * 回呼只組織讀取、CAS 與 Create requests；提交前加入排序後的月份／額度 scope fence，全部 request 以單一
 * ExecuteTransactionRequest 執行。已知 CAS／唯一鍵競爭使用相同原業務鍵重新讀取，不以新識別盲目重送。
 * 使用邊界與維護：不保留 SDK Entity、Actor、教會授權、事件或可變集合至下一次操作；所有讀取都限制於同一教會、
 * 正式主鍵、原 Lookup 及有界結果。缺 Published 欄鍵、未確認假別、未知工作日曆、跨範圍列或超過 900 個 SDK request 一律拒絕；
 * 900 是使用者核定的應用程式保守上限，不是 D365 對異質交易容量的證明。
 * F9 外部決定、LINE、排程及日曆網路副作用只寫入同交易 outbox，由提交後 consumer 續送。
 * 資源生命週期與驗證：Host 擁有 IDataverseConnectionManager；本類只借用 GoodShepherd2SchedulingCrmLease，
 * lease helper 會在同步 SDK 操作結束或故障時 fault／Dispose。附件以原鍵及 SHA-256 保存狀態，CRM lease 歸還後才
 * 執行私有檔案 I/O，單次本文上限 5 MiB，借用緩衝區清零歸還。保留工作須取得同鍵 CAS 占用才能委派刪除。
 * 雙投遞進度另由同類別的 D365LeaveProjectionDelivery 以原列版本局部更新，失去租約須先對帳。
 * 合成 SDK 驗證 metadata 守門與租約歸還，交易及資料形狀仍須各自通過驗證及 Published readback。
 */
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>在 goodshepherd20 以短期 lease 執行一筆差勤 Core transaction，所有外部副作用只寫 durable outbox。</summary>
internal sealed partial class D365LeaveAuthority : ILeaveAuthority, ILeaveAttachmentUpload,
    ILeaveAttachmentGrantSource, ILeaveAttachmentRetentionStore
{
    private const string Product = "GoodShepherd2";
    private const int TestTenant = 100000001;
    // 使用者核定最多允許 900 個同交易 SDK request，以保留已實測 1,000 單表操作容量的一成餘裕。
    // 此應用程式上限不代表異質 ExecuteTransaction 的伺服器容量；366 日基準 750 項另計附件，超限須在 SDK 前拒絕，不得拆交易。
    private const int MaximumSdkOperations = 900;
    private const int MaximumRequestRows = 1024;
    private const int MaximumLedgerRows = 32768;
    private const string ApproveFeature = LeaveApprovalHandler.Feature;
    private const string TyphoonFeature = "leave.typhoon";
    private const string ApplyFeature = "leave.apply";
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IAccessPolicy accessPolicy;
    private readonly TimeProvider timeProvider;
    private readonly IPrivateAttachmentStore? files;
    private const int AttachmentUploading = 100000000;
    private const int AttachmentReady = 100000001;
    private const int AttachmentClaimed = 100000002;
    private const int AttachmentDeleted = 100000003;
    private const int MaximumAttachments = 32;
    private const int ConcurrentVersion = -2147088254;
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);

    /// <summary>借用 Host 唯一連線管理器及 F8 policy；不自行建立、快取或 dispose Host-owned service。</summary>
    public D365LeaveAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IAccessPolicy accessPolicy, TimeProvider timeProvider, IPrivateAttachmentStore? files = null)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.accessPolicy = accessPolicy ?? throw new ArgumentNullException(nameof(accessPolicy));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.files = files;
    }

    /// <summary>每次以固定測試組織重新讀 Published schema，執行 operation-local 候選並在唯一交易中提交。</summary>
    public Task<T> ExecuteAsync<T>(Guid tenantId, Func<ILeaveTransaction, T> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var result = WithTenant(tenantId, (service, tenant) =>
        {
            var transaction = new D365LeaveTransaction(service, tenant, deployment.OrganizationId, accessPolicy,
                timeProvider, cancellationToken);
            try
            {
                T candidate = operation(transaction);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit(cancellationToken);
                return candidate;
            }
            finally
            {
                // Delegate 不得延長 lease 生命；清除 Entity、cache、候選 request 及 SDK client 參照。
                transaction.Close();
            }
        }, cancellationToken);
        return Task.FromResult(result);
    }

    /// <summary>
    /// 先重驗本人，再讀取有上限的本文並保存原鍵與摘要。短期 D365 租約全部歸還後才進檔案 I/O。
    /// 檔案發布或回覆遺失只能沿同一附件鍵、同一摘要讀回；成功後清零並歸還本文緩衝區。
    /// </summary>
    public async Task<LeaveAttachmentKey?> SaveForApplicantAsync(LeaveActorScope applicant, Guid requestId,
        string idempotencyKey, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        if (files is null || applicant.TenantId == Guid.Empty || applicant.ContactId == Guid.Empty ||
            requestId == Guid.Empty || !LeaveAttachmentEndpoints.IsValidIdempotencyKey(idempotencyKey))
            throw ContractGap();
        if (!await CanUploadAsync(applicant, requestId, cancellationToken).ConfigureAwait(false))
            return null;

        var key = new LeaveAttachmentKey(applicant.TenantId, requestId, DeterministicGuid.Create(
            "gs2.leave.attachment.v1", applicant.TenantId, requestId, applicant.ContactId, idempotencyKey));
        const int limit = FileSystemPrivateAttachmentStore.DefaultMaximumBytes;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(limit + 1);
        try
        {
            int length = 0;
            while (length <= limit)
            {
                int read = await content.ReadAsync(buffer.AsMemory(length, limit + 1 - length), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0) break;
                length += read;
            }
            if (length is 0 || length > limit)
                throw new PrivateAttachmentContentException(isTooLarge: length > limit);

            string hash = Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, length)));
            int? status;
            try
            {
                status = WithTenant(key.TenantId, (service, _) =>
                    ReserveAttachment(service, key, applicant.ContactId, length, hash, cancellationToken), cancellationToken);
            }
            catch (FaultException<OrganizationServiceFault> fault)
                when (fault.Detail?.ErrorCode is ConcurrentVersion or DuplicateKey or DuplicateRecord)
            {
                // 另一台主機可能已預留同一原鍵，舊 lease 已由外層歸還。只讀原案及附件，
                // 即使另筆上傳先改了原案版本，也不換鍵或重送任何 Create。
                status = WithTenant(key.TenantId, (service, _) =>
                    ReadApplicantRequest(service, key.TenantId, key.RequestId, applicant.ContactId, cancellationToken) is not null
                        ? ReadAttachmentReservation(service, key, applicant.ContactId, length, hash, cancellationToken)
                        : null, cancellationToken);
            }
            if (status is not (AttachmentUploading or AttachmentReady)) return null;

            if (!await VerifyStoredFileAsync(key, length, hash, cancellationToken).ConfigureAwait(false))
            {
                if (status != AttachmentUploading) throw ContractGap();
                using var input = new MemoryStream(buffer, 0, length, writable: false);
                try
                {
                    await files.SaveAsync(key, input, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // 另一程序可能已發布。只有相同位元組可視為這筆原操作已完成。
                    if (!await VerifyStoredFileAsync(key, length, hash, cancellationToken).ConfigureAwait(false))
                        throw;
                }
            }

            bool ready = WithTenant(key.TenantId, (service, _) =>
            {
                var row = ReadAttachment(service, key, cancellationToken) ?? throw ContractGap();
                VerifyAttachmentContent(row, applicant.ContactId, length, hash);
                int current = D365LeaveTransaction.Choice(row, "new_status");
                if (current == AttachmentReady) return true;
                if (current != AttachmentUploading) return false;
                return TryAttachmentUpdate(service, row, new Entity(row.LogicalName, row.Id)
                {
                    ["new_status"] = new OptionSetValue(AttachmentReady)
                }, latest => D365LeaveTransaction.Choice(latest, "new_status") == AttachmentReady,
                    key, cancellationToken);
            }, cancellationToken);
            return ready ? key : null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>只允許同教會的在職本人、待審原案與即時 F8 Self 或 Tenant 更新權；故障不讀取附件本文。</summary>
    private async Task<bool> CanUploadAsync(LeaveActorScope applicant, Guid requestId, CancellationToken ct)
    {
        var access = await accessPolicy.AuthorizeAsync(new Actor(applicant.ContactId, applicant.TenantId, Product),
            ApplyFeature, AccessOperation.Update, new DataScope(applicant.TenantId, applicant.ContactId, null), ct)
            .ConfigureAwait(false);
        return access.Allowed && WithTenant(applicant.TenantId, (service, _) =>
            ReadApplicantRequest(service, applicant.TenantId, requestId, applicant.ContactId, ct) is not null, ct);
    }

    /// <summary>以同一原案版本 CAS 和附件主鍵 Create 預留。未知提交只按原鍵讀回，不重新配置候選。</summary>
    private static int? ReserveAttachment(IOrganizationService service, LeaveAttachmentKey key,
        Guid contactId, int length, string hash, CancellationToken ct)
    {
        var request = ReadApplicantRequest(service, key.TenantId, key.RequestId, contactId, ct);
        if (request is null) return null;
        int? existing = ReadAttachmentReservation(service, key, contactId, length, hash, ct);
        if (existing is not null)
            return existing is AttachmentUploading or AttachmentReady ? existing : null;

        if (ReadScopedRows(service, AttachmentsByRequest(key.TenantId, key.RequestId), MaximumAttachments, ct).Count >= MaximumAttachments)
            return null;

        var attachment = new Entity(D365LeaveSchema.LeaveAttachment, key.AttachmentId)
        {
            ["new_name"] = key.AttachmentId.ToString("D"),
            ["new_attachmentid"] = key.AttachmentId.ToString("D"),
            ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, key.TenantId),
            ["new_leaverequestid"] = new EntityReference(D365LeaveSchema.LeaveRequest, key.RequestId),
            ["new_ownercontactid"] = new EntityReference(D365LeaveSchema.Contact, contactId),
            ["new_storagekey"] = AttachmentStorageKey(key),
            ["new_mime"] = "application/octet-stream",
            ["new_bytelength"] = length,
            ["new_contenthash"] = hash,
            ["new_status"] = new OptionSetValue(AttachmentUploading)
        };
        var guard = new Entity(request.LogicalName, request.Id)
        {
            ["new_businessversion"] = request.GetAttributeValue<string>("new_businessversion")
        };
        var commands = new OrganizationRequestCollection
        {
            Cas(request, guard),
            new CreateRequest { Target = attachment }
        };
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { Requests = commands, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw ContractGap();
        return AttachmentUploading;
    }

    /// <summary>重送或並行競爭只承認同教會、同案、原擁有人與相同摘要的持久附件，狀態留由上傳入口判定。</summary>
    private static int? ReadAttachmentReservation(IOrganizationService service, LeaveAttachmentKey key,
        Guid contactId, int length, string hash, CancellationToken ct)
    {
        var existing = ReadAttachment(service, key, ct);
        if (existing is null) return null;
        VerifyAttachmentContent(existing, contactId, length, hash);
        return D365LeaveTransaction.Choice(existing, "new_status");
    }

    /// <summary>比對已發布私有檔案的有界長度與 SHA-256，讀取串流由本次比對關閉。</summary>
    private async Task<bool> VerifyStoredFileAsync(LeaveAttachmentKey key, int length, string hash, CancellationToken ct)
    {
        await using var stored = await files!.OpenReadAsync(key, ct).ConfigureAwait(false);
        if (stored is null) return false;
        if (stored.Length != length ||
            !string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, ct).ConfigureAwait(false)),
                hash, StringComparison.Ordinal))
            throw ContractGap();
        return true;
    }

    /// <summary>同教會、原案、附件本人及簽核者分別驗證。只有目前指派且仍具 F8 權限的他人可讀。</summary>
    public Task<bool> HasActiveGrantAsync(LeaveAttachmentKey key, Guid contactId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.IsValid || contactId == Guid.Empty) return Task.FromResult(false);
        return Task.FromResult(WithTenant(key.TenantId, (service, tenant) =>
        {
            var attachment = ReadAttachment(service, key, cancellationToken);
            if (attachment is null || D365LeaveTransaction.Choice(attachment, "new_status") != AttachmentReady)
                return false;
            var transaction = new D365LeaveTransaction(service, tenant, deployment.OrganizationId, accessPolicy,
                timeProvider, cancellationToken);
            try
            {
                var request = transaction.FindRequest(key.RequestId);
                if (request is null || request.Status != LeaveRequestStatus.Pending ||
                    request.ApplicantContactId == contactId || D365LeaveTransaction.Reference(attachment, "new_ownercontactid",
                        D365LeaveSchema.Contact) != request.ApplicantContactId ||
                    !transaction.CanReadRequest(contactId, request))
                    return false;

                Guid approvalId = transaction.CurrentApprovalId(request.Id) ?? Guid.Empty;
                if (approvalId == Guid.Empty) return false;
                var approval = ReadApproval(service, approvalId, cancellationToken);
                return MatchesApproval(approval, key.TenantId, key.RequestId, request.Version) &&
                    D365LeaveTransaction.Choice(approval!, "new_status") == 100000000 &&
                    D365LeaveTransaction.ReadUtc(approval!, "new_expiresat") > timeProvider.GetUtcNow();
            }
            finally
            {
                transaction.Close();
            }
        }, cancellationToken));
    }

    /// <summary>以原案永久結案時間及附件 RowVersion 占用，過期持有者不會覆蓋新占用權。</summary>
    public Task<bool> TryClaimAsync(LeaveAttachmentKey key, DateTimeOffset closedByUtc, DateTimeOffset nowUtc,
        DateTimeOffset leaseUntilUtc, Guid claimId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.IsValid || claimId == Guid.Empty || leaseUntilUtc <= nowUtc ||
            leaseUntilUtc - nowUtc > TimeSpan.FromMinutes(2) || closedByUtc > nowUtc.AddDays(-30))
            return Task.FromResult(false);
        return Task.FromResult(WithTenant(key.TenantId, (service, _) =>
        {
            var row = ReadAttachment(service, key, cancellationToken);
            if (row is null || D365LeaveTransaction.Choice(row, "new_status") == AttachmentDeleted ||
                !row.Contains("new_closedon") || D365LeaveTransaction.ReadUtc(row, "new_closedon") > closedByUtc.UtcDateTime)
                return false;
            var request = ReadRequestForAttachment(service, key.TenantId, key.RequestId, cancellationToken);
            if (request is null || !D365LeaveTransaction.IsClosedRequest(request)) return false;

            int status = D365LeaveTransaction.Choice(row, "new_status");
            var currentClaim = row.GetAttributeValue<string>("new_claimid");
            if (status == AttachmentClaimed)
            {
                if (!Guid.TryParseExact(currentClaim, "D", out var owner) || owner == Guid.Empty) throw ContractGap();
                if (D365LeaveTransaction.ReadUtc(row, "new_claimuntil") > nowUtc.UtcDateTime)
                    return owner == claimId;
            }
            else if (status is not (AttachmentReady or AttachmentUploading) || currentClaim is not null)
                return false;
            return TryAttachmentUpdate(service, row, new Entity(row.LogicalName, row.Id)
            {
                ["new_status"] = new OptionSetValue(AttachmentClaimed),
                ["new_claimid"] = claimId.ToString("D"),
                ["new_claimuntil"] = leaseUntilUtc.UtcDateTime
            }, latest => D365LeaveTransaction.Choice(latest, "new_status") == AttachmentClaimed &&
                latest.GetAttributeValue<string>("new_claimid") == claimId.ToString("D"), key, cancellationToken);
        }, cancellationToken));
    }

    /// <summary>檔案 owner 已刪除同鍵後，由仍握有同一有效 claim 的呼叫原子標記完成。</summary>
    public Task<bool> CompleteAsync(LeaveAttachmentKey key, Guid claimId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.IsValid || claimId == Guid.Empty) return Task.FromResult(false);
        return Task.FromResult(WithTenant(key.TenantId, (service, _) =>
        {
            var row = ReadAttachment(service, key, cancellationToken);
            var now = timeProvider.GetUtcNow();
            if (row is null || D365LeaveTransaction.Choice(row, "new_status") != AttachmentClaimed ||
                row.GetAttributeValue<string>("new_claimid") != claimId.ToString("D") ||
                D365LeaveTransaction.ReadUtc(row, "new_claimuntil") <= now.UtcDateTime)
                return false;
            return TryAttachmentUpdate(service, row, new Entity(row.LogicalName, row.Id)
            {
                ["new_status"] = new OptionSetValue(AttachmentDeleted),
                ["new_claimid"] = null,
                ["new_claimuntil"] = null,
                ["new_deletedon"] = now.UtcDateTime
            }, latest => D365LeaveTransaction.Choice(latest, "new_status") == AttachmentDeleted, key, cancellationToken);
        }, cancellationToken));
    }

    /// <summary>固定測試組織、Published schema 與當次測試教會通過後才借用 SDK，委派只回傳獨立結果。</summary>
    private T WithTenant<T>(Guid tenantId, Func<IOrganizationService, Entity, T> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || deployment.Product != Product ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw ContractGap();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            D365LeaveSchema.VerifyPublished(service);
            return operation(service, VerifyTenant(service, tenantId, ct));
        }, ct);
    }

    /// <summary>所有附件寫入都以原 RowVersion CAS，競爭後只讀回同一附件現在是否符合目標。</summary>
    private static bool TryAttachmentUpdate(IOrganizationService service, Entity row, Entity patch,
        Func<Entity, bool> completed, LeaveAttachmentKey key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (service.Execute(Cas(row, patch)) is not UpdateResponse) throw ContractGap();
        }
        catch (FaultException<OrganizationServiceFault> fault) when (fault.Detail?.ErrorCode == ConcurrentVersion)
        {
            var latest = ReadAttachment(service, key, ct);
            return latest is not null && completed(latest);
        }
        return true;
    }

    /// <summary>組成精確原列的 SDK 樂觀並行寫入。業務版本仍與平台 RowVersion 分開保存。</summary>
    private static UpdateRequest Cas(Entity current, Entity patch)
    {
        if (current.RowVersion is not { Length: > 0 and <= 40 } version) throw ContractGap();
        patch.RowVersion = version;
        return new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>以原教會、原案及附件識別產生私有相對鍵，不保存部署目錄或用戶檔名。</summary>
    private static string AttachmentStorageKey(LeaveAttachmentKey key) =>
        $"{key.TenantId:N}-{key.RequestId:N}-{key.AttachmentId:N}.bin";

    /// <summary>同鍵不同本人、長度、摘要或固定 MIME 是資料衝突，不覆寫既有內容。</summary>
    private static void VerifyAttachmentContent(Entity row, Guid contactId, int length, string hash)
    {
        if (D365LeaveTransaction.Reference(row, "new_ownercontactid", D365LeaveSchema.Contact) != contactId ||
            row.GetAttributeValue<int>("new_bytelength") != length ||
            row.GetAttributeValue<string>("new_contenthash") != hash ||
            row.GetAttributeValue<string>("new_mime") != "application/octet-stream")
            throw ContractGap();
    }

    /// <summary>查同一原案及同教會的有效同工主鍵，驗證待審版本後才可預留附件。</summary>
    private static Entity? ReadApplicantRequest(IOrganizationService service, Guid tenantId, Guid requestId,
        Guid contactId, CancellationToken ct)
    {
        var request = ReadRequestForAttachment(service, tenantId, requestId, ct);
        if (request is null || !D365LeaveTransaction.IsPendingRequest(request) ||
            !D365LeaveSchema.TryReadVersion(request.GetAttributeValue<string>("new_businessversion"), out _))
            return null;
        Guid profile = FindStaffProfileId(service, tenantId, contactId, ct);
        return profile != Guid.Empty &&
            D365LeaveTransaction.Reference(request, "new_staffprofileid", D365LeaveSchema.StaffProfile) == profile
            ? request : null;
    }

    /// <summary>限定原案的附件集合上限；至少讀到超限第一筆以拒絕不完整的結案清冊。</summary>
    private static QueryExpression AttachmentsByRequest(Guid tenantId, Guid requestId)
    {
        var query = new QueryExpression(D365LeaveSchema.LeaveAttachment)
        {
            TopCount = MaximumAttachments + 1,
            ColumnSet = new ColumnSet("new_tenantid", "new_leaverequestid", "new_closedon", "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_leaverequestid", ConditionOperator.Equal, requestId);
        return query;
    }

    /// <summary>只讀取同教會／原案／附件 ID 的正式附件主列，重複列及錯置關聯一律拒絕。</summary>
    private static Entity? ReadAttachment(IOrganizationService service, LeaveAttachmentKey key, CancellationToken ct)
    {
        var query = new QueryExpression(D365LeaveSchema.LeaveAttachment)
        {
            ColumnSet = new ColumnSet("new_leaveattachmentid", "new_tenantid", "new_leaverequestid", "new_ownercontactid", "new_storagekey",
                "new_attachmentid", "new_mime", "new_bytelength", "new_contenthash", "new_status", "new_closedon",
                "new_claimid", "new_claimuntil", "new_deletedon", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, key.TenantId);
        query.Criteria.AddCondition("new_attachmentid", ConditionOperator.Equal, key.AttachmentId.ToString("D"));
        var rows = ReadScopedRows(service, query, 1, ct);
        if (rows.Count == 0) return null;
        var row = rows[0];
        if (row.Id != key.AttachmentId ||
            D365LeaveTransaction.Reference(row, "new_tenantid", D365LeaveSchema.Account) != key.TenantId ||
            D365LeaveTransaction.Reference(row, "new_leaverequestid", D365LeaveSchema.LeaveRequest) != key.RequestId ||
            row.GetAttributeValue<string>("new_attachmentid") != key.AttachmentId.ToString("D") ||
            row.GetAttributeValue<string>("new_storagekey") != AttachmentStorageKey(key) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw ContractGap();
        return row;
    }

    /// <summary>精確查同教會同工 Profile；不因缺列或重複主體而選用任一筆。</summary>
    private static Guid FindStaffProfileId(IOrganizationService service, Guid tenantId, Guid contactId, CancellationToken ct)
    {
        var query = new QueryExpression(D365LeaveSchema.StaffProfile)
        {
            ColumnSet = new ColumnSet("new_staffprofileid", "new_tenantid", "new_contactid", "new_isemployee", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        query.Criteria.AddCondition("new_isemployee", ConditionOperator.Equal, TestTenant);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = ReadScopedRows(service, query, 1, ct);
        if (rows.Count == 0) return Guid.Empty;
        var row = rows[0];
        if (D365LeaveTransaction.Reference(row, "new_tenantid", D365LeaveSchema.Account) != tenantId ||
            D365LeaveTransaction.Reference(row, "new_contactid", D365LeaveSchema.Contact) != contactId ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<OptionSetValue>("new_isemployee")?.Value != TestTenant)
            throw ContractGap();
        return row.Id;
    }

    /// <summary>讀取原案主列並核對教會與啟用狀態，避免跨教會存在性外洩。</summary>
    private static Entity? ReadRequestForAttachment(IOrganizationService service, Guid tenantId, Guid requestId,
        CancellationToken ct)
    {
        var row = ReadById(service, D365LeaveSchema.LeaveRequest, "new_leaverequestid", requestId,
            new ColumnSet("new_tenantid", "new_staffprofileid", "new_deputycontactid", "new_leavetypeid",
                "new_approvalid", "new_businessversion", "new_requeststatus", "statecode"), ct);
        return row is not null && D365LeaveTransaction.Reference(row, "new_tenantid", D365LeaveSchema.Account) == tenantId &&
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 ? row : null;
    }

    /// <summary>對有界完整結果逐列核對主鍵、實體名稱與重複身份，不允許截斷集合進入授權判斷。</summary>
    private static Microsoft.Xrm.Sdk.DataCollection<Entity> ReadScopedRows(IOrganizationService service,
        QueryExpression query, int maximum, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > maximum) throw ContractGap();
        var ids = new HashSet<Guid>();
        foreach (var row in result.Entities)
            if (row is null || row.LogicalName != query.EntityName || row.Id == Guid.Empty || !ids.Add(row.Id))
                throw ContractGap();
        return result.Entities;
    }

    /// <summary>確認固定測試教會有效且屬好牧人產品；呼叫端輸入只作精確主鍵，不能改變租戶。</summary>
    private static Entity VerifyTenant(IOrganizationService service, Guid tenantId, CancellationToken ct)
    {
        var tenant = ReadById(service, D365LeaveSchema.Account, "accountid", tenantId,
            new ColumnSet("name", "new_product", "new_istesttenant", "new_timezone", "statecode"), ct);
        if (tenant is null || tenant.GetAttributeValue<string>("new_product") != Product ||
            tenant.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != TestTenant ||
            tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            tenant.GetAttributeValue<string>("new_timezone") is not { Length: > 0 and <= 64 } zone ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            throw ContractGap();
        return tenant;
    }

    /// <summary>精確主鍵查詢只接受零或一筆正確 Entity，不以格式化名稱或重複列猜測結果。</summary>
    private static Entity? ReadById(IOrganizationService service, string entity, string idField, Guid id,
        ColumnSet columns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(entity) { ColumnSet = columns, TopCount = 2 };
        query.Criteria.AddCondition(idField, ConditionOperator.Equal, id);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw ContractGap();
        if (result.Entities.Count == 0) return null;
        return result.Entities[0] is { LogicalName: var name, Id: var actual } row && name == entity && actual == id
            ? row : throw ContractGap();
    }

    /// <summary>以 F9 正式主鍵重讀產品用途、原案、有效時間及決定者，完全不讀 token。</summary>
    private static Entity? ReadApproval(IOrganizationService service, Guid id, CancellationToken ct) =>
        ReadById(service, "new_approval", "new_approvalid", id, new ColumnSet("new_tenantid", "new_type",
            "new_subjectentity", "new_subjectid", "new_approverfeature", "new_status", "new_expiresat",
            "new_decidedby", "statecode"), ct);

    /// <summary>同一教會、原案、版次與固定用途均相符才接受 F9；歷史卡不因原案相同而重新授權。</summary>
    private static bool MatchesApproval(Entity? row, Guid tenantId, Guid requestId, long version) =>
        row is not null && row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
        D365LeaveTransaction.Reference(row, "new_tenantid", D365LeaveSchema.Account) == tenantId &&
        row.GetAttributeValue<string>("new_subjectentity") == D365LeaveSchema.LeaveRequest &&
        row.GetAttributeValue<string>("new_subjectid") == requestId.ToString("N") &&
        row.GetAttributeValue<string>("new_approverfeature") == ApproveFeature &&
        row.GetAttributeValue<string>("new_type") == LeaveApprovalHandler.Prefix + version.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 在固定組織 lease 仍由呼叫端持有時，驗證完整候選交易不超過核定上限，再以單一 ExecuteTransaction 送出。
    /// </summary>
    /// <param name="service">目前差勤回呼借用的 SDK 服務；其 lease 仍由 Host 擁有並由外層確定歸還。</param>
    /// <param name="requests">已完成 Published schema、教會、原案與版本核驗的本次交易候選。</param>
    /// <exception cref="LeavePersistenceContractException">
    /// request 數超過 900 或 SDK 回傳型別不符時拒絕；超限不呼叫 SDK、不拆批，避免留下部分業務結果。
    /// </exception>
    internal static void ExecuteBoundedTransaction(IOrganizationService service, OrganizationRequestCollection requests)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count > MaximumSdkOperations) throw ContractGap();

        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw ContractGap();
    }

    /// <summary>依 CR-A-016 方案 A 計算同列雙投遞的最壞操作數，不建立 SDK 請求或資料列。</summary>
    /// <param name="positiveDays">本次終關中需要建立逐日帳本與合併派送列的正分鐘日數。</param>
    /// <returns>逐日列、固定 fence、CAS、F9、稽核及通知的總操作數。</returns>
    internal static int CountMergedCloseOperations(int positiveDays) =>
        positiveDays is < 0 or > 366 ? throw new ArgumentOutOfRangeException(nameof(positiveDays)) :
        positiveDays * 2 + 14 + 1 + 1 + 1 + 1;

    /// <summary>同原始帳本的確定性鍵，扣用與退還分開，拒絕用日期或顯示文字配對。</summary>
    private static Guid ProjectionOperation(CombinedLeaveProjectionIntent intent)
    {
        var block = intent.BlockedDate;
        var kind = block.Change.Active ? LeaveLedgerKind.Use : LeaveLedgerKind.Return;
        var ledger = DeterministicGuid.Create("goodshepherd.leave.ledger", block.Change.Scope.ChurchId,
            block.RequestId, block.Change.Source.Id, (int)kind);
        return DeterministicGuid.Create("gs2.leave.ledger.event", ledger);
    }

    /// <summary>
    /// 僅在本次原 F4 建立列新增雙子事件，不修改既有事件鍵、內容或關聯。兩組租約及重試時間初始皆空。
    /// 同日、同人、同版及相同來源檢查通過後一次填入，拒絕既有列及第二次填入，避免重設投遞狀態。
    /// </summary>
    internal static void AttachProjection(Entity row, CombinedLeaveProjectionIntent intent)
    {
        var (blocked, calendar) = intent;
        var b = blocked.Change;
        var c = calendar.Change;
        var date = b.StartsOn.ToDateTime();
        if (blocked.Id == Guid.Empty || calendar.Id == Guid.Empty || blocked.Id == calendar.Id ||
            blocked.RequestId == Guid.Empty || blocked.RequestId != calendar.RequestId ||
            b.Scope != c.Scope || b.Source != c.Source || b.Source.Kind != CalendarSourceKind.ApprovedLeave ||
            b.Source.Id == Guid.Empty || b.SourceVersion != c.SourceVersion || !b.StartsOn.Equals(b.EndsOn) ||
            c.StartsAt.Value.Date != date || c.EndsAt.Value <= c.StartsAt.Value || c.EndsAt.Value > date.AddDays(1) ||
            c.Status != (b.Active ? CalendarEventStatus.Scheduled : CalendarEventStatus.Cancelled) ||
            row.LogicalName != D365LeaveSchema.LeaveOutbox || row.RowVersion is not null ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != b.Scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_leaverequestid") is not { LogicalName: "new_leaverequest" } parent ||
            parent.Id != blocked.RequestId || row.GetAttributeValue<string>("new_operationid") != ProjectionOperation(intent).ToString("D") ||
            row.GetAttributeValue<OptionSetValue>("new_target")?.Value != 100000001 ||
            row.GetAttributeValue<OptionSetValue>("new_eventkind")?.Value != 100000001 ||
            row.Attributes.Keys.Any(key => key.StartsWith("new_blocked", StringComparison.Ordinal) ||
                key.StartsWith("new_calendar", StringComparison.Ordinal))) throw ContractGap();
        var first = JsonSerializer.Serialize(new { version = 1, kind = "blocked-date", requestId = blocked.RequestId.ToString("D"),
                    contactId = blocked.Change.Scope.ContactId.ToString("D"),
                    startsOn = blocked.Change.StartsOn.ToDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    endsOn = blocked.Change.EndsOn.ToDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    sourceKind = (int)blocked.Change.Source.Kind, sourceId = blocked.Change.Source.Id.ToString("D"),
                    sourceVersion = D365LeaveSchema.FormatVersion(blocked.Change.SourceVersion), active = blocked.Change.Active });
        var second = JsonSerializer.Serialize(new { version = 1, kind = "calendar-event", requestId = calendar.RequestId.ToString("D"),
                    eventId = calendar.Change.GetEventId().ToString("D"), eventKey = calendar.Change.GetEventKey(),
                    type = (int)calendar.Change.Type, audience = (int)calendar.Change.Audience, name = calendar.Change.Name,
                    startsAtLocal = calendar.Change.StartsAt.Value.ToString("O", CultureInfo.InvariantCulture),
                    endsAtLocal = calendar.Change.EndsAt.Value.ToString("O", CultureInfo.InvariantCulture),
                    timeZoneId = calendar.Change.Scope.IanaTimeZoneId,
                    sourceKind = (int)calendar.Change.Source.Kind, sourceId = calendar.Change.Source.Id.ToString("D"),
                    sourceVersion = D365LeaveSchema.FormatVersion(calendar.Change.SourceVersion),
                    status = (int)calendar.Change.Status, groupId = calendar.Change.GroupId?.ToString("D") });
        if (first.Length > 4000 || second.Length > 4000) throw ContractGap();
        row["new_blockedeventid"] = blocked.Id.ToString("D");
        row["new_calendareventid"] = calendar.Id.ToString("D");
        row["new_blockedpayload"] = first;
        row["new_calendarpayload"] = second;
        row["new_blockeddeliverystate"] = "Pending";
        row["new_calendardeliverystate"] = "Pending";
    }

    /// <summary>組裝已由當次交易核對過教會、人員、假別與原事件的帳本列。只保存正分鐘及明確種類。</summary>
    internal static Entity CreateLedgerRow(Guid tenantId, Guid profileId, Guid leaveTypeId, Guid entryId,
        int kind, int minutes, DateTime now)
    {
        if (tenantId == Guid.Empty || profileId == Guid.Empty || leaveTypeId == Guid.Empty ||
            entryId == Guid.Empty || minutes <= 0 || kind is < 100000000 or > 100000003 || now.Kind != DateTimeKind.Utc)
            throw ContractGap();
        return new Entity(D365LeaveSchema.LeaveLedger, entryId)
        {
            ["new_name"] = entryId.ToString("D"),
            ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, tenantId),
            ["new_staffprofileid"] = new EntityReference(D365LeaveSchema.StaffProfile, profileId),
            ["new_leavetypeid"] = new EntityReference(D365LeaveSchema.LeaveType, leaveTypeId),
            ["new_entrykey"] = entryId.ToString("D"),
            ["new_entrytype"] = new OptionSetValue(kind),
            ["new_minutes"] = minutes,
            ["new_entryon"] = now
        };
    }

    /// <summary>原事件及目的決定唯一列，兩個子事件只可在送出之前附在同一個未持久化的帳本事件。</summary>
    internal static Entity CreateOutboxRow(Guid tenantId, Guid requestId, Guid eventId, int target, int eventKind, string json)
    {
        if (tenantId == Guid.Empty || requestId == Guid.Empty || eventId == Guid.Empty ||
            json is not { Length: > 0 and <= 4000 }) throw ContractGap();
        var id = DeterministicGuid.Create("gs2.leave.outbox", tenantId, eventId, target, eventKind);
        string operation = eventId.ToString("D");
        return new Entity(D365LeaveSchema.LeaveOutbox, id)
        {
            ["new_name"] = operation,
            ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, tenantId),
            ["new_leaverequestid"] = new EntityReference(D365LeaveSchema.LeaveRequest, requestId),
            ["new_operationid"] = operation,
            ["new_target"] = new OptionSetValue(target),
            ["new_eventkind"] = new OptionSetValue(eventKind),
            ["new_payloadversion"] = 1,
            ["new_payload"] = json,
            ["new_status"] = new OptionSetValue(100000000),
            ["new_attemptcount"] = 0
        };
    }

    /// <summary>固定安全錯誤不包含教會、會友、案件、SDK 輸入或付款／附件內容。</summary>
    private static LeavePersistenceContractException ContractGap() => new();

    /// <summary>單次同步 SDK transaction；所有 Entity、cache、requests 與權限結果在 callback 返回後即失效。</summary>
    private sealed class D365LeaveTransaction : ILeaveTransaction, ICombinedLeaveProjectionTransaction
    {
        /// <summary>以原案狀態辨識可上傳的兩種待審列。</summary>
        internal static bool IsPendingRequest(Entity row) =>
            Choice(row, "new_requeststatus") is RequestPendingDeputy or RequestPendingApproval;

        /// <summary>保留工作只接受不可重開的原案終態。</summary>
        internal static bool IsClosedRequest(Entity row) =>
            Choice(row, "new_requeststatus") is RequestApproved or RequestRejected or RequestWithdrawn or RequestCancelled;

        /// <summary>取得本次已讀的原案 F9 lookup，沒有已送達簽核便不提供附件授權。</summary>
        internal Guid? CurrentApprovalId(Guid requestId) =>
            OptionalReference(requestEntities[requestId], "new_approvalid", "new_approval");

        private const int RequestPendingDeputy = 100000001;
        internal const int RequestPendingApproval = 100000002;
        private const int RequestApproved = 100000003;
        private const int RequestRejected = 100000004;
        private const int RequestWithdrawn = 100000005;
        private const int RequestCancelled = 100000006;
        private const int DetailValid = 100000000;
        private const int DetailTyphoonReturned = 100000001;
        private const int DetailCancelled = 100000002;
        private const int LedgerGrant = 100000000;
        private const int LedgerUse = 100000001;
        private const int LedgerReturn = 100000002;
        private const int LedgerSettlement = 100000003;
        private const int OutboxTargetF9 = 100000000;
        private const int OutboxTargetF4 = 100000001;
        private const int OutboxTargetF5 = 100000002;
        private const int OutboxTargetCalendar = 100000003;
        private const int OutboxApproval = 100000000;
        private const int OutboxDecision = 100000001;
        // 100000002 在 CR-A-012 保留為停班調整。通知另用未配置的值，避免挪用既有語意。
        private const int OutboxNotification = 100000005;
        private const int OutboxBlockedDate = 100000003;
        private const int OutboxCalendarEvent = 100000004;
        private IOrganizationService service;
        private Entity tenant;
        private readonly Guid organizationId;
        private readonly IAccessPolicy accessPolicy;
        private readonly TimeProvider timeProvider;
        private readonly CancellationToken cancellationToken;
        private readonly List<OrganizationRequest> writes = new();
        private readonly Dictionary<string, OrganizationRequest> fences = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, Entity> requestEntities = new();
        private readonly Dictionary<Guid, LeaveRequestSnapshot> requests = new();
        private readonly Dictionary<Guid, Entity> detailEntities = new();
        private readonly Dictionary<Guid, Entity> staffProfiles = new();
        private readonly HashSet<Guid> writtenLedgers = new();
        private readonly Dictionary<Guid, (Guid RequestId, string Payload)> stagedOutbox = new();
        // 僅持有本次尚未提交的帳本事件，避免覆寫已投遞的歷史列。
        private readonly Dictionary<Guid, Entity> pendingProjections = new();
        private bool completed;

        internal D365LeaveTransaction(IOrganizationService service, Entity tenant, Guid organizationId,
            IAccessPolicy accessPolicy, TimeProvider timeProvider, CancellationToken cancellationToken)
        {
            this.service = service;
            this.tenant = tenant;
            this.organizationId = organizationId;
            this.accessPolicy = accessPolicy;
            this.timeProvider = timeProvider;
            this.cancellationToken = cancellationToken;
            TenantId = tenant.Id;
        }

        /// <inheritdoc />
        public Guid TenantId { get; }

        /// <inheritdoc />
        public bool IsAttendanceEnabled()
        {
            EnsureOpen();
            return tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
                tenant.GetAttributeValue<string>("new_product") == Product && tenant.Id == TenantId;
        }

        /// <inheritdoc />
        public bool IsEmployee(Guid contactId)
        {
            if (contactId == Guid.Empty || !IsAttendanceEnabled()) return false;
            var profile = FindStaffProfile(contactId);
            if (profile is null || profile.GetAttributeValue<OptionSetValue>("new_isemployee")?.Value != TestTenant)
                return false;
            var contact = ReadById(service, D365LeaveSchema.Contact, "contactid", contactId,
                new ColumnSet("parentcustomerid", "statecode"), cancellationToken);
            return contact?.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
                Reference(contact, "parentcustomerid", D365LeaveSchema.Account) == TenantId;
        }

        /// <inheritdoc />
        public bool CanRegisterTyphoon(Guid contactId) => IsEmployeeOrApprover(contactId) &&
            IsAllowed(contactId, TyphoonFeature, AccessOperation.Update, ownerContactId: null);

        /// <inheritdoc />
        public bool CanReadRequest(Guid contactId, LeaveRequestSnapshot request)
        {
            if (!IsRequestInScope(request) || !IsEmployee(contactId)) return false;
            if (request.ApplicantContactId == contactId)
                return IsAllowed(contactId, "leave.apply", AccessOperation.Read, request.ApplicantContactId);
            return request.Status == LeaveRequestStatus.Pending && IsCurrentApprover(request, request.Stage, contactId) &&
                IsAllowed(contactId, ApproveFeature, AccessOperation.Read, request.ApplicantContactId);
        }

        /// <summary>核對目前指派與即時 F8，並以同一原 F9 主鍵核對預檢、提交與完成後的重播。</summary>
        public bool CanApplyF9Decision(Guid contactId, LeaveRequestSnapshot request, LeaveApprovalStage stage,
            LeaveApprovalDecision decision)
        {
            if (!IsRequestInScope(request) || decision.RequestId != request.Id ||
                !IsCurrentApprover(request, stage, contactId) ||
                !IsAllowed(contactId, ApproveFeature, AccessOperation.Update, request.ApplicantContactId))
                return false;

            var receipt = FindF9Decision(decision.ApprovalId);
            if (receipt is null && (request.Status != LeaveRequestStatus.Pending || request.Stage != stage ||
                decision.ExpectedVersion != request.Version ||
                OptionalReference(requestEntities[request.Id], "new_approvalid", "new_approval") != decision.ApprovalId))
                return false;

            var row = ReadApproval(service, decision.ApprovalId, cancellationToken);
            if (!MatchesApproval(row, TenantId, request.Id, decision.ExpectedVersion))
                return false;

            int status = Choice(row!, "new_status");
            if (status == 100000000)
                return receipt is null && ReadUtc(row!, "new_expiresat") > timeProvider.GetUtcNow();
            return status == (decision.Approved ? 100000001 : 100000002) &&
                OptionalReference(row!, "new_decidedby", D365LeaveSchema.Contact) == contactId;
        }

        /// <inheritdoc />
        public LeaveCalendarSnapshot? ReadCalendar(Guid contactId, DateTime startsAtLocal, DateTime endsAtLocal)
        {
            if (!IsEmployee(contactId) || startsAtLocal.Year != 2027 || endsAtLocal.Year != 2027)
                return null;
            var profile = FindStaffProfile(contactId);
            if (profile is null) return null;
            var scheduleRows = ReadWorkSchedules(profile.Id, startsAtLocal.Date, endsAtLocal.Date);
            if (scheduleRows.Length == 0) return null;
            var weekly = ReadSchedulePattern(scheduleRows[0]).OrdinaryWeek;
            if (weekly.Count != 7) return null;
            var employeeDays = BuildEmployeeOverrides(scheduleRows, startsAtLocal.Date, endsAtLocal.Date);
            var churchDays = ReadChurchCalendar(startsAtLocal.Date, endsAtLocal.Date);
            if (churchDays is null) return null;
            var firstPattern = ReadSchedulePattern(scheduleRows[0]);
            return NationalCalendar2027.CreateSnapshot(weekly, churchDays, employeeDays,
                firstPattern.FollowsNationalMakeUp, firstPattern.MakeUpPeriods);
        }

        /// <inheritdoc />
        public CalendarScope ReadCalendarScope(Guid contactId)
        {
            if (!IsEmployee(contactId)) throw ContractGap();
            var zone = tenant.GetAttributeValue<string>("new_timezone");
            if (zone is not { Length: > 0 and <= 64 } || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
                throw ContractGap();
            return new CalendarScope(organizationId, TenantId, contactId, zone);
        }

        /// <inheritdoc />
        public LeaveTypePolicy? FindActiveLeaveType(string leaveTypeCode)
        {
            if (!IsIdentifier(leaveTypeCode, 64)) return null;
            var query = new QueryExpression(D365LeaveSchema.LeaveType)
            {
                ColumnSet = new ColumnSet("new_leavetypeid", "new_tenantid", "new_code", "new_version", "new_rules", "new_effectivefrom", "statecode"),
                TopCount = 3
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_code", ConditionOperator.Equal, leaveTypeCode);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            var rows = ReadRows(query, 2);
            if (rows.Count == 0) return null;
            var policies = rows.Select(ParseConfirmedPolicy).Where(value => value is not null).Cast<(Guid Id, LeaveTypePolicy Policy)>()
                .OrderByDescending(value => value.Policy.Version).ToArray();
            if (policies.Length == 0) return null;
            if (policies.Length > 1 && policies[0].Policy.Version == policies[1].Policy.Version)
                throw ContractGap();
            ValidatePolicy(policies[0].Policy);
            return policies[0].Policy;
        }

        /// <inheritdoc />
        public LeaveRequestSnapshot? FindRequest(Guid requestId)
        {
            if (requestId == Guid.Empty) return null;
            if (requests.TryGetValue(requestId, out var cached)) return cached;
            var row = ReadRequestEntity(requestId);
            if (row is null) return null;
            // 後續明細或餘額可能與停班並行，先保存原月份 fence 的版本。
            var first = ReadDateOnly(row, "new_startdate");
            var last = ReadDateOnly(row, "new_enddate");
            AddMonthFences(first, last.AddDays(1));
            var snapshot = ParseRequest(row);
            requestEntities[requestId] = row;
            requests[requestId] = snapshot;
            return snapshot;
        }

        /// <inheritdoc />
        public IReadOnlyList<LeaveRequestSnapshot> ReadOverlappingRequests(Guid applicantContactId, Guid deputyContactId,
            DateTime startsAtLocal, DateTime endsAtLocal)
        {
            AddMonthFences(startsAtLocal, endsAtLocal);
            var query = new QueryExpression(D365LeaveSchema.LeaveRequest)
            {
                ColumnSet = RequestColumns,
                TopCount = MaximumRequestRows + 1
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            // UserLocal 儲存 UTC。先以教會日期欄縮小範圍，再比較原時區的本地時段。
            query.Criteria.AddCondition("new_startdate", ConditionOperator.LessEqual, DateOnlyValue(endsAtLocal));
            query.Criteria.AddCondition("new_enddate", ConditionOperator.GreaterEqual, DateOnlyValue(startsAtLocal));
            var result = ReadRows(query, MaximumRequestRows);
            var matches = new List<LeaveRequestSnapshot>();
            foreach (var row in result)
            {
                var request = ParseRequest(row);
                if (request.Status != LeaveRequestStatus.Rejected &&
                    request.StartsAtLocal < endsAtLocal && request.EndsAtLocal > startsAtLocal &&
                    (request.ApplicantContactId == applicantContactId || request.ApplicantContactId == deputyContactId ||
                     request.DeputyContactId == applicantContactId || request.DeputyContactId == deputyContactId))
                {
                    CacheRequest(row, request);
                    matches.Add(request);
                }
            }
            return matches.AsReadOnly();
        }

        /// <inheritdoc />
        public IReadOnlyList<LeaveRequestSnapshot> ReadTyphoonCandidates(DateTime localDate)
        {
            AddMonthFences(localDate, localDate.AddDays(1));
            var detailQuery = new QueryExpression(D365LeaveSchema.LeaveDetail)
            {
                ColumnSet = new ColumnSet("new_leavedetailid", "new_tenantid", "new_leaverequestid", "new_date", "new_minutes", "new_detailstatus"),
                TopCount = MaximumRequestRows + 1
            };
            detailQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            detailQuery.Criteria.AddCondition("new_date", ConditionOperator.Equal, localDate.Date);
            detailQuery.Criteria.AddCondition("new_minutes", ConditionOperator.GreaterThan, 0);
            detailQuery.Criteria.AddCondition("new_detailstatus", ConditionOperator.Equal, DetailValid);
            var details = ReadRows(detailQuery, MaximumRequestRows);
            var ids = new HashSet<Guid>();
            var output = new List<LeaveRequestSnapshot>(details.Count);
            foreach (var detail in details)
            {
                var requestId = Reference(detail, "new_leaverequestid", D365LeaveSchema.LeaveRequest);
                if (!ids.Add(requestId)) throw ContractGap();
                var request = FindRequest(requestId);
                if (request is null || request.Status == LeaveRequestStatus.Rejected || request.TenantId != TenantId)
                    throw ContractGap();
                output.Add(request);
            }
            return output.AsReadOnly();
        }

        /// <inheritdoc />
        public long ReadBalanceMinutes(Guid contactId, string leaveTypeCode)
        {
            if (!IsEmployee(contactId) || !IsIdentifier(leaveTypeCode, 64))
                return 0;
            AddBalanceFence(contactId, leaveTypeCode);
            var type = FindLeaveTypeEntity(leaveTypeCode);
            if (type is null) return 0;
            var profile = FindStaffProfile(contactId) ?? throw ContractGap();
            var query = new QueryExpression(D365LeaveSchema.LeaveLedger)
            {
                ColumnSet = new ColumnSet("new_leaveledgerid", "new_tenantid", "new_staffprofileid", "new_leavetypeid",
                    "new_entrykey", "new_entrytype", "new_minutes"),
                TopCount = MaximumLedgerRows + 1
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_staffprofileid", ConditionOperator.Equal, profile.Id);
            query.Criteria.AddCondition("new_leavetypeid", ConditionOperator.Equal, type.Id);
            var entries = ReadRows(query, MaximumLedgerRows).Select(ParseLedger).ToArray();
            return LeaveLedgerService.CalculateBalanceMinutes(new LeaveActorScope(TenantId, contactId), leaveTypeCode, entries);
        }

        /// <inheritdoc />
        public LeaveLedgerEntry? FindLedgerEntry(Guid entryId)
        {
            if (entryId == Guid.Empty) return null;
            var query = new QueryExpression(D365LeaveSchema.LeaveLedger)
            {
                ColumnSet = new ColumnSet("new_leaveledgerid", "new_tenantid", "new_staffprofileid", "new_leavetypeid",
                    "new_entrykey", "new_entrytype", "new_minutes"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_entrykey", ConditionOperator.Equal, entryId.ToString("D"));
            var rows = ReadRows(query, 1);
            return rows.Count == 0 ? null : ParseLedger(rows[0]);
        }

        /// <inheritdoc />
        public void CreateRequest(LeaveRequestSnapshot request)
        {
            ValidateRequest(request);
            if (FindRequest(request.Id) is not null) throw ContractGap();
            var profile = FindStaffProfile(request.ApplicantContactId) ?? throw ContractGap();
            var leaveType = FindLeaveTypeEntity(request.LeaveTypeCode) ?? throw ContractGap();
            AddMonthFences(request.StartsAtLocal, request.EndsAtLocal);
            AddBalanceFence(request.ApplicantContactId, request.LeaveTypeCode);
            var entity = CreateRequestEntity(request, profile.Id, leaveType.Id);
            writes.Add(new CreateRequest { Target = entity });
            requestEntities[request.Id] = entity;
            requests[request.Id] = request;
            foreach (var day in request.Days)
            {
                writes.Add(new CreateRequest { Target = CreateDetailEntity(request, day, DetailValid) });
            }
        }

        /// <inheritdoc />
        public bool TryUpdateRequest(LeaveRequestSnapshot request, long expectedVersion)
        {
            ValidateRequest(request);
            if (!requests.TryGetValue(request.Id, out var oldSnapshot))
                oldSnapshot = FindRequest(request.Id) ?? throw ContractGap();
            var oldEntity = requestEntities[request.Id];
            if (!D365LeaveSchema.TryReadVersion(oldEntity.GetAttributeValue<string>("new_businessversion"), out var actualVersion) ||
                actualVersion != expectedVersion || request.Version != checked(expectedVersion + 1) ||
                request.TenantId != TenantId || request.Id != oldSnapshot.Id)
                return false;

            AddMonthFences(request.StartsAtLocal, request.EndsAtLocal);
            AddBalanceFence(request.ApplicantContactId, request.LeaveTypeCode);
            var target = new Entity(D365LeaveSchema.LeaveRequest, oldEntity.Id)
            {
                RowVersion = RequiredRowVersion(oldEntity),
                ["new_requeststatus"] = new OptionSetValue(StatusValue(request)),
                ["new_minutes"] = request.TotalMinutes,
                ["new_businessversion"] = D365LeaveSchema.FormatVersion(request.Version),
                ["new_approvalid"] = null,
                ["new_startdate"] = DateOnlyValue(request.StartsAtLocal),
                ["new_enddate"] = DateOnlyValue(request.EndsAtLocal)
            };
            var update = new UpdateRequest { Target = target };
            update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
            writes.Add(update);
            if (oldSnapshot.Status == LeaveRequestStatus.Pending && request.Status != LeaveRequestStatus.Pending)
                StageAttachmentClosure(request.Id);
            UpdateDetailRows(request, oldSnapshot);
            requests[request.Id] = request;
            requestEntities[request.Id] = Merge(oldEntity, target);
            return true;
        }

        /// <inheritdoc />
        public LeaveF9DecisionReceipt? FindF9Decision(Guid approvalId)
        {
            if (approvalId == Guid.Empty) return null;
            var query = new QueryExpression(D365LeaveSchema.LeaveF9Receipt)
            {
                ColumnSet = new ColumnSet("new_leavef9receiptid", "new_tenantid", "new_leaverequestid", "new_f9approvalid",
                    "new_requestversion", "new_stage", "new_decision", "new_decidingcontactid"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_f9approvalid", ConditionOperator.Equal, approvalId);
            var rows = ReadRows(query, 1);
            if (rows.Count == 0) return null;
            var receipt = ParseF9Receipt(rows[0]);
            return receipt.Decision.ApprovalId == approvalId ? receipt : throw ContractGap();
        }

        /// <inheritdoc />
        public void RecordF9Decision(LeaveF9DecisionReceipt receipt)
        {
            if (receipt.TenantId != TenantId || receipt.Decision.ApprovalId == Guid.Empty ||
                receipt.Decision.RequestId == Guid.Empty || receipt.ContactId == Guid.Empty)
                throw ContractGap();
            var existing = FindF9Decision(receipt.Decision.ApprovalId);
            if (existing is { } saved)
            {
                if (saved != receipt) throw ContractGap();
                return;
            }
            var request = FindRequest(receipt.Decision.RequestId) ?? throw ContractGap();
            var version = D365LeaveSchema.FormatVersion(receipt.Decision.ExpectedVersion);
            var entity = new Entity(D365LeaveSchema.LeaveF9Receipt, DeterministicGuid.Create(
                "gs2.leave.f9.receipt", TenantId, receipt.Decision.ApprovalId))
            {
                ["new_name"] = receipt.Decision.ApprovalId.ToString("D"),
                ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                ["new_leaverequestid"] = new EntityReference(D365LeaveSchema.LeaveRequest, request.Id),
                ["new_f9approvalid"] = new EntityReference("new_approval", receipt.Decision.ApprovalId),
                ["new_requestversion"] = version,
                ["new_stage"] = new OptionSetValue(StageValue(receipt.Stage)),
                ["new_decision"] = new OptionSetValue(receipt.Decision.Approved ? 100000000 : 100000001),
                ["new_decidingcontactid"] = new EntityReference(D365LeaveSchema.Contact, receipt.ContactId),
                ["new_decidedon"] = timeProvider.GetUtcNow().UtcDateTime
            };
            writes.Add(new CreateRequest { Target = entity });
        }

        /// <inheritdoc />
        public void StageApproval(LeaveF9ApprovalIntent intent)
        {
            if (intent.Id == Guid.Empty || intent.TenantId != TenantId || intent.RequestId == Guid.Empty ||
                intent.RequestVersion <= 0 || !Enum.IsDefined(intent.Stage)) throw ContractGap();
            QueueOutbox(intent.Id, OutboxTargetF9, OutboxApproval, intent.RequestId,
                new { version = 1, kind = "leave-approval", requestId = intent.RequestId.ToString("D"),
                    stage = (int)intent.Stage, requestVersion = intent.RequestVersion });
        }

        /// <inheritdoc />
        public void AppendLedgerEntry(LeaveLedgerEntry entry)
        {
            if (entry.TenantId != TenantId || entry.Id == Guid.Empty || entry.ContactId == Guid.Empty ||
                !IsIdentifier(entry.LeaveTypeCode, 64) || entry.MinutesDelta == 0)
                throw ContractGap();
            var existing = FindLedgerEntry(entry.Id);
            if (existing is { } saved)
            {
                if (saved != entry) throw ContractGap();
                return;
            }
            if (!writtenLedgers.Add(entry.Id)) throw ContractGap();
            var profile = FindStaffProfile(entry.ContactId) ?? throw ContractGap();
            var leaveType = FindLeaveTypeEntity(entry.LeaveTypeCode) ?? throw ContractGap();
            int kind = entry.Kind switch
            {
                LeaveLedgerKind.Grant => LedgerGrant,
                LeaveLedgerKind.Use => LedgerUse,
                LeaveLedgerKind.Return => LedgerReturn,
                LeaveLedgerKind.Settlement => LedgerSettlement,
                _ => throw ContractGap()
            };
            var entity = CreateLedgerRow(TenantId, profile.Id, leaveType.Id, entry.Id, kind,
                Math.Abs(entry.MinutesDelta), timeProvider.GetUtcNow().UtcDateTime);
            AddCreateOrExactReadback(D365LeaveSchema.LeaveLedger, entity, ["new_entrykey"], entry.Id.ToString("D"));
            if (entry.RequestId is { } requestId && requestId != Guid.Empty)
                QueueOutbox(DeterministicGuid.Create("gs2.leave.ledger.event", entry.Id), OutboxTargetF4,
                    OutboxDecision, requestId, new { version = 1, kind = "leave-ledger", entryId = entry.Id.ToString("D") });
        }

        /// <inheritdoc />
        public TyphoonDayResult? FindTyphoonDay(DateTime localDate)
        {
            if (!IsLocalDate(localDate)) return null;
            AddMonthFence(localDate);
            var key = TyphoonScopeKey(TenantId);
            var query = new QueryExpression(D365LeaveSchema.CalendarDay)
            {
                ColumnSet = new ColumnSet("new_calendardayid", "new_tenantid", "new_date", "new_daytype", "new_scopekey", "new_source"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_date", ConditionOperator.Equal, localDate.Date);
            query.Criteria.AddCondition("new_scopekey", ConditionOperator.Equal, key);
            var rows = ReadRows(query, 1);
            if (rows.Count == 0) return null;
            var row = rows[0];
            if (Choice(row, "new_daytype") != 100000004 ||
                row.GetAttributeValue<string>("new_scopekey") != key ||
                row.GetAttributeValue<string>("new_source") is not { } source ||
                !TryParseTyphoonSource(source, out var affected, out var minutes))
                throw ContractGap();
            return new TyphoonDayResult(localDate.Date, affected, minutes, AlreadyRegistered: true);
        }

        /// <inheritdoc />
        public void RegisterTyphoonDay(TyphoonDayResult result)
        {
            if (!IsLocalDate(result.LocalDate) || result.AffectedRequests < 0 ||
                result.AffectedRequests > MaximumRequestRows || result.ReturnedMinutes < 0 ||
                result.ReturnedMinutes > result.AffectedRequests * 480L || result.AlreadyRegistered)
                throw ContractGap();
            var scopeKey = TyphoonScopeKey(TenantId);
            var source = $"gs2-typhoon-v1|{result.AffectedRequests.ToString(CultureInfo.InvariantCulture)}|{result.ReturnedMinutes.ToString(CultureInfo.InvariantCulture)}";
            if (FindTyphoonDay(result.LocalDate) is not null) throw ContractGap();
            var entity = new Entity(D365LeaveSchema.CalendarDay,
                DeterministicGuid.Create("gs2.leave.typhoon.day", TenantId, result.LocalDate))
            {
                ["new_name"] = $"颱風停班 {result.LocalDate:yyyy-MM-dd}",
                ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                ["new_date"] = DateOnlyValue(result.LocalDate),
                ["new_daytype"] = new OptionSetValue(100000004),
                ["new_scopekey"] = scopeKey,
                ["new_source"] = source
            };
            AddCreateOrExactReadback(D365LeaveSchema.CalendarDay, entity,
                ["new_tenantid", "new_date", "new_scopekey"], scopeKey, result.LocalDate.Date);
            AddMonthFence(result.LocalDate);
        }

        /// <inheritdoc />
        public void AppendAudit(LeaveAuditEntry entry)
        {
            if (entry.Id == Guid.Empty || entry.TenantId != TenantId || entry.ActorContactId == Guid.Empty ||
                entry.RequestId == Guid.Empty && entry.Kind is not (LeaveAuditKind.TyphoonRegistered))
                throw ContractGap();
            var query = new QueryExpression("new_auditentry")
            {
                ColumnSet = new ColumnSet("new_auditentryid", "new_tenantid", "new_actorcontactid", "new_entity",
                    "new_recordid", "new_eventid", "new_at", "new_correlationid"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, entry.Id.ToString("D"));
            var existing = ReadRows(query, 1);
            string entityName = entry.RequestId is null ? D365LeaveSchema.CalendarDay : D365LeaveSchema.LeaveRequest;
            string recordId = entry.RequestId?.ToString("D") ?? $"typhoon:{entry.LocalDate:yyyy-MM-dd}";
            if (existing.Count != 0)
            {
                var saved = existing[0];
                if (Reference(saved, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                    Reference(saved, "new_actorcontactid", D365LeaveSchema.Contact) != entry.ActorContactId ||
                    saved.GetAttributeValue<string>("new_entity") != entityName ||
                    saved.GetAttributeValue<string>("new_recordid") != recordId)
                    throw ContractGap();
                return;
            }
            var audit = new Entity("new_auditentry")
            {
                ["new_name"] = AuditName(entry.Kind),
                ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                ["new_actorcontactid"] = new EntityReference(D365LeaveSchema.Contact, entry.ActorContactId),
                ["new_at"] = timeProvider.GetUtcNow().UtcDateTime,
                ["new_entity"] = entityName,
                ["new_recordid"] = recordId,
                ["new_eventid"] = entry.Id.ToString("D"),
                ["new_correlationid"] = entry.Id.ToString("D")
            };
            writes.Add(new CreateRequest { Target = audit });
        }

        /// <inheritdoc />
        public void StageNotification(LeaveNotificationIntent intent)
        {
            if (intent.Id == Guid.Empty || intent.TenantId != TenantId || intent.RequestId == Guid.Empty || intent.ContactId == Guid.Empty)
                throw ContractGap();
            QueueOutbox(intent.Id, OutboxTargetF5, OutboxNotification, intent.RequestId,
                new { version = 1, kind = "leave-notification", contactId = intent.ContactId.ToString("D"),
                    notification = (int)intent.Kind, date = intent.LocalDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    returnedMinutes = intent.ReturnedMinutes });
        }

        /// <inheritdoc />
        public void StageBlockedDate(LeaveScheduleIntent<BlockedDateChange> intent)
        {
            if (intent.Id == Guid.Empty || intent.Change.Scope.ChurchId != TenantId || intent.RequestId == Guid.Empty)
                throw ContractGap();
            QueueOutbox(intent.Id, OutboxTargetCalendar, OutboxBlockedDate, intent.RequestId,
                new { version = 1, kind = "blocked-date", requestId = intent.RequestId.ToString("D"),
                    contactId = intent.Change.Scope.ContactId.ToString("D"),
                    startsOn = intent.Change.StartsOn.ToDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    endsOn = intent.Change.EndsOn.ToDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    sourceKind = (int)intent.Change.Source.Kind, sourceId = intent.Change.Source.Id.ToString("D"),
                    sourceVersion = D365LeaveSchema.FormatVersion(intent.Change.SourceVersion), active = intent.Change.Active });
        }

        /// <summary>由同案同日帳本鍵定位原 F4 建立要求，缺少原案或已消耗的事件均拒絕整筆交易。</summary>
        public void StageCombinedProjection(CombinedLeaveProjectionIntent intent)
        {
            EnsureOpen();
            var blocked = intent.BlockedDate;
            var change = blocked.Change;
            if (change.Scope.OrganizationId != organizationId || change.Scope.ChurchId != TenantId ||
                !requests.TryGetValue(blocked.RequestId, out var request) || request.CalendarScope != change.Scope ||
                request.Version != change.SourceVersion ||
                !pendingProjections.Remove(ProjectionOperation(intent), out var row)) throw ContractGap();
            AttachProjection(row, intent);
        }

        /// <summary>保留原單獨事件的資料格式，合併介面不再額外排入這筆要求。</summary>
        public void StageCalendarEvent(LeaveScheduleIntent<CalendarEventChange> intent)
        {
            if (intent.Id == Guid.Empty || intent.Change.Scope.ChurchId != TenantId || intent.RequestId == Guid.Empty)
                throw ContractGap();
            QueueOutbox(intent.Id, OutboxTargetCalendar, OutboxCalendarEvent, intent.RequestId,
                new { version = 1, kind = "calendar-event", requestId = intent.RequestId.ToString("D"),
                    eventId = intent.Change.GetEventId().ToString("D"), eventKey = intent.Change.GetEventKey(),
                    type = (int)intent.Change.Type, audience = (int)intent.Change.Audience, name = intent.Change.Name,
                    startsAtLocal = intent.Change.StartsAt.Value.ToString("O", CultureInfo.InvariantCulture),
                    endsAtLocal = intent.Change.EndsAt.Value.ToString("O", CultureInfo.InvariantCulture),
                    timeZoneId = intent.Change.Scope.IanaTimeZoneId,
                    sourceKind = (int)intent.Change.Source.Kind, sourceId = intent.Change.Source.Id.ToString("D"),
                    sourceVersion = D365LeaveSchema.FormatVersion(intent.Change.SourceVersion),
                    status = (int)intent.Change.Status, groupId = intent.Change.GroupId?.ToString("D") });
        }

        /// <summary>一筆 CAS／Create 交易，先 touch 所有有序 fence；未知 D365 結果由同一業務鍵讀回。</summary>
        internal void Commit(CancellationToken ct)
        {
            EnsureOpen();
            ct.ThrowIfCancellationRequested();
            if (pendingProjections.Count != 0) throw ContractGap();
            if (writes.Count == 0) return;
            var requests = new OrganizationRequestCollection();
            foreach (var fence in fences.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                requests.Add(fence.Value);
            foreach (var write in writes) requests.Add(write);
            ct.ThrowIfCancellationRequested();
            ExecuteBoundedTransaction(service, requests);
            completed = true;
            ClearLocalState();
        }

        /// <summary>在 callback 成功、失敗或取消後解除本次 transaction 對 lease、Entity 與暫存集合的所有參照。</summary>
        internal void Close()
        {
            if (!completed) ClearLocalState();
        }

        private static readonly ColumnSet RequestColumns = new(
            "new_leaverequestid", "new_tenantid", "new_staffprofileid", "new_deputycontactid", "new_leavetypeid",
            "new_approvalid", "new_requestkey", "new_businessversion", "new_timezoneid", "new_starton", "new_endon",
            "new_startdate", "new_enddate", "new_minutes", "new_requeststatus", "statecode");

        private static readonly ColumnSet DetailColumns = new(
            "new_leavedetailid", "new_tenantid", "new_leaverequestid", "new_date", "new_minutes", "new_detailstatus", "statecode");

        private Entity? FindStaffProfile(Guid contactId)
        {
            if (staffProfiles.TryGetValue(contactId, out var cached)) return cached;
            var query = new QueryExpression(D365LeaveSchema.StaffProfile)
            {
                ColumnSet = new ColumnSet("new_staffprofileid", "new_tenantid", "new_contactid", "new_isemployee",
                    "new_deputycontactid", "new_approvercontactid", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
            var rows = ReadRows(query, 1);
            var profile = rows.Count == 0 ? null : rows[0];
            if (profile is not null)
            {
                if (profile.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                    Reference(profile, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                    Reference(profile, "new_contactid", D365LeaveSchema.Contact) != contactId)
                    throw ContractGap();
                staffProfiles.Add(contactId, profile);
            }
            return profile;
        }

        private bool IsEmployeeOrApprover(Guid contactId) => contactId != Guid.Empty &&
            (IsEmployee(contactId) || FindStaffProfile(contactId) is { } profile &&
                (OptionalReference(profile, "new_approvercontactid", D365LeaveSchema.Contact) == contactId));

        /// <summary>同一關卡只採權威指定人；重播仍用原收據關卡，避免改把下一關當成原決定的授權。</summary>
        private bool IsCurrentApprover(LeaveRequestSnapshot request, LeaveApprovalStage stage, Guid contactId)
        {
            if (contactId == request.DeputyContactId) return stage == LeaveApprovalStage.Deputy;
            var profile = FindStaffProfile(request.ApplicantContactId);
            if (profile is null || OptionalReference(profile, "new_approvercontactid", D365LeaveSchema.Contact) != contactId)
                return false;
            return stage == LeaveApprovalStage.Supervisor;
        }

        private bool IsAllowed(Guid contactId, string feature, AccessOperation operation, Guid? ownerContactId)
        {
            if (contactId == Guid.Empty) return false;
            var actor = new Actor(contactId, TenantId, Product);
            var authorization = accessPolicy.AuthorizeAsync(actor, feature, operation,
                new DataScope(TenantId, ownerContactId, null), cancellationToken);
            if (!authorization.IsCompletedSuccessfully) throw ContractGap();
            return authorization.Result.Allowed;
        }

        private bool IsRequestInScope(LeaveRequestSnapshot request) => request is not null &&
            request.Id != Guid.Empty && request.TenantId == TenantId && request.ApplicantContactId != Guid.Empty;

        private Entity? ReadRequestEntity(Guid requestId)
        {
            var row = ReadById(service, D365LeaveSchema.LeaveRequest, "new_leaverequestid", requestId,
                RequestColumns, cancellationToken);
            if (row is null) return null;
            if (Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                return null;
            return row;
        }

        private LeaveRequestSnapshot ParseRequest(Entity row)
        {
            if (Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                row.Id == Guid.Empty || row.LogicalName != D365LeaveSchema.LeaveRequest ||
                !D365LeaveSchema.TryReadVersion(row.GetAttributeValue<string>("new_businessversion"), out long version))
                throw ContractGap();
            var profile = ReadById(service, D365LeaveSchema.StaffProfile, "new_staffprofileid",
                Reference(row, "new_staffprofileid", D365LeaveSchema.StaffProfile),
                new ColumnSet("new_tenantid", "new_contactid", "new_isemployee", "statecode"), cancellationToken)
                ?? throw ContractGap();
            if (Reference(profile, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                profile.GetAttributeValue<OptionSetValue>("new_isemployee")?.Value != TestTenant)
                throw ContractGap();
            Guid applicant = Reference(profile, "new_contactid", D365LeaveSchema.Contact);
            Guid deputy = Reference(row, "new_deputycontactid", D365LeaveSchema.Contact);
            var type = ReadById(service, D365LeaveSchema.LeaveType, "new_leavetypeid",
                Reference(row, "new_leavetypeid", D365LeaveSchema.LeaveType),
                new ColumnSet("new_tenantid", "new_code", "new_version", "new_rules", "statecode"), cancellationToken)
                ?? throw ContractGap();
            if (Reference(type, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                !int.TryParse(type.GetAttributeValue<int?>("new_version")?.ToString(CultureInfo.InvariantCulture), out int typeVersion) ||
                ParseConfirmedPolicy(type) is not { } parsedPolicy || parsedPolicy.Policy.Version != typeVersion)
                throw ContractGap();
            var policy = parsedPolicy.Policy;
            if (row.GetAttributeValue<string>("new_timezoneid") is not { Length: > 0 and <= 64 } zone ||
                !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var originalZone))
                throw ContractGap();
            DateTime starts = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTimeFromUtc(ReadUtc(row, "new_starton"), originalZone), DateTimeKind.Unspecified);
            DateTime ends = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTimeFromUtc(ReadUtc(row, "new_endon"), originalZone), DateTimeKind.Unspecified);
            if (DateOnlyValue(starts) != ReadDateOnly(row, "new_startdate") ||
                DateOnlyValue(ends) != ReadDateOnly(row, "new_enddate"))
                throw ContractGap();
            int statusCode = Choice(row, "new_requeststatus");
            var status = statusCode switch
            {
                RequestPendingDeputy or RequestPendingApproval => LeaveRequestStatus.Pending,
                RequestApproved => LeaveRequestStatus.Approved,
                RequestRejected or RequestWithdrawn or RequestCancelled => LeaveRequestStatus.Rejected,
                _ => throw ContractGap()
            };
            var stage = statusCode switch
            {
                RequestPendingDeputy => LeaveApprovalStage.Deputy,
                RequestPendingApproval => ResolveApprovalStage(row.Id, policy, ReadInt(row, "new_minutes")),
                RequestApproved or RequestRejected or RequestWithdrawn or RequestCancelled => LeaveApprovalStage.Closed,
                _ => throw ContractGap()
            };
            var days = ReadRequestDays(row.Id, starts, ends);
            return new LeaveRequestSnapshot(row.Id, TenantId, applicant, deputy, policy, starts, ends, status, stage,
                version, days, new CalendarScope(organizationId, TenantId, applicant, zone));
        }

        /// <summary>依已發布的欄值重建完整 F9 原決定，重播比對涵蓋案件、操作者、關卡與原版本。</summary>
        private LeaveF9DecisionReceipt ParseF9Receipt(Entity row)
        {
            if (row.LogicalName != D365LeaveSchema.LeaveF9Receipt ||
                Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                !D365LeaveSchema.TryReadVersion(row.GetAttributeValue<string>("new_requestversion"), out var requestVersion))
                throw ContractGap();

            Guid requestId = Reference(row, "new_leaverequestid", D365LeaveSchema.LeaveRequest);
            Guid approvalId = Reference(row, "new_f9approvalid", "new_approval");
            Guid contactId = Reference(row, "new_decidingcontactid", D365LeaveSchema.Contact);
            LeaveApprovalStage stage = StageFromValue(Choice(row, "new_stage"));
            bool approved = Choice(row, "new_decision") switch
            {
                100000000 => true,
                100000001 => false,
                _ => throw ContractGap()
            };
            var decision = new LeaveApprovalDecision(requestId, approvalId, requestVersion, approved);
            return new LeaveF9DecisionReceipt(TenantId, contactId, stage, decision);
        }

        /// <summary>
        /// 依穩定分錄鍵還原帳目。請假使用／退還分錄必須有同案 F4 outbox，並從原案正式明細重建 RequestId 與日期，
        /// 避免 D365 欄位不足時把重播誤判為相同。一般給予／結算列不得偽裝成請假日別分錄。
        /// </summary>
        private LeaveLedgerEntry ParseLedger(Entity row)
        {
            if (row.LogicalName != D365LeaveSchema.LeaveLedger ||
                Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                !Guid.TryParseExact(row.GetAttributeValue<string>("new_entrykey"), "D", out var entryId) ||
                entryId == Guid.Empty || row.Id != entryId)
                throw ContractGap();

            var profile = ReadById(service, D365LeaveSchema.StaffProfile, "new_staffprofileid",
                Reference(row, "new_staffprofileid", D365LeaveSchema.StaffProfile),
                new ColumnSet("new_tenantid", "new_contactid", "statecode"), cancellationToken)
                ?? throw ContractGap();
            if (Reference(profile, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                profile.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw ContractGap();
            Guid contactId = Reference(profile, "new_contactid", D365LeaveSchema.Contact);

            var leaveType = ReadById(service, D365LeaveSchema.LeaveType, "new_leavetypeid",
                Reference(row, "new_leavetypeid", D365LeaveSchema.LeaveType),
                new ColumnSet("new_tenantid", "new_code", "statecode"), cancellationToken)
                ?? throw ContractGap();
            if (Reference(leaveType, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                leaveType.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !IsIdentifier(leaveType.GetAttributeValue<string>("new_code"), 64))
                throw ContractGap();

            LeaveLedgerKind kind = Choice(row, "new_entrytype") switch
            {
                LedgerGrant => LeaveLedgerKind.Grant,
                LedgerUse => LeaveLedgerKind.Use,
                LedgerReturn => LeaveLedgerKind.Return,
                LedgerSettlement => LeaveLedgerKind.Settlement,
                _ => throw ContractGap()
            };
            int amount = ReadInt(row, "new_minutes");
            if (amount <= 0) throw ContractGap();
            int signedMinutes = kind is LeaveLedgerKind.Grant or LeaveLedgerKind.Return ? amount : -amount;
            var parsed = new LeaveLedgerEntry(entryId, TenantId, contactId,
                leaveType.GetAttributeValue<string>("new_code")!, kind, signedMinutes);

            Guid eventId = DeterministicGuid.Create("gs2.leave.ledger.event", entryId);
            var query = new QueryExpression(D365LeaveSchema.LeaveOutbox)
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_leaverequestid", "new_operationid", "new_target",
                    "new_eventkind", "new_payloadversion", "new_payload"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, eventId.ToString("D"));
            query.Criteria.AddCondition("new_target", ConditionOperator.Equal, OutboxTargetF4);
            query.Criteria.AddCondition("new_eventkind", ConditionOperator.Equal, OutboxDecision);
            var outboxRows = ReadRows(query, 1);
            if (outboxRows.Count == 0)
            {
                if (kind is LeaveLedgerKind.Use or LeaveLedgerKind.Return) throw ContractGap();
                return parsed;
            }

            var outbox = outboxRows[0];
            if (ReadInt(outbox, "new_payloadversion") != 1 ||
                !HasLedgerOutboxPayload(outbox.GetAttributeValue<string>("new_payload"), entryId))
                throw ContractGap();
            Guid requestId = Reference(outbox, "new_leaverequestid", D365LeaveSchema.LeaveRequest);
            var request = FindRequest(requestId) ?? throw ContractGap();
            if (request.ApplicantContactId != contactId ||
                !string.Equals(request.LeaveTypeCode, parsed.LeaveTypeCode, StringComparison.Ordinal))
                throw ContractGap();

            foreach (var day in request.Days)
            {
                var expected = BuildRequestDayLedger(request, day, kind);
                if (expected.Id == entryId)
                    return expected;
            }
            throw ContractGap();
        }

        /// <summary>用固定窄 JSON 契約確認 ledger outbox 與分錄完全對應，不容忍不明 payload。</summary>
        private static bool HasLedgerOutboxPayload(string? json, Guid entryId)
        {
            if (json is not { Length: > 0 and <= 4000 }) return false;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == 3 &&
                root.TryGetProperty("version", out var version) && version.TryGetInt32(out int parsedVersion) && parsedVersion == 1 &&
                root.TryGetProperty("kind", out var kind) && kind.GetString() == "leave-ledger" &&
                root.TryGetProperty("entryId", out var savedId) && savedId.GetString() == entryId.ToString("D");
        }

        /// <summary>回報識別碼僅接受有界 ASCII 字元，欄位內容不會被用來重導租戶或實體。</summary>
        internal static bool IsIdentifier(string? value, int maximumLength)
        {
            if (value is null || value.Length == 0 || value.Length > maximumLength) return false;
            foreach (char character in value)
                if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
                    return false;
            return true;
        }

        /// <summary>只接受牆上純日期，阻止 D365 UserLocal／UTC 欄位改變教會日曆日。</summary>
        private static bool IsLocalDate(DateTime value) =>
            value.Kind == DateTimeKind.Unspecified && value.TimeOfDay == TimeSpan.Zero;

        /// <summary>在跨組件邊界重驗假別純值，不依賴 Core 的 internal helper。</summary>
        private static void ValidatePolicy(LeaveTypePolicy policy)
        {
            if (!IsIdentifier(policy.Code, 64) || policy.Version <= 0 || policy.MinimumMinutes is < 1 or > 480 ||
                policy.SecondApprovalThresholdMinutes is <= 0 or > 480 * LeaveCalculator.MaximumRequestDays)
                throw ContractGap();
        }

        /// <summary>以 Core 保留的命名空間與欄位順序重建唯一請假日分錄，維持跨程式版本穩定。</summary>
        private static LeaveLedgerEntry BuildRequestDayLedger(LeaveRequestSnapshot request, LeaveRequestDay day,
            LeaveLedgerKind kind)
        {
            if (day.Minutes <= 0 || kind is not (LeaveLedgerKind.Use or LeaveLedgerKind.Return)) throw ContractGap();
            Guid id = DeterministicGuid.Create("goodshepherd.leave.ledger", request.TenantId, request.Id, day.Id, (int)kind);
            int minutes = kind == LeaveLedgerKind.Use ? -day.Minutes : day.Minutes;
            return new LeaveLedgerEntry(id, request.TenantId, request.ApplicantContactId, request.LeaveTypeCode,
                kind, minutes, request.Id, day.LocalDate);
        }

        private LeaveApprovalStage ResolveApprovalStage(Guid requestId, LeaveTypePolicy policy, int totalMinutes)
        {
            var query = new QueryExpression(D365LeaveSchema.LeaveF9Receipt)
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_leaverequestid", "new_stage", "new_decision",
                    "new_decidingcontactid", "new_f9approvalid", "new_requestversion"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_leaverequestid", ConditionOperator.Equal, requestId);
            query.Criteria.AddCondition("new_stage", ConditionOperator.Equal, StageValue(LeaveApprovalStage.Supervisor));
            var rows = ReadRows(query, 1);
            if (rows.Count == 0) return LeaveApprovalStage.Supervisor;
            var receipt = ParseF9Receipt(rows[0]);
            if (receipt.Decision.RequestId != requestId || receipt.Stage != LeaveApprovalStage.Supervisor)
                throw ContractGap();
            if (receipt.Decision.Approved &&
                policy.SecondApprovalThresholdMinutes is int threshold && totalMinutes >= threshold)
                return LeaveApprovalStage.SecondApprover;
            return LeaveApprovalStage.Supervisor;
        }

        private System.Collections.ObjectModel.ReadOnlyCollection<LeaveRequestDay> ReadRequestDays(Guid requestId, DateTime starts, DateTime ends)
        {
            int expected = (ends.AddTicks(-1).Date - starts.Date).Days + 1;
            if (expected is < 1 or > LeaveCalculator.MaximumRequestDays) throw ContractGap();
            var query = new QueryExpression(D365LeaveSchema.LeaveDetail)
            {
                ColumnSet = DetailColumns,
                TopCount = expected + 1
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_leaverequestid", ConditionOperator.Equal, requestId);
            var rows = ReadRows(query, expected);
            if (rows.Count != expected) throw ContractGap();
            var output = new LeaveRequestDay[expected];
            for (int index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                DateTime date = ReadDateOnly(row, "new_date");
                int state = Choice(row, "new_detailstatus");
                int minutes = state == DetailCancelled ? 0 : ReadInt(row, "new_minutes");
                if (state is not (DetailValid or DetailTyphoonReturned or DetailCancelled)) throw ContractGap();
                var day = new LeaveRequestDay(row.Id, date, minutes);
                output[index] = day;
                detailEntities.Add(day.Id, row);
            }
            Array.Sort(output, static (left, right) => left.LocalDate.CompareTo(right.LocalDate));
            return Array.AsReadOnly(output);
        }

        private Entity[] ReadWorkSchedules(Guid profileId, DateTime from, DateTime through)
        {
            var query = new QueryExpression(D365LeaveSchema.WorkSchedule)
            {
                ColumnSet = new ColumnSet("new_workscheduleid", "new_tenantid", "new_staffprofileid", "new_effectivedate", "new_pattern", "statecode"),
                TopCount = 32
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_staffprofileid", ConditionOperator.Equal, profileId);
            query.Criteria.AddCondition("new_effectivedate", ConditionOperator.LessEqual, through.Date);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            query.AddOrder("new_effectivedate", OrderType.Descending);
            var rows = ReadRows(query, 31);
            return rows.OrderBy(row => ReadDateOnly(row, "new_effectivedate")).ToArray();
        }

        private Dictionary<DateTime, LeaveDayOverride> BuildEmployeeOverrides(IReadOnlyList<Entity> schedules,
            DateTime starts, DateTime ends)
        {
            var parsed = schedules.Select(row => (Effective: ReadDateOnly(row, "new_effectivedate"), Pattern: ReadSchedulePattern(row)))
                .OrderBy(item => item.Effective).ToArray();
            var output = new Dictionary<DateTime, LeaveDayOverride>();
            for (DateTime date = starts.Date; date <= ends.Date; date = date.AddDays(1))
            {
                var selected = parsed.LastOrDefault(item => item.Effective <= date);
                if (selected.Pattern is null) throw ContractGap();
                output.Add(date, new LeaveDayOverride(selected.Pattern.OrdinaryWeek[date.DayOfWeek]));
            }
            return output;
        }

        private Dictionary<DateTime, LeaveDayOverride>? ReadChurchCalendar(DateTime from, DateTime through)
        {
            var query = new QueryExpression(D365LeaveSchema.CalendarDay)
            {
                ColumnSet = new ColumnSet("new_calendardayid", "new_tenantid", "new_date", "new_daytype", "new_scopekey", "new_source"),
                TopCount = 732
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_date", ConditionOperator.GreaterEqual, from.Date);
            query.Criteria.AddCondition("new_date", ConditionOperator.LessEqual, through.Date);
            var rows = ReadRows(query, 731);
            var result = new Dictionary<DateTime, LeaveDayOverride>();
            foreach (var row in rows)
            {
                DateTime date = ReadDateOnly(row, "new_date");
                string key = row.GetAttributeValue<string>("new_scopekey") ?? throw ContractGap();
                if (key != ChurchCalendarScopeKey(TenantId) && key != TyphoonScopeKey(TenantId)) continue;
                int type = Choice(row, "new_daytype");
                if (type is 100000000 or 100000001 or 100000002) continue;
                var day = type switch
                {
                    100000003 => new LeaveDayOverride(Array.Empty<LeaveWorkPeriod>(), IsBlackout: true),
                    100000004 => new LeaveDayOverride(Array.Empty<LeaveWorkPeriod>(), IsTyphoonClosed: true),
                    _ => throw ContractGap()
                };
                if (!result.TryAdd(date, day)) throw ContractGap();
            }
            return result;
        }

        private LeaveWorkSchedulePattern ReadSchedulePattern(Entity row)
        {
            if (Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                row.GetAttributeValue<string>("new_pattern") is not { Length: > 0 and <= 1000 } json)
                throw ContractGap();
            return LeaveWorkSchedulePattern.Parse(json);
        }

        private Entity? FindLeaveTypeEntity(string code)
        {
            var query = new QueryExpression(D365LeaveSchema.LeaveType)
            {
                ColumnSet = new ColumnSet("new_leavetypeid", "new_tenantid", "new_code", "new_version", "new_rules", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_code", ConditionOperator.Equal, code);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            var rows = ReadRows(query, 1);
            return rows.Count == 0 ? null : rows[0];
        }

        private (Guid Id, LeaveTypePolicy Policy)? ParseConfirmedPolicy(Entity row)
        {
            if (row.Id == Guid.Empty || Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                row.GetAttributeValue<string>("new_code") is not { } code ||
                row.GetAttributeValue<int?>("new_version") is not int version ||
                row.GetAttributeValue<string>("new_rules") is not { Length: > 0 and <= 2000 } rules)
                throw ContractGap();
            using var document = JsonDocument.Parse(rules, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) ||
                status.GetString() != "confirmed" || !root.TryGetProperty("churchConfirmationRequired", out var confirmation) ||
                confirmation.ValueKind != JsonValueKind.False || !root.TryGetProperty("employeeOnly", out var employeeOnly) ||
                employeeOnly.ValueKind != JsonValueKind.True || !root.TryGetProperty("eligibilityField", out var eligibility) ||
                eligibility.GetString() != "new_isemployee" || !root.TryGetProperty("eligibilityValue", out var eligibilityValue) ||
                eligibilityValue.ValueKind != JsonValueKind.True || !root.TryGetProperty("minimumMinutes", out var minimum) ||
                !minimum.TryGetInt32(out int minimumMinutes) || !root.TryGetProperty("tracksBalance", out var tracks) ||
                tracks.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return null;
            int? threshold = null;
            if (root.TryGetProperty("secondApprovalThresholdMinutes", out var thresholdValue) &&
                thresholdValue.ValueKind != JsonValueKind.Null)
            {
                if (!thresholdValue.TryGetInt32(out int parsedThreshold)) throw ContractGap();
                threshold = parsedThreshold;
            }
            var policy = new LeaveTypePolicy(code, version, minimumMinutes, tracks.GetBoolean(), threshold);
            ValidatePolicy(policy);
            return (row.Id, policy);
        }

        private Entity? FindRequestEntity(Guid requestId)
        {
            if (requestEntities.TryGetValue(requestId, out var cached)) return cached;
            var row = ReadById(service, D365LeaveSchema.LeaveRequest, "new_leaverequestid", requestId,
                RequestColumns, cancellationToken);
            if (row is null || Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                return null;
            requestEntities[requestId] = row;
            return row;
        }

        private void UpdateDetailRows(LeaveRequestSnapshot request, LeaveRequestSnapshot old)
        {
            var oldByDate = old.Days.ToDictionary(day => day.LocalDate);
            foreach (var day in request.Days)
            {
                if (!oldByDate.TryGetValue(day.LocalDate, out var previous) || previous.Id != day.Id)
                    throw ContractGap();
                var row = detailEntities.TryGetValue(day.Id, out var cached) ? cached :
                    ReadById(service, D365LeaveSchema.LeaveDetail, "new_leavedetailid", day.Id, DetailColumns, cancellationToken)
                    ?? throw ContractGap();
                int savedMinutes = ReadInt(row, "new_minutes");
                int savedState = Choice(row, "new_detailstatus");
                if (savedMinutes == day.Minutes && savedState == DetailValid) continue;
                if (string.IsNullOrWhiteSpace(row.RowVersion)) throw ContractGap();
                var target = new Entity(D365LeaveSchema.LeaveDetail, row.Id)
                {
                    RowVersion = row.RowVersion,
                    ["new_minutes"] = day.Minutes,
                    ["new_detailstatus"] = new OptionSetValue(day.Minutes == 0 ? DetailTyphoonReturned : DetailValid)
                };
                var update = new UpdateRequest { Target = target };
                update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
                writes.Add(update);
                detailEntities[day.Id] = Merge(row, target);
            }
        }

        /// <summary>原案終關與有限附件的 UTC 保留起點共用交易。上傳的原案 CAS 使終關不會漏算新附件。</summary>
        private void StageAttachmentClosure(Guid requestId)
        {
            var query = AttachmentsByRequest(TenantId, requestId);
            DateTime closed = timeProvider.GetUtcNow().UtcDateTime;
            foreach (var row in ReadRows(query, MaximumAttachments))
            {
                if (Reference(row, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                    Reference(row, "new_leaverequestid", D365LeaveSchema.LeaveRequest) != requestId ||
                    row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || row.Contains("new_closedon"))
                    throw ContractGap();
                writes.Add(Cas(row, new Entity(row.LogicalName, row.Id) { ["new_closedon"] = closed }));
            }
        }

        private Entity CreateRequestEntity(LeaveRequestSnapshot request, Guid profileId, Guid leaveTypeId) =>
            new(D365LeaveSchema.LeaveRequest, request.Id)
            {
                ["new_name"] = $"差勤申請 {request.StartsAtLocal:yyyy-MM-dd}",
                ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                ["new_staffprofileid"] = new EntityReference(D365LeaveSchema.StaffProfile, profileId),
                ["new_deputycontactid"] = new EntityReference(D365LeaveSchema.Contact, request.DeputyContactId),
                ["new_leavetypeid"] = new EntityReference(D365LeaveSchema.LeaveType, leaveTypeId),
                ["new_requestkey"] = request.Id.ToString("N"),
                ["new_businessversion"] = D365LeaveSchema.FormatVersion(request.Version),
                ["new_timezoneid"] = request.CalendarScope.IanaTimeZoneId,
                ["new_starton"] = ToStorageUtc(request.StartsAtLocal, request.CalendarScope.IanaTimeZoneId),
                ["new_endon"] = ToStorageUtc(request.EndsAtLocal, request.CalendarScope.IanaTimeZoneId),
                ["new_startdate"] = DateOnlyValue(request.StartsAtLocal),
                ["new_enddate"] = DateOnlyValue(request.EndsAtLocal),
                ["new_minutes"] = request.TotalMinutes,
                ["new_requeststatus"] = new OptionSetValue(StatusValue(request))
            };

        private Entity CreateDetailEntity(LeaveRequestSnapshot request, LeaveRequestDay day, int status) =>
            new(D365LeaveSchema.LeaveDetail, day.Id)
            {
                ["new_name"] = day.LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                ["new_leaverequestid"] = new EntityReference(D365LeaveSchema.LeaveRequest, request.Id),
                ["new_date"] = DateOnlyValue(day.LocalDate),
                ["new_minutes"] = day.Minutes,
                ["new_detailstatus"] = new OptionSetValue(status)
            };

        /// <summary>按原事件、目的與種類建立一筆派送意圖；同次回呼的相同投影與已存在的原列皆可重播。</summary>
        private void QueueOutbox(Guid eventId, int target, int eventKind, Guid requestId, object payload)
        {
            EnsureOpen();
            if (eventId == Guid.Empty || requestId == Guid.Empty || FindRequest(requestId) is not { } request ||
                !IsRequestInScope(request))
                throw ContractGap();
            string json = JsonSerializer.Serialize(payload, OutboxJsonOptions);
            if (json.Length > 4000) throw ContractGap();
            var id = DeterministicGuid.Create("gs2.leave.outbox", TenantId, eventId, target, eventKind);
            if (stagedOutbox.TryGetValue(id, out var staged))
            {
                if (staged != (requestId, json)) throw ContractGap();
                return;
            }

            string operation = eventId.ToString("D");
            var query = new QueryExpression(D365LeaveSchema.LeaveOutbox)
            {
                ColumnSet = new ColumnSet("new_leaveoutboxid", "new_tenantid", "new_leaverequestid", "new_operationid",
                    "new_target", "new_eventkind", "new_payloadversion", "new_payload", "new_status"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, operation);
            query.Criteria.AddCondition("new_target", ConditionOperator.Equal, target);
            query.Criteria.AddCondition("new_eventkind", ConditionOperator.Equal, eventKind);
            var rows = ReadRows(query, 1);
            if (rows.Count != 0)
            {
                var saved = rows[0];
                // 核對實際回傳的範圍與鍵值，避免把不同教會或事件的派送列當作本案已完成。
                if (saved.Id != id ||
                    Reference(saved, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                    Reference(saved, "new_leaverequestid", D365LeaveSchema.LeaveRequest) != requestId ||
                    saved.GetAttributeValue<string>("new_operationid") != operation ||
                    Choice(saved, "new_target") != target || Choice(saved, "new_eventkind") != eventKind ||
                    ReadInt(saved, "new_payloadversion") != 1 || saved.GetAttributeValue<string>("new_payload") != json)
                    throw ContractGap();
                stagedOutbox.Add(id, (requestId, json));
                return;
            }
            var row = CreateOutboxRow(TenantId, requestId, eventId, target, eventKind, json);
            writes.Add(new CreateRequest { Target = row });
            stagedOutbox.Add(id, (requestId, json));
            if (target == OutboxTargetF4 && eventKind == OutboxDecision)
                pendingProjections.Add(eventId, row);
        }

        private void AddCreateOrExactReadback(string entity, Entity candidate, string[] keyFields, params object[] keyValues)
        {
            var query = new QueryExpression(entity) { ColumnSet = new ColumnSet(candidate.Attributes.Keys.ToArray()), TopCount = 2 };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            for (int index = 0; index < keyFields.Length; index++)
                query.Criteria.AddCondition(keyFields[index], ConditionOperator.Equal, keyValues[index]);
            var rows = ReadRows(query, 1);
            if (rows.Count != 0)
            {
                if (!SameAttributes(candidate, rows[0])) throw ContractGap();
                return;
            }
            writes.Add(new CreateRequest { Target = candidate });
        }

        private OrganizationRequest BuildFenceTouch(string scopeKey, CancellationToken ct)
        {
            EnsureOpen();
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression(D365LeaveSchema.LeaveScopeFence)
            {
                ColumnSet = new ColumnSet("new_leavescopefenceid", "new_tenantid", "new_scopekey", "new_touchtoken", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, TenantId);
            query.Criteria.AddCondition("new_scopekey", ConditionOperator.Equal, scopeKey);
            var rows = ReadRows(query, 1);
            var token = Guid.NewGuid().ToString("D");
            if (rows.Count == 0)
                return new CreateRequest { Target = new Entity(D365LeaveSchema.LeaveScopeFence,
                    DeterministicGuid.Create("gs2.leave.scopefence", TenantId, scopeKey))
                {
                    ["new_name"] = scopeKey,
                    ["new_tenantid"] = new EntityReference(D365LeaveSchema.Account, TenantId),
                    ["new_scopekey"] = scopeKey,
                    ["new_touchtoken"] = token
                } };
            var current = rows[0];
            if (current.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                Reference(current, "new_tenantid", D365LeaveSchema.Account) != TenantId ||
                current.GetAttributeValue<string>("new_scopekey") != scopeKey)
                throw ContractGap();
            var target = new Entity(D365LeaveSchema.LeaveScopeFence, current.Id)
            {
                RowVersion = RequiredRowVersion(current),
                ["new_touchtoken"] = token
            };
            var update = new UpdateRequest { Target = target };
            update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
            return update;
        }

        private Microsoft.Xrm.Sdk.DataCollection<Entity> ReadRows(QueryExpression query, int maximum)
        {
            EnsureOpen();
            cancellationToken.ThrowIfCancellationRequested();
            var result = service.RetrieveMultiple(query);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null || result.MoreRecords || result.Entities.Count > maximum) throw ContractGap();
            var ids = new HashSet<Guid>();
            foreach (var row in result.Entities)
                if (row is null || row.LogicalName != query.EntityName || row.Id == Guid.Empty || !ids.Add(row.Id))
                    throw ContractGap();
            return result.Entities;
        }

        private void CacheRequest(Entity entity, LeaveRequestSnapshot snapshot)
        {
            requestEntities[snapshot.Id] = entity;
            requests[snapshot.Id] = snapshot;
        }

        private void AddMonthFences(DateTime start, DateTime end)
        {
            EnsureOpen();
            if (end <= start) throw ContractGap();
            var first = new DateTime(start.Year, start.Month, 1);
            var last = new DateTime(end.AddTicks(-1).Year, end.AddTicks(-1).Month, 1);
            for (var month = first; month <= last; month = month.AddMonths(1))
                CaptureFence($"tenant-month:{month:yyyy-MM}");
        }

        private void AddMonthFence(DateTime date)
        {
            EnsureOpen();
            CaptureFence($"tenant-month:{date:yyyy-MM}");
        }

        private void AddBalanceFence(Guid contactId, string code)
        {
            EnsureOpen();
            if (contactId == Guid.Empty || !IsIdentifier(code, 64)) throw ContractGap();
            var material = Encoding.UTF8.GetBytes($"{TenantId:D}:{contactId:D}:{code}");
            CaptureFence("balance:" + Convert.ToHexStringLower(SHA256.HashData(material)));
        }

        /// <summary>先保存 fence 版本，提交只使用原快照，避免舊候選以新版本通過 CAS。</summary>
        private void CaptureFence(string scopeKey)
        {
            if (!fences.ContainsKey(scopeKey))
                fences.Add(scopeKey, BuildFenceTouch(scopeKey, cancellationToken));
        }

        private void EnsureOpen()
        {
            ObjectDisposedException.ThrowIf(completed, this);
            cancellationToken.ThrowIfCancellationRequested();
        }

        private void ClearLocalState()
        {
            writes.Clear(); fences.Clear(); requestEntities.Clear(); requests.Clear(); detailEntities.Clear();
            staffProfiles.Clear(); writtenLedgers.Clear(); stagedOutbox.Clear(); pendingProjections.Clear(); completed = true;
            service = null!;
            tenant = null!;
        }

        private static string TyphoonScopeKey(Guid tenantId) => "gs2:typhoon:" + tenantId.ToString("N");
        private static string ChurchCalendarScopeKey(Guid tenantId) => "gs2:church:" + tenantId.ToString("N");

        private static bool TryParseTyphoonSource(string value, out int affected, out long minutes)
        {
            affected = 0; minutes = 0;
            var parts = value.Split('|');
            return parts.Length == 3 && parts[0] == "gs2-typhoon-v1" &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out affected) && affected >= 0 &&
                long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) && minutes >= 0 &&
                minutes <= affected * 480L;
        }

        private static string AuditName(LeaveAuditKind kind) => kind switch
        {
            LeaveAuditKind.Submitted => "G3-4 請假送出",
            LeaveAuditKind.Decided => "G3-4 請假決定",
            LeaveAuditKind.TyphoonRegistered => "G3-4 颱風停班登記",
            LeaveAuditKind.TyphoonAdjusted => "G3-4 颱風分鐘調整",
            _ => throw ContractGap()
        };

        private static int StatusValue(LeaveRequestSnapshot request) => request.Status switch
        {
            LeaveRequestStatus.Pending when request.Stage == LeaveApprovalStage.Deputy => RequestPendingDeputy,
            LeaveRequestStatus.Pending => RequestPendingApproval,
            LeaveRequestStatus.Approved => RequestApproved,
            LeaveRequestStatus.Rejected => RequestRejected,
            _ => throw ContractGap()
        };

        private static int StageValue(LeaveApprovalStage stage) => stage switch
        {
            LeaveApprovalStage.Deputy => 100000000,
            LeaveApprovalStage.Supervisor => 100000001,
            LeaveApprovalStage.SecondApprover => 100000002,
            LeaveApprovalStage.Closed => 100000003,
            _ => throw ContractGap()
        };

        /// <summary>將 F9 Published Choice 值轉為封閉的 Core 階段，未知值一律拒絕。</summary>
        private static LeaveApprovalStage StageFromValue(int value) => value switch
        {
            100000000 => LeaveApprovalStage.Deputy,
            100000001 => LeaveApprovalStage.Supervisor,
            100000002 => LeaveApprovalStage.SecondApprover,
            100000003 => LeaveApprovalStage.Closed,
            _ => throw ContractGap()
        };

        private static void ValidateRequest(LeaveRequestSnapshot request)
        {
            if (request is null || request.Id == Guid.Empty || request.TenantId == Guid.Empty ||
                request.ApplicantContactId == Guid.Empty || request.DeputyContactId == Guid.Empty ||
                request.Version <= 0 || request.Days is null || request.Days.Count > LeaveCalculator.MaximumRequestDays)
                throw ContractGap();
        }

        private static string RequiredRowVersion(Entity row) =>
            row.RowVersion is { Length: > 0 and <= 40 } version ? version : throw ContractGap();

        private static Entity Merge(Entity original, Entity patch)
        {
            var merged = new Entity(original.LogicalName, original.Id) { RowVersion = original.RowVersion };
            foreach (var pair in original.Attributes) merged[pair.Key] = pair.Value;
            foreach (var pair in patch.Attributes) merged[pair.Key] = pair.Value;
            return merged;
        }

        private static bool SameAttributes(Entity expected, Entity actual) => expected.LogicalName == actual.LogicalName &&
            expected.Id == actual.Id && expected.Attributes.All(pair => actual.Attributes.TryGetValue(pair.Key, out var value) &&
                Equals(pair.Value, value));

        private static int ReadInt(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) && value is int number
            ? number : throw ContractGap();

        internal static int Choice(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) &&
            value is OptionSetValue option ? option.Value : throw ContractGap();

        internal static Guid Reference(Entity row, string name, string logicalName) => row.Attributes.TryGetValue(name, out var value) &&
            value is EntityReference reference && reference.LogicalName == logicalName && reference.Id != Guid.Empty
                ? reference.Id : throw ContractGap();

        internal static Guid? OptionalReference(Entity row, string name, string logicalName)
        {
            if (!row.Attributes.TryGetValue(name, out var value) || value is null) return null;
            return value is EntityReference reference && reference.LogicalName == logicalName && reference.Id != Guid.Empty
                ? reference.Id : throw ContractGap();
        }

        private static DateTime ReadDateOnly(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) &&
            value is DateTime date && date.Kind != DateTimeKind.Local && date.TimeOfDay == TimeSpan.Zero
                ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : throw ContractGap();

        internal static DateTime ReadUtc(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) &&
            value is DateTime date && date.Kind != DateTimeKind.Local
                ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : throw ContractGap();

        /// <summary>用原教會時區產生 UserLocal 欄的 UTC；夏令時間無法唯一對映時拒絕。</summary>
        private static DateTime ToStorageUtc(DateTime value, string zoneId)
        {
            if (value.Kind != DateTimeKind.Unspecified || !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ||
                zone.IsAmbiguousTime(value) || zone.IsInvalidTime(value))
                throw ContractGap();
            return TimeZoneInfo.ConvertTimeToUtc(value, zone);
        }

        private static DateTime DateOnlyValue(DateTime value) => DateTime.SpecifyKind(value.Date, DateTimeKind.Unspecified);

        private static readonly JsonSerializerOptions OutboxJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private static (DateTime startsOn, DateTime endsOn) DateRange(LeaveRequestSnapshot request) =>
            (request.StartsAtLocal.Date, request.EndsAtLocal.AddTicks(-1).Date);
    }

    /// <summary>嚴格解析 new_workschedule.new_pattern；不接受未知欄位、重複 weekday 或超界班段。</summary>
    private sealed class LeaveWorkSchedulePattern
    {
        internal required Dictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> OrdinaryWeek { get; init; }
        internal required bool FollowsNationalMakeUp { get; init; }
        internal required IReadOnlyList<LeaveWorkPeriod> MakeUpPeriods { get; init; }

        internal static LeaveWorkSchedulePattern Parse(string json)
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                version.GetInt32() != 1 || !root.TryGetProperty("week", out var week) || week.ValueKind != JsonValueKind.Array ||
                week.GetArrayLength() != 7 || !root.TryGetProperty("followsNationalMakeUp", out var follows) ||
                follows.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw ContractGap();
            var ordinary = new Dictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>>();
            foreach (var item in week.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("day", out var dayValue) ||
                    !dayValue.TryGetInt32(out int dayNumber) || dayNumber is < 0 or > 6 ||
                    !item.TryGetProperty("periods", out var periodsValue) || periodsValue.ValueKind != JsonValueKind.Array ||
                    periodsValue.GetArrayLength() > 4)
                    throw ContractGap();
                var periods = periodsValue.EnumerateArray().Select(ParsePeriod).ToArray();
                if (!ordinary.TryAdd((DayOfWeek)dayNumber, Array.AsReadOnly(periods))) throw ContractGap();
            }
            var makeUp = root.TryGetProperty("makeUpPeriods", out var makeUpValue) && makeUpValue.ValueKind == JsonValueKind.Array
                ? makeUpValue.EnumerateArray().Select(ParsePeriod).ToArray() : Array.Empty<LeaveWorkPeriod>();
            if (follows.GetBoolean() && makeUp.Length == 0) throw ContractGap();
            return new LeaveWorkSchedulePattern
            {
                OrdinaryWeek = ordinary,
                FollowsNationalMakeUp = follows.GetBoolean(),
                MakeUpPeriods = Array.AsReadOnly(makeUp)
            };
        }

        private static LeaveWorkPeriod ParsePeriod(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("start", out var start) ||
                !value.TryGetProperty("end", out var end) ||
                !TimeSpan.TryParseExact(start.GetString(), "hh\\:mm", CultureInfo.InvariantCulture, out var startTime) ||
                !TimeSpan.TryParseExact(end.GetString(), "hh\\:mm", CultureInfo.InvariantCulture, out var endTime) ||
                startTime < TimeSpan.Zero || endTime > TimeSpan.FromDays(1) || endTime <= startTime ||
                startTime.Ticks % TimeSpan.TicksPerMinute != 0 || endTime.Ticks % TimeSpan.TicksPerMinute != 0)
                throw ContractGap();
            return new LeaveWorkPeriod(startTime, endTime);
        }
    }
}
