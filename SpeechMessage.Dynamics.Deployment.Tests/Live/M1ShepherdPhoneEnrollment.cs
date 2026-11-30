/*
檔案整體說明
目的與定位：M1 第二支手機兌換本輪 F12 邀請後，為雙租戶手機推播與隔離反例準備已核身的收件範圍。
主要流程：只接固定測試組織和 T01，重驗 c001／c002 正式清冊與即時分配，由當輪的已兌換邀請、同一受控時窗內建立的新會友、原 member 角色及唯一指派交叉核對 c002。c001 必須仍接回原清冊會友與核定手機 1，兩邊不能共用接收者或正式主鍵。
使用邊界與維護：只供持測試資源鎖的 M1 組合流程。邀請正式 ID 與本輪起點須由受控邀請步驟保全，不接受使用者輸入作授權。第二支手機的 LINE 身分僅在當次記憶體供後續送出，不落檔、不列印；本檔不讀邀請雜湊或憑據，不送 LINE、不寫 D365。
收據流程：外層只傳 F12 Create 同一次回傳的正式邀請 ID。先獨立讀回 c002 活動配發、原 member 及未兌換時窗，再原子保存測試批次、組織、租戶、邀請正式鍵與時間；後段讀回同一 ID、建立及到期時間。收據不持有邀請憑證、QR、LINE 身分或 SDK 資源，不是後續授權本身。讀檔超限、重複欄位、跨輪或變更時間都不交付發送範圍。
資源與驗證：只持一個短期唯讀租約，取消或失敗不回部分結果；SDK 傳輸期限由呼叫端核定 connector 提供，呼叫返回後才 Dispose。回傳範圍不能取代 F5 送出時的會員及測試租戶核對。離線案例用合成 SDK 驗邀請時窗、舊會友、範圍、重複列與角色，不作為實機或手機結果。
*/
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定接受同輪 M1 的兩筆 F12 測試教會；無背景工作、組態變更或輸出秘密的路徑。</summary>
internal static class M1ShepherdPhoneEnrollment
{
    private const string Organization = "goodshepherd20";
    private const string Product = F5PushLiveRecordProof.Product;
    private const string Channel = F5PushLiveRecordProof.Channel;
    private const int NoChoice = 100000000;
    /// <summary>只解析此測試流程的七個證據欄位，不接受舊格式、額外資料或拼字模糊匹配。</summary>
    private static readonly JsonSerializerOptions ReceiptJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// 手機操作前取得一個短命唯讀租約，以同一次 F12 回傳的邀請正式 ID 查證 c002 原 member、分配與未使用狀態。
    /// 僅在完整核對及租約釋放後發布不覆寫收據，外層持有 D365 鎖、負責後續交付私密邀請。
    /// </summary>
    internal static string CaptureIssuedInvite(string evidenceRoot, string tenantRoot, OrganizationDefinition target,
        Guid run, Guid organization, Guid invitation, DateTimeOffset opened, DateTimeOffset now,
        IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        var name = ReceiptName(evidenceRoot, run);
        RequireScope(tenantRoot, target, organization, invitation, opened, now);
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(evidenceRoot, name));
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantRoot, "test-tenants"));
        var second = ReadConfirmed(tenantRoot, "c002");
        if (second.Records.Any(row => row.EntityLogicalName == "contact"))
            throw Rejected();

        InviteEvidence invite;
        using (var lease = connector.Connect(Organization))
        {
            var service = new ReadOnlyOrganizationService(lease.Service);
            VerifyOrganization(service, target, organization, ct);
            var tenants = new TestTenantService(service, Organization, Product, tenantRoot);
            RequireActiveAllocation(service, tenants, second, "c002", ct);
            invite = ReadInvite(service, second, invitation, opened, now, consumeExpected: false, ct);
        }
        ct.ThrowIfCancellationRequested();
        return SchemaFiles.WriteNew(evidenceRoot, name,
            new InviteReceipt(run, organization, second.TenantId, invitation, opened, invite.Created, invite.Expires));
    }

    /// <summary>
    /// 讀同輪封存收據後重新以唯讀 SDK 查證。收據不單獨授權，租戶正式鍵、同一邀請時窗與第二手機會員仍須與即時資料一致。
    /// </summary>
    internal static Scope ReadFromReceipt(string evidenceRoot, string tenantRoot, OrganizationDefinition target, Guid run,
        Guid organization, DateTimeOffset now, string firstPhone, IOrganizationConnector connector, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(evidenceRoot, ReceiptName(evidenceRoot, run));
        SchemaDeploymentCli.EnsureNoLinks(path);
        InviteReceipt receipt;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 1024) throw Rejected();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            receipt = json.RootElement.Deserialize<InviteReceipt>(ReceiptJson) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            // 結構拒絕是預期的 fail-closed，解析器例外可能攜帶夾入的欄位名稱，不轉回證據輸出。
            throw Rejected();
        }
        if (receipt.Run != run || receipt.Organization != organization || receipt.Tenant == Guid.Empty ||
            receipt.Created.Offset != TimeSpan.Zero || receipt.Expires.Offset != TimeSpan.Zero ||
            receipt.Created < receipt.Opened || receipt.Created > now || receipt.Expires <= receipt.Created ||
            receipt.Expires - receipt.Created > TimeSpan.FromMinutes(30))
            throw Rejected();
        return ReadCore(tenantRoot, target, organization, receipt.Invitation, receipt.Opened, now, firstPhone, connector, receipt, ct);
    }

    /// <summary>
    /// 在同一唯讀租約內驗正確組織、分配、原管理會友，以及已兌換邀請及會員指派。
    /// 借入本輪 UTC 時窗與核定手機 1；角色、第二接收人及租戶資料全部由查詢讀回。
    /// </summary>
    internal static Scope Read(string tenantRoot, OrganizationDefinition target, Guid organization, Guid invitation,
        DateTimeOffset opened, DateTimeOffset now, string firstPhone, IOrganizationConnector connector, CancellationToken ct) =>
        ReadCore(tenantRoot, target, organization, invitation, opened, now, firstPhone, connector, null, ct);

    /// <summary>執行同一份配發與會員契約；有收據時另核對原測試租戶及不可漂移的邀請時間。</summary>
    private static Scope ReadCore(string tenantRoot, OrganizationDefinition target, Guid organization, Guid invitation,
        DateTimeOffset opened, DateTimeOffset now, string firstPhone, IOrganizationConnector connector,
        InviteReceipt? receipt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        RequireScope(tenantRoot, target, organization, invitation, opened, now);
        if (!IsLineId(firstPhone)) throw Rejected();

        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantRoot, "test-tenants"));
        var first = ReadConfirmed(tenantRoot, "c001");
        var second = ReadConfirmed(tenantRoot, "c002");
        var originalContact = first.Records.Where(row => row.EntityLogicalName == "contact").Take(2).ToArray();
        if (first.TenantId == second.TenantId || originalContact.Length != 1 ||
            (receipt is not null && receipt.Tenant != second.TenantId) ||
            second.Records.Any(row => row.EntityLogicalName == "contact"))
            throw Rejected();

        using var lease = connector.Connect(Organization);
        var service = new ReadOnlyOrganizationService(lease.Service);
        VerifyOrganization(service, target, organization, ct);

        var tenants = new TestTenantService(service, Organization, Product, tenantRoot);
        RequireActiveAllocation(service, tenants, first, "c001", ct);
        RequireActiveAllocation(service, tenants, second, "c002", ct);
        var invite = ReadInvite(service, second, invitation, opened, now, consumeExpected: true, ct);
        if (invite.Used is not { } used ||
            (receipt is not null && (invite.Created != receipt.Created || invite.Expires != receipt.Expires)))
            throw Rejected();
        var role = invite.Role;

        var firstContact = ReadUniqueContact(service, first.TenantId, ct);
        var secondContact = ReadUniqueContact(service, second.TenantId, ct);
        if (firstContact.Id != originalContact[0].Id || firstContact.Id == secondContact.Id ||
            firstContact.GetAttributeValue<string>("new_lineid") != firstPhone ||
            !ReadUtc(secondContact, "createdon", out var joined) || joined < used || joined > now ||
            secondContact.GetAttributeValue<string>("new_lineid") is not { } secondPhone ||
            !IsLineId(secondPhone) || secondPhone == firstPhone)
            throw Rejected();

        var assignment = new QueryExpression("new_roleassignment")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_roleassignmentid", "new_contactid", "new_roleid", "statecode")
        };
        assignment.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, secondContact.Id);
        assignment.Criteria.AddCondition("new_roleid", ConditionOperator.Equal, role);
        var bound = RequireSingle(service, assignment, "new_roleassignmentid", ct);
        if (!Lookup(bound, "new_contactid", "contact", secondContact.Id) ||
            !Lookup(bound, "new_roleid", "new_role", role) || !Choice(bound, "statecode", 0))
            throw Rejected();
        return new(first.TenantId, second.TenantId, secondPhone);
    }

    /// <summary>只用配發好的本輪正式 ID、核定測試端點與有界 UTC 時窗；先驗輸入再取得任何 SDK 資源。</summary>
    private static void RequireScope(string tenantRoot, OrganizationDefinition target, Guid organization, Guid invitation,
        DateTimeOffset opened, DateTimeOffset now)
    {
        if (!Path.IsPathFullyQualified(tenantRoot) ||
            target is not { Name: Organization, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
            organization == Guid.Empty || invitation == Guid.Empty ||
            opened.Offset != TimeSpan.Zero || now.Offset != TimeSpan.Zero || now <= opened || now - opened > TimeSpan.FromHours(1))
            throw Rejected();
    }

    /// <summary>獨立核對本次借用服務的正式組織名及 WhoAmI，同一租約不得改成其他組織。</summary>
    private static void VerifyOrganization(ReadOnlyOrganizationService service, OrganizationDefinition target,
        Guid organization, CancellationToken ct)
    {
        ProductionGuard.VerifyServer(service, target, ct);
        var identity = service.Execute(new WhoAmIRequest());
        ct.ThrowIfCancellationRequested();
        if (identity is not WhoAmIResponse who || who.OrganizationId != organization || who.UserId == Guid.Empty)
            throw Rejected();
    }

    /// <summary>以外層持有的本輪 GUID 產生唯一固定檔名，不接受 request 傳路徑片段或覆寫他輪。</summary>
    private static string ReceiptName(string evidenceRoot, Guid run)
    {
        if (!Path.IsPathFullyQualified(evidenceRoot) || run == Guid.Empty) throw Rejected();
        return run.ToString("N") + ".c002-invite.json";
    }

    /// <summary>只認 F12 建立已獲確認的正式主鍵；不以空讀、未知提交或顯示名稱補值。</summary>
    private static TestTenantManifest ReadConfirmed(string root, string code)
    {
        var manifest = TestTenantManifest.Load(root, Organization, code);
        return manifest.Product == Product && manifest.CreationOutcome == TestTenantCreationOutcome.Confirmed
            ? manifest : throw Rejected();
    }

    /// <summary>另外驗當下帳戶啟用與正式主鍵，T01 名額及產品範圍則交 F12 既有權威流程。</summary>
    private static void RequireActiveAllocation(ReadOnlyOrganizationService service, TestTenantService tenants,
        TestTenantManifest manifest, string code, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("account", manifest.TenantId, new ColumnSet("accountid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (!Identity(row, "account", "accountid", manifest.TenantId) || !Choice(row, "statecode", 0) ||
            tenants.ReadChannelKey(code, ct) != Channel)
            throw Rejected();
    }

    /// <summary>公開私密邀請前只接受未使用，在手機操作後只接受同輪且有時間證據的兌換；兩段都驗原 F12 member。</summary>
    private static InviteEvidence ReadInvite(ReadOnlyOrganizationService service, TestTenantManifest second,
        Guid invitation, DateTimeOffset opened, DateTimeOffset now, bool consumeExpected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var invite = service.Retrieve("new_testinvite", invitation,
            new ColumnSet("new_testinviteid", "new_tenant", "new_role", "createdon", "new_usedon", "new_expireson"));
        ct.ThrowIfCancellationRequested();
        if (!Identity(invite, "new_testinvite", "new_testinviteid", invitation) ||
            !Lookup(invite, "new_tenant", "account", second.TenantId) ||
            invite.GetAttributeValue<EntityReference>("new_role") is not
                { LogicalName: "new_role", KeyAttributes.Count: 0 } role ||
            !second.Records.Any(row => row.EntityLogicalName == "new_role" && row.Id == role.Id) ||
            !ReadUtc(invite, "createdon", out var created) ||
            !ReadUtc(invite, "new_expireson", out var expires) ||
            created < opened || created > now || expires <= created || expires - created > TimeSpan.FromMinutes(30))
            throw Rejected();
        DateTimeOffset? used = null;
        if (consumeExpected)
        {
            if (!ReadUtc(invite, "new_usedon", out var usedAt) || usedAt < created || usedAt > now || usedAt >= expires)
                throw Rejected();
            used = usedAt;
        }
        else if (now >= expires || (invite.Attributes.TryGetValue("new_usedon", out var actual) && actual is not null))
            throw Rejected();

        var row = service.Retrieve("new_role", role.Id,
            new ColumnSet("new_roleid", "new_code", "new_tenantid", "new_isadmin", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (!Identity(row, "new_role", "new_roleid", role.Id) || row.GetAttributeValue<string>("new_code") != "member" ||
            !Lookup(row, "new_tenantid", "account", second.TenantId) ||
            !Choice(row, "new_isadmin", NoChoice) || !Choice(row, "statecode", 0))
            throw Rejected();
        return new(role.Id, created, expires, used);
    }

    /// <summary>短期原邀請證據，不持有 Entity、LINE 用戶資訊或私密邀請資料。</summary>
    private sealed record InviteEvidence(Guid Role, DateTimeOffset Created, DateTimeOffset Expires, DateTimeOffset? Used);

    /// <summary>JSON 封存資料只含批次與正式鍵、UTC 時窗；由當輪單次產生，無任何憑證或租約。</summary>
    private sealed record InviteReceipt(Guid Run, Guid Organization, Guid Tenant, Guid Invitation,
        DateTimeOffset Opened, DateTimeOffset Created, DateTimeOffset Expires);

    /// <summary>精確租戶中只可存在一筆已帶 LINE 身分的測試會友；重複、停用或跨租戶列一律拒絕。</summary>
    private static Entity ReadUniqueContact(ReadOnlyOrganizationService service, Guid tenant, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = 2, ColumnSet = new ColumnSet("contactid", "new_lineid", "parentcustomerid", "statecode", "createdon")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.NotNull);
        var row = RequireSingle(service, query, "contactid", ct);
        if (!Lookup(row, "parentcustomerid", "account", tenant) || !Choice(row, "statecode", 0))
            throw Rejected();
        return row;
    }

    /// <summary>只接受一筆且不分頁，正式 ID 欄必須與 SDK 身分全等，不接受重複後取第一筆。</summary>
    private static Entity RequireSingle(ReadOnlyOrganizationService service, QueryExpression query, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
            rows.Entities[0] is not { } row || !Identity(row, query.EntityName, key, row.Id))
            throw Rejected();
        return row;
    }

    /// <summary>固定 SDK 邏輯名、正式主鍵及主鍵欄都要一致且非空。</summary>
    private static bool Identity(Entity? row, string entity, string key, Guid id) =>
        id != Guid.Empty && row is not null && row.LogicalName == entity &&
        row.Id == id && row.GetAttributeValue<Guid>(key) == id;

    /// <summary>只認 lookup 正式鍵，不接受替代鍵或顯示值作連結。</summary>
    private static bool Lookup(Entity row, string field, string entity, Guid id) =>
        id != Guid.Empty && row.GetAttributeValue<EntityReference>(field) is { KeyAttributes.Count: 0 } reference &&
        reference.LogicalName == entity && reference.Id == id;

    /// <summary>欄位缺失及非 SDK choice 都不視為零。</summary>
    private static bool Choice(Entity row, string field, int value) =>
        row.GetAttributeValue<OptionSetValue>(field)?.Value == value;

    /// <summary>D365 UTC 欄可能沒有 Kind，兩種 UTC 投影等價；拒絕 Local，不經工作站時區換算。</summary>
    private static bool ReadUtc(Entity row, string field, out DateTimeOffset value)
    {
        value = default;
        if (!row.Attributes.TryGetValue(field, out var raw) || raw is not DateTime date || date.Kind == DateTimeKind.Local)
            return false;
        value = new(DateTime.SpecifyKind(date, DateTimeKind.Utc));
        return true;
    }

    /// <summary>比對固定 LINE 身分形狀，不在錯誤訊息中回顯。</summary>
    private static bool IsLineId(string? value) =>
        value is { Length: 33 } && value[0] == 'U' && value.Skip(1).All(char.IsAsciiHexDigitLower);

    /// <summary>對外只提供固定失敗分類。</summary>
    private static InvalidDataException Rejected() => new("M1 Shepherd phone enrollment scope is incomplete.");

    /// <summary>僅供同一回合當下 Send 使用的唯讀範圍；不公開屬性供預設序列化，也不借出 SDK 物件。</summary>
    internal sealed class Scope
    {
        /// <summary>只由完整 SDK 核對流程組合。不建立背景工作、共享狀態或診斷輸出。</summary>
        internal Scope(Guid first, Guid second, string recipient) =>
            (FirstTenant, SecondTenant, SecondRecipient) = (first, second, recipient);

        /// <summary>c001 原已確認 F12 正式鍵。</summary>
        internal Guid FirstTenant { get; }
        /// <summary>已兌換邀請的 c002 正式鍵。</summary>
        internal Guid SecondTenant { get; }
        /// <summary>只在當輪短暫供 F5 發送者；禁止保存或輸出。</summary>
        internal string SecondRecipient { get; }
        /// <summary>診斷固定遮蔽整個範圍，不暴露接收者或正式列。</summary>
        public override string ToString() => "M1 Shepherd phone scope (redacted)";
    }
}
