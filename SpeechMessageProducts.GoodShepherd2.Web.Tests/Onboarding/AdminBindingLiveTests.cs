/*
 * 檔案整體說明
D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
 * 目的與定位：01A G1-5 的 AdminBinding_D365Readback，查核受控簽章兌換後保存的管理員綁定。
 * 主要流程：使用原 F12 清冊及同輪簽章事件回執的正式識別，持 D365、LINE 協作鎖，先確認測試組織
 * 與 CX-017 已發布的 Contact 資料表與綁定欄位稽核、欄位長度和 Active 鍵。結構契約通過後才讀本次邀請、F3 名額、Contact、有效 F8 指派與唯一原事件稽核。
 * 使用邊界與維護：限 goodshepherd20 及 g101–g199。邀請明碼、簽章、銀行資料及頻道憑證不讀取。
 * LINE 主體只在當次 SDK 租約用於比對綁定鍵及同教會唯一性，不可輸出。輸出只含驗收結果及固定錯誤階段。
 * 資源與驗證：同步 SDK 完成才歸還租約，呼叫前後檢查取消，再反序釋放 DI、組態及鎖把手。
 * 呼叫端持有運作、簽章事件與精確清理的原清冊。本檔只讀回，離線測試用嚴格 SDK 替身注入錯配與重複。
 */
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證簽章模擬送達已部署產品之後的權威資料。執行端另保存原事件及 F12 清理證據。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-5")]
public sealed class AdminBindingLiveTests(ITestOutputHelper output)
{
    /// <summary>先驗發布的結構，再核對同教會同 Channel 的原邀請、唯一 Contact、當輪管理員角色與原事件稽核。</summary>
    [Fact]
    public async Task AdminBinding_D365Readback()
    {
        const string prefix = "GS2_G1_5_BINDING_";
        var end = DateTime.UtcNow;
        if (!DateTime.TryParseExact(Environment.GetEnvironmentVariable(prefix + "STARTED_UTC"),
                "yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start) ||
            Environment.GetEnvironmentVariable(prefix + "F12_CODE") is not { } code ||
            Environment.GetEnvironmentVariable(prefix + "SUBJECT_DIGEST") is not { } digest ||
            Environment.GetEnvironmentVariable(prefix + "BINDING_KEY") is not { } expectedBinding)
            throw new InvalidOperationException("The coordinated G1-5 test round is incomplete.");

        var probe = new AdminBindingReadback(code, RequireId(prefix + "ACCOUNT"), RequireId(prefix + "CHANNEL"),
            RequireId(prefix + "INVITE"), RequireId(prefix + "CONTACT"), RequireId(prefix + "OPERATION"), digest, expectedBinding, start, end);
        string locks = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "locks");
        using var d365Lock = G1ApplicationLiveLock.OpenD365("G1-5");
        using var lineLock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-line.lock"), "G1-5");
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        bool accepted;
        try
        {
            accepted = GoodShepherd2SchedulingCrmLease.Execute(
                services.GetRequiredService<IDataverseConnectionManager>(), D365TenantApplicationAccountLookup.TestOrganizationId,
                service => AdminBindingReadback.PublishedBindingContractIsReady(service, deadline.Token) &&
                    probe.Matches(service, deadline.Token), deadline.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // SDK 例外可能含資料列內容，只輸出固定測試邊界與例外型別。
            throw new InvalidOperationException("G1-5 binding readback failed (" + exception.GetType().Name + ").");
        }

        Assert.True(accepted, "G1-5 did not confirm the published binding key, audited field, coordinated redemption, role, and unique audit.");
        output.WriteLine("G1-5 goodshepherd20: coordinated administrator invitation, unique Contact, one active role assignment, and one original-event audit.");
    }

    /// <summary>解析受限測試交接中的正式主鍵，錯誤時只回固定訊息。</summary>
    private static Guid RequireId(string key) =>
        Guid.TryParseExact(Environment.GetEnvironmentVariable(key), "D", out var value) && value != Guid.Empty
            ? value : throw new InvalidOperationException("A coordinated G1-5 record identity is missing.");
}

/// <summary>用已驗組織租約唯讀核對本輪的正式角色及原兌換結果。所有讀回資料只存活於本次作業。</summary>
internal sealed class AdminBindingReadback
{
    private const string Product = "GoodShepherd2";
    private const string BindingColumn = "new_gs2linebindingkey";
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");
    private readonly string code;
    private readonly Guid account;
    private readonly Guid channel;
    private readonly Guid invite;
    private readonly Guid contact;
    private readonly Guid operation;
    private readonly string digest;
    private readonly string expectedBinding;
    private readonly DateTime start;
    private readonly DateTime end;

    /// <summary>保存本輪正式識別與事件摘要。線別以 F12 範圍先拒絕，再由組織租約驗實際資料。</summary>
    internal AdminBindingReadback(string code, Guid account, Guid channel, Guid invite, Guid contact,
        Guid operation, string digest, string expectedBinding, DateTime start, DateTime end)
    {
        if (code.Length != 4 || !code.StartsWith("g1", StringComparison.Ordinal) || code == "g100" ||
            !char.IsAsciiDigit(code[2]) || !char.IsAsciiDigit(code[3]) ||
            account == Guid.Empty || channel == Guid.Empty || invite == Guid.Empty || contact == Guid.Empty || operation == Guid.Empty ||
            !IsDigest(digest) || !IsDigest(expectedBinding) ||
            start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc || start >= end)
            throw new InvalidOperationException("The G1-5 test handoff is invalid.");

        this.code = code;
        this.account = account;
        this.channel = channel;
        this.invite = invite;
        this.contact = contact;
        this.operation = operation;
        this.digest = digest;
        this.expectedBinding = expectedBinding;
        this.start = start;
        this.end = end;
    }

    /// <summary>
    /// CR-A-007 接受已發布、啟用稽核的 Contact，以及單欄 Active 鍵與長度為 64 且已啟用稽核的對應字串欄位。
    /// 先驗索引再查單一欄位，結構缺失時停止驗收。同步 SDK 呼叫前後檢查取消，租約仍由呼叫端負責歸還。
    /// </summary>
    internal static bool PublishedBindingContractIsReady(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = sdk.Execute(new RetrieveEntityRequest
        {
            // D365 9.1 單取 Entity 未必帶回替代鍵。與發碼端同取 Attributes，仍須獨立驗稽核及鍵狀態。
            LogicalName = "contact", EntityFilters = EntityFilters.Entity | EntityFilters.Attributes, RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (response?.EntityMetadata is not { LogicalName: "contact", IsAuditEnabled.Value: true, Keys: { } keys } ||
            keys.Where(key => key.LogicalName == "new_ak_gs2linebinding").ToArray() is not [var binding] ||
            binding.EntityKeyIndexStatus != EntityKeyIndexStatus.Active ||
            binding.KeyAttributes is not [BindingColumn])
            return false;

        var field = sdk.Execute(new RetrieveAttributeRequest
        {
            EntityLogicalName = "contact", LogicalName = BindingColumn, RetrieveAsIfPublished = false
        }) as RetrieveAttributeResponse;
        ct.ThrowIfCancellationRequested();
        return field?.AttributeMetadata is StringAttributeMetadata
        {
            LogicalName: BindingColumn, MaxLength: 64, IsAuditEnabled.Value: true
        };
    }

    /// <summary>驗證本輪原邀請、配發、Contact 及唯一有效管理員指派後，依同輪教會與原事件查唯一稽核。</summary>
    internal bool Matches(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = sdk.Retrieve("account", account, new ColumnSet("new_tenantcode", "new_product", "new_istenant",
            "new_istesttenant", "statecode", "new_channelslot"));
        ct.ThrowIfCancellationRequested();
        if (!IsRow(church, "account", account) || church.GetAttributeValue<string>("new_tenantcode") != code ||
            church.GetAttributeValue<string>("new_product") != Product || Choice(church, "statecode") != 0 ||
            Choice(church, "new_istenant") != 100000001 || Choice(church, "new_istesttenant") != 100000001 ||
            ReferenceId(church, "new_channelslot", "new_channelslot") is not { } slot)
            return false;

        return MatchesInvitation(sdk, ct) && MatchesAllocation(sdk, slot, ct) &&
            MatchesContact(sdk, ct) && MatchesRoleAssignment(sdk, ct) && MatchesRedemptionAudit(sdk, ct);
    }

    /// <summary>確認該邀請在本輪到期前已由同一會友兌換，且邀請用途、發碼頻道及原事件都相符。</summary>
    private bool MatchesInvitation(IOrganizationService sdk, CancellationToken ct)
    {
        var row = sdk.Retrieve("new_memberinvite", invite, new ColumnSet("new_tenantid", "new_purpose", "new_channelid",
            "new_contactid", "new_usedbycontactid", "new_usedon", "new_expireson", "new_revokedon",
            "new_redeemoperationid", "new_redeemersubjectdigest"));
        ct.ThrowIfCancellationRequested();
        return IsRow(row, "new_memberinvite", invite) &&
            ReferenceId(row, "new_tenantid", "account") == account && Choice(row, "new_purpose") == 100000000 &&
            ReferenceId(row, "new_channelid", "new_linechannel") == channel &&
            row.GetAttributeValue<EntityReference>("new_contactid") is null &&
            ReferenceId(row, "new_usedbycontactid", "contact") == contact &&
            row.GetAttributeValue<DateTime?>("new_usedon") is { } used && InRound(used) &&
            row.GetAttributeValue<DateTime?>("new_expireson") is { } expires && expires.Kind != DateTimeKind.Local && used < expires &&
            row.GetAttributeValue<DateTime?>("new_revokedon") is null &&
            row.GetAttributeValue<string>("new_redeemoperationid") == operation.ToString("D") &&
            row.GetAttributeValue<string>("new_redeemersubjectdigest") == digest;
    }

    /// <summary>依帳戶持有的正式名額核對反向教會與頻道，並拒絕已停用或異產品頻道。</summary>
    private bool MatchesAllocation(IOrganizationService sdk, Guid slot, CancellationToken ct)
    {
        var row = sdk.Retrieve("new_channelslot", slot, new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (!IsRow(row, "new_channelslot", slot) || Choice(row, "statecode") != 0 ||
            Choice(row, "new_slotstatus") != (int)SlotStatus.Allocated ||
            ReferenceId(row, "new_tenant", "account") != account || ReferenceId(row, "new_channel", "new_linechannel") != channel)
            return false;

        var messaging = sdk.Retrieve("new_linechannel", channel, new ColumnSet("new_product", "new_channeltype", "new_channelstatus", "statecode"));
        ct.ThrowIfCancellationRequested();
        return IsRow(messaging, "new_linechannel", channel) && messaging.GetAttributeValue<string>("new_product") == Product &&
            Choice(messaging, "statecode") == 0 && Choice(messaging, "new_channeltype") == 100000001 &&
            Choice(messaging, "new_channelstatus") is (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full;
    }

    /// <summary>重新計算 A／B 共用綁定鍵，並以同教會和同主體查重，含缺新鍵的歷史列。</summary>
    private bool MatchesContact(IOrganizationService sdk, CancellationToken ct)
    {
        var row = sdk.Retrieve("contact", contact, new ColumnSet("parentcustomerid", "new_lineid", BindingColumn, "statecode"));
        ct.ThrowIfCancellationRequested();
        if (!IsRow(row, "contact", contact) || ReferenceId(row, "parentcustomerid", "account") != account ||
            Choice(row, "statecode") != 0 || row.GetAttributeValue<string>("new_lineid") is not { Length: 33 } line ||
            line[0] != 'U' || line.AsSpan(1).IndexOfAnyExcept(LowerHex) >= 0 ||
            row.GetAttributeValue<string>(BindingColumn) != expectedBinding ||
            expectedBinding != Convert.ToHexStringLower(SHA256.HashData(
                Encoding.ASCII.GetBytes($"gs2-linebinding-v1:{account:N}:{line}"))))
            return false;

        var duplicates = Unique(sdk, "contact", new ColumnSet("contactid"), [("parentcustomerid", account), ("new_lineid", line)], ct);
        return duplicates is not null && duplicates.Id == contact;
    }

    /// <summary>從同教會正式 admin 角色核對當次 Contact 的唯一有效指派，歷史指派不能冒充這次生效。</summary>
    private bool MatchesRoleAssignment(IOrganizationService sdk, CancellationToken ct)
    {
        var role = Unique(sdk, "new_role", new ColumnSet("new_tenantid", "new_code", "new_isadmin", "statecode"),
            [("new_tenantid", account), ("new_code", "admin")], ct);
        if (role is null || ReferenceId(role, "new_tenantid", "account") != account ||
            role.GetAttributeValue<string>("new_code") != "admin" || Choice(role, "new_isadmin") != 100000001 ||
            Choice(role, "statecode") != 0)
            return false;

        var assignment = Unique(sdk, "new_roleassignment", new ColumnSet("new_contactid", "new_roleid", "statecode", "createdon"),
            [("new_contactid", contact), ("new_roleid", role.Id)], ct);
        return assignment is not null && Choice(assignment, "statecode") == 0 &&
            ReferenceId(assignment, "new_contactid", "contact") == contact &&
            ReferenceId(assignment, "new_roleid", "new_role") == role.Id &&
            assignment.GetAttributeValue<DateTime?>("createdon") is { } created && InRound(created);
    }

    /// <summary>
    /// 以既有稽核替代鍵的教會及原事件讀一筆當輪記錄，核對其目標為同一正式邀請。
    /// 同鍵零筆、重複、截斷、錯目標或歷史列皆拒絕。只讀不重新兌換，供原回覆遺失後續查。
    /// </summary>
    private bool MatchesRedemptionAudit(IOrganizationService sdk, CancellationToken ct)
    {
        string eventId = operation.ToString("D");
        var audit = Unique(sdk, "new_auditentry",
            new ColumnSet("new_tenantid", "new_eventid", "new_entity", "new_recordid", "createdon"),
            [("new_tenantid", account), ("new_eventid", eventId)], ct);
        return audit is not null &&
            ReferenceId(audit, "new_tenantid", "account") == account &&
            audit.GetAttributeValue<string>("new_eventid") == eventId &&
            audit.GetAttributeValue<string>("new_entity") == "new_memberinvite" &&
            audit.GetAttributeValue<string>("new_recordid") == invite.ToString("D") &&
            audit.GetAttributeValue<DateTime?>("createdon") is { } created &&
            InRound(created);
    }

    /// <summary>完整等值查詢最多取兩列，缺資料、重複、截斷或異實體都不發布結果。</summary>
    private static Entity? Unique(IOrganizationService sdk, string logicalName, ColumnSet columns,
        (string Field, object Key)[] keys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(logicalName) { ColumnSet = columns, TopCount = 2 };
        foreach (var (field, key) in keys)
            query.Criteria.AddCondition(field, ConditionOperator.Equal, key);
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return result is { MoreRecords: false } && result.Entities.Count == 1 &&
            result.Entities[0] is { } row && row.LogicalName == logicalName && row.Id != Guid.Empty ? row : null;
    }

    /// <summary>只驗受限交接的固定小寫 SHA-256 形狀，避免把明碼或任意文字當成回執輸入。</summary>
    private static bool IsDigest(string value) => value.Length == 64 && value.AsSpan().IndexOfAnyExcept(LowerHex) < 0;

    /// <summary>Dataverse UTC 可能讀為 Unspecified；本地時區及本輪之外的時間均拒絕。</summary>
    private bool InRound(DateTime value) => value.Kind != DateTimeKind.Local && value >= start && value <= end;

    /// <summary>正式記錄須以正確實體與主鍵識別，不用查詢順序或顯示名稱判定。</summary>
    private static bool IsRow(Entity? row, string logicalName, Guid id) =>
        row is not null && row.LogicalName == logicalName && row.Id == id;

    /// <summary>只接受正式 SDK choice，缺欄不等於啟用。</summary>
    private static int? Choice(Entity row, string name) => row.GetAttributeValue<OptionSetValue>(name)?.Value;

    /// <summary>只接受實體正確且不帶替代鍵的正式 Lookup。</summary>
    private static Guid? ReferenceId(Entity row, string name, string entity) =>
        row.GetAttributeValue<EntityReference>(name) is { } reference && reference.LogicalName == entity &&
        reference.Id != Guid.Empty && reference.KeyAttributes.Count == 0 ? reference.Id : null;
}
