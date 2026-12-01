/*
檔案整體說明
目的與定位：M1 私密邀請的簽發與獨立讀回接線，只處理測試乙教會。
主要流程：外層先完成機器驗收、核對 T01 並持有資源鎖。此入口重用 F12 簽發，將同次返回的正式主鍵交給手機驗收收據。
使用邊界與維護：只有讀回同一邀請才能交付私密結果；只記使用獨立未保存亂數混合的 SHA-256，不複製服務端可供短碼猜測的雜湊，不將原始碼、手機、QR 或 LINE 使用者資料寫入證據。未知結果保留一次性意圖。
資源與驗證：SDK 簽發與獨立唯讀各由單一短期租約擁有，完全釋放後才進下一階段；以合成環境驗證精確身分、重入及讀回故障。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定 M1 手機階段的發行流程，借用可信組合入口的測試連線。</summary>
internal static class M1ShepherdPhoneInvite
{
    private const string Organization = "goodshepherd20";
    private const string Product = F5PushLiveRecordProof.Product;
    private const string Channel = F5PushLiveRecordProof.Channel;
    private const string Code = "c002";

    /// <summary>
    /// 重用同一次 F12 簽發結果。只接受已核定測試端點及 F12 清冊，先排除未到期的原邀請，
    /// 再保存本輪意圖。保存實際 Create 主鍵後釋放寫入租約，以獨立期限讀回再交付私密結果。
    /// 呼叫端需持資源鎖與已通過機器驗收，只將回傳交給同輪的本機私密交付。
    /// </summary>
    internal static TestInviteResult Issue(string evidenceRoot, string tenantRoot, OrganizationDefinition target, Guid run,
        Guid organization, IOrganizationConnector connector, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(clock);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(evidenceRoot) || !Path.IsPathFullyQualified(tenantRoot) ||
            target is not { Name: Organization, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
            run == Guid.Empty || organization == Guid.Empty)
            throw Rejected();

        var key = run.ToString("N");
        var intentName = key + ".c002-invite-intent.json";
        var createdName = key + ".c002-invite-created.json";
        RequireUnused(Path.Combine(evidenceRoot, intentName));
        RequireUnused(Path.Combine(evidenceRoot, createdName));
        RequireUnused(Path.Combine(evidenceRoot, key + ".c002-invite.json"));
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantRoot, "test-tenants"));
        var manifest = TestTenantManifest.Load(tenantRoot, Organization, Code);
        if (manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed || manifest.Product != Product ||
            manifest.Records.Any(row => row.EntityLogicalName == "contact"))
            throw Rejected();

        var started = clock.GetUtcNow().ToUniversalTime();
        // Dataverse 的 createdon 可投影至整秒。只放寬到同一秒的開頭，後續仍以同次 Create 原 ID 鎖定。
        var opened = new DateTimeOffset(started.Ticks - started.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        TestInviteResult result;
        using (var lease = connector.Connect(Organization))
        {
            var readOnly = new ReadOnlyOrganizationService(lease.Service);
            ProductionGuard.VerifyServer(readOnly, target, ct);
            var identity = readOnly.Execute(new WhoAmIRequest());
            ct.ThrowIfCancellationRequested();
            if (identity is not WhoAmIResponse who || who.OrganizationId != organization || who.UserId == Guid.Empty ||
                new TestTenantService(readOnly, Organization, Product, tenantRoot).ReadChannelKey(Code, ct) != Channel)
                throw Rejected();
            RequireNoActiveInvite(readOnly, manifest.TenantId, started, ct);

            var intent = new IssueIntent(run, organization, manifest.TenantId, opened);
            _ = SchemaFiles.WriteNew(evidenceRoot, intentName, intent);
            ct.ThrowIfCancellationRequested();
            result = new TestInviteService(lease.Service, Organization, Product, clock, Channel)
                .CreateM1Code(manifest.TenantId, run, ct);
            // 成功回應先保全精確 ID，即使稍後 Dispose、讀回或 caller 取消也不把已提交當作可重送。
            _ = SchemaFiles.WriteNew(evidenceRoot, createdName, new IssueCreated(intent, result.InviteId, result.ExpiresAt, EvidenceCodeSha256(result.Token)));
        }

        using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _ = M1ShepherdPhoneEnrollment.CaptureIssuedInvite(evidenceRoot, tenantRoot, target, run, organization,
            result.InviteId, opened, clock.GetUtcNow().ToUniversalTime(), connector, readDeadline.Token);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// 證據只發佈 SHA-256，不複製 Dataverse 驗證雜湊；獨立 256-bit 隨機盲化值只活於此堆疊，
    /// 和原碼 bytes 一起清零，不對外或落檔，避免證據成為有效期間的離線驗證器。
    /// </summary>
    private static string EvidenceCodeSha256(string code)
    {
        if (!TestInviteService.IsM1Code(code)) throw Rejected();
        Span<byte> input = stackalloc byte[40];
        try
        {
            RandomNumberGenerator.Fill(input[..32]);
            _ = System.Text.Encoding.ASCII.GetBytes(code, input[32..]);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        finally { CryptographicOperations.ZeroMemory(input); }
    }

    /// <summary>唯讀查 c002 未用且尚未過期的列。只需知道是否存在，完全不取憑證、雜湊或他租戶資料。</summary>
    private static void RequireNoActiveInvite(ReadOnlyOrganizationService service, Guid tenant, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_testinvite") { ColumnSet = new ColumnSet("new_testinviteid"), TopCount = 1 };
        query.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_usedon", ConditionOperator.Null);
        query.Criteria.AddCondition("new_expireson", ConditionOperator.GreaterThan, now.UtcDateTime);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
    }

    /// <summary>既有回合證據要求對帳，唯查無檔案或目錄才可開始，不覆寫、不追蹤連結。</summary>
    private static void RequireUnused(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("M1 invitation evidence already exists.");
    }

    /// <summary>固定拒絕訊息不含原資料；外層在租約釋放後處理實際系統故障。</summary>
    private static InvalidDataException Rejected() => new("M1 invitation scope or existing state is unconfirmed.");

    /// <summary>原子寫前證據，僅有本輪、測試組織與正式租戶鍵和時間。</summary>
    private sealed record IssueIntent(Guid Run, Guid Organization, Guid Tenant, DateTimeOffset Opened);

    /// <summary>只保全同次正式 Create 主鍵及時間供獨立對帳，不保留私密交付值。</summary>
    private sealed record IssueCreated(IssueIntent Intent, Guid Invitation, DateTimeOffset Expires, string BlindedCodeSha256);
}
