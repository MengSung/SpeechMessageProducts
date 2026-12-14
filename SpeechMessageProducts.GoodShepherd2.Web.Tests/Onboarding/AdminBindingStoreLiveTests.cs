/*
檔案整體說明
目的與定位：G1-5 的 LiveGS2 資料層驗收。僅限已核定的 goodshepherd20／g201 測試教會，在共用安全入口借用 D365 鎖。
主要流程：原清冊與 SDK 身分、測試旗標、T01 雙向配發、唯一 admin、邀請及綁定結構全數相符才發碼。
正式 D365AdminBindingStore 使用全新合成主體與事件完成首次綁定，重播及錯事件注入後逐筆核對四列版本不變。
信任邊界：這是資料層直接輸入，沒有 LINE 簽章、手機或宮格驗收。既有角色不可改動。正式交易對教會名額做同值 CAS，
會推進 account 版本並觸發更新管線，清理不可覆寫該版本。合成 Contact 暫具實際管理員指派，不持有或傳送登入憑證。
失敗處理與驗證：寫入前持久保存原邀請與事件識別，禁止輸出邀請碼、LINE 主體或 SDK 原始資料。
未知結果只查原鍵。清理只接受未耗用原邀請或完整四列，核對關聯後以主鍵及列版本反序同交易刪除，重查零殘留。
資源生命週期：臨時保護器僅供本次發碼；同步 SDK 等待返回才歸還租約。例外時仍用獨立清理時限，歸屬不明保留清冊待對帳。
同輪驗收結束依序釋放時限、容器、組態與借用鎖，不保留跨測試身分或背景工作。
*/
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>在固定測試配發的原權威範圍內驗證邀請耗用、首次綁定、角色與稽核，不經外部訊息通路。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-5")]
[Trait("WP", "G1-5-D365")]
public sealed class AdminBindingStoreLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string Invite = "new_memberinvite";
    private const string Binding = "new_gs2linebindingkey";

    /// <summary>首次無 Contact，重送同案必須維持四個主鍵及版本，異事件不得接手。清理不依賴已成功取得回執。</summary>
    [Fact]
    public async Task AdminBinding_FirstContactReplayAndExactCleanup()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G1-5", "G1-5-D365");
        string evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2");
        Guid tenant = ReadTenant(evidence);
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = deadline.Token;
        Guid org = D365TenantApplicationAccountLookup.TestOrganizationId;
        // 排程選項只供固定產品及組織檢查，本案例沒有排程或 SQL 連線。
        var deployment = new SchedulingOptions(Product, org,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var channels = new MenuJobChannelAuthority(manager, deployment, ReadT01());
        var scope = channels.ResolveRegistrationScope("g201", ct)
            ?? throw new InvalidOperationException("g201 缺少當前 T01 配發或有效生命週期。");
        Assert.Equal(tenant, scope.ChurchId);
        var request = new AdminInviteRedemption(Guid.NewGuid(), tenant, scope.ChannelId, "U" + Guid.NewGuid().ToString("N"))
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "GS2A-G15-" + Guid.NewGuid().ToString("N")
        };
        Guid role = GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
        {
            VerifyTenant(sdk, tenant);
            Assert.True(AdminBindingReadback.PublishedBindingContractIsReady(sdk, ct));
            // 清理以四筆 CAS 同交易刪除，必須在發碼前證明各表皆支援，避免留下管理員指派。
            foreach (string table in (ReadOnlySpan<string>)[Invite, "contact", "new_roleassignment", "new_auditentry"])
            {
                var metadata = ((RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
                {
                    LogicalName = table, RetrieveAsIfPublished = false,
                    EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity
                })).EntityMetadata;
                Assert.Equal(table, metadata.LogicalName);
                Assert.True(metadata.IsOptimisticConcurrencyEnabled == true);
            }
            D365InviteCodeService.VerifyInviteSchema(sdk);
            Assert.Null(D365InviteCodeService.PrepareFailureReset(sdk, scope.ChannelId, request.LineUserId, DateTimeOffset.UtcNow, ct));
            var admin = Unique(sdk, "new_role", ["new_isadmin", "statecode"], ct, ("new_tenantid", tenant), ("new_code", "admin"));
            Assert.True(admin is not null && admin.GetAttributeValue<OptionSetValue>("new_isadmin")?.Value == 100000001 &&
                admin.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
            Assert.Empty(ReadOwned(sdk, request, admin.Id, ct));
            return admin.Id;
        }, ct);

        string directory = Path.Combine(evidence, "G1-5", "binding-" + request.OperationId.ToString("N"));
        T01WebhookProbe.RequireOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        Save(directory, "intent.json", new { tenant, scope.ChannelId, role, request.InviteId, request.OperationId });
        var issuer = new D365InviteCodeService(manager, deployment, channels,
            new EphemeralDataProtectionProvider(), TimeProvider.System);
        var store = new D365AdminBindingStore(manager, channels, deployment, TimeProvider.System);
        (string Table, Guid Id, string Version)[]? original = null;
        string stage = "發碼";
        int removed = 0;
        string? failure = null;
        try
        {
            var issued = await issuer.IssueAsync(new InviteIssueRequest(scope, InvitePurpose.Administrator,
                request.InviteId, null, null), ct);
            Assert.Equal(request.InviteId, issued.InviteId);
            stage = "首次綁定";
            var receipt = await store.EnsureBindingAsync(request, ct);
            Assert.NotNull(receipt);
            Assert.Equal(request, receipt.Redemption);
            var before = original = Snapshot();
            Assert.Equal(receipt.ContactId, before[^1].Id);
            stage = "同事件重播與異事件拒絕";
            Assert.Equal(receipt, await store.EnsureBindingAsync(request, ct));
            Assert.Null(await store.EnsureBindingAsync(request with
            {
                OperationId = Guid.NewGuid(), SourceWebhookEventId = "GS2A-G15-" + Guid.NewGuid().ToString("N")
            }, ct));
            Assert.True(before.SequenceEqual(Snapshot()));
            Save(directory, "readback.json", before.Select(row => new { row.Table, row.Id, row.Version }));
        }
        catch (Exception error)
        {
            failure = $"G1-5 {stage}未通過（{error.GetType().Name}）。";
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                removed = GoodShepherd2SchedulingCrmLease.Execute(manager, org,
                    sdk => Cleanup(sdk, request, role, original, cleanup.Token), cleanup.Token);
            }
            catch (Exception error)
            {
                failure += $"G1-5 {stage}後清理未確認（{error.GetType().Name}），須依原清冊對帳。";
            }
        }

        if (failure is not null) throw new InvalidOperationException(failure);
        Assert.Equal(4, removed);
        Save(directory, "cleanup.json", new { removed, remaining = 0 });
        output.WriteLine("G1-5 原事件重播及異事件拒絕通過，四列版本未變，精確清理四列，殘留零列。");

        // 只把已驗證的主鍵與版本帶出租約，不保留 SDK 物件或明碼。
        (string Table, Guid Id, string Version)[] Snapshot() =>
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                var rows = ReadOwned(sdk, request, role, ct);
                Assert.Equal(4, rows.Length);
                return rows.Select(row => (row.LogicalName, row.Id, row.RowVersion!)).ToArray();
            }, ct);
    }

    /// <summary>按本輪唯一識別讀回。未提交、只發碼或整筆完成之外的形狀皆拒絕，以免清除其他輪次或隱藏部分交易。</summary>
    private static Entity[] ReadOwned(IOrganizationService sdk, AdminInviteRedemption r, Guid role, CancellationToken ct)
    {
        string digest = D365AdminBindingStore.CreateBindingKey(r.ChurchId, r.LineUserId);
        string operation = r.OperationId.ToString("D");
        var invite = Unique(sdk, Invite, ["new_tenantid", "new_channelid", "new_purpose", "new_usedon",
            "new_usedbycontactid", "new_redeemoperationid", "new_redeemersubjectdigest", "new_contactid", "new_revokedon"], ct,
            ("new_memberinviteid", r.InviteId));
        var contact = Unique(sdk, "contact", [Binding, "new_lineid", "parentcustomerid", "statecode"], ct, (Binding, digest));
        var subject = Unique(sdk, "contact", [], ct, ("parentcustomerid", r.ChurchId), ("new_lineid", r.LineUserId));
        Assert.True(contact?.Id == subject?.Id);
        var audit = Unique(sdk, "new_auditentry", ["new_actorcontactid", "new_entity", "new_recordid", "new_correlationid"], ct,
            ("new_tenantid", r.ChurchId), ("new_eventid", operation));
        if (invite is null)
        {
            Assert.True(contact is null && audit is null);
            return [];
        }
        Assert.True(invite.Id == r.InviteId && Matches(invite, "new_tenantid", "account", r.ChurchId) &&
            Matches(invite, "new_channelid", "new_linechannel", r.ChannelId) &&
            invite.GetAttributeValue<OptionSetValue>("new_purpose")?.Value == 100000000 &&
            !invite.Contains("new_contactid") && !invite.Contains("new_revokedon"));
        if (contact is null)
        {
            Assert.True(audit is null && !invite.Contains("new_usedon") && !invite.Contains("new_usedbycontactid") &&
                !invite.Contains("new_redeemoperationid") && !invite.Contains("new_redeemersubjectdigest"));
            return [invite];
        }

        Assert.True(contact.GetAttributeValue<string>(Binding) == digest &&
            contact.GetAttributeValue<string>("new_lineid") == r.LineUserId &&
            Matches(contact, "parentcustomerid", "account", r.ChurchId) &&
            contact.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
            Matches(invite, "new_usedbycontactid", "contact", contact.Id) &&
            invite.GetAttributeValue<DateTime?>("new_usedon") is not null &&
            invite.GetAttributeValue<string>("new_redeemoperationid") == operation &&
            invite.GetAttributeValue<string>("new_redeemersubjectdigest") == digest);
        var assignment = Unique(sdk, "new_roleassignment", ["new_roleid", "statecode"], ct, ("new_contactid", contact.Id));
        Assert.True(assignment is not null && Matches(assignment, "new_roleid", "new_role", role) &&
            assignment.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
        Assert.True(audit is not null && Matches(audit, "new_actorcontactid", "contact", contact.Id) &&
            audit.GetAttributeValue<string>("new_entity") == Invite &&
            audit.GetAttributeValue<string>("new_recordid") == r.InviteId.ToString("D") &&
            audit.GetAttributeValue<string>("new_correlationid") == operation);
        return [audit, assignment, invite, contact];
    }

    /// <summary>清理使用獨立時限及新租約。所有刪除均以原主鍵和 RowVersion 同交易提交，回查原鍵及關聯鍵都要零列。</summary>
    private static int Cleanup(IOrganizationService sdk, AdminInviteRedemption request, Guid role,
        (string Table, Guid Id, string Version)[]? original, CancellationToken ct)
    {
        VerifyTenant(sdk, request.ChurchId);
        var rows = ReadOwned(sdk, request, role, ct);
        // 一旦取得成功快照，後續讀到的替換列或新版都不得視為本輪原件。
        if (original is not null)
            Assert.True(original.SequenceEqual(rows.Select(row => (row.LogicalName, row.Id, row.RowVersion!))));
        if (rows.Length == 0) return 0;
        var deletes = new OrganizationRequestCollection();
        foreach (var row in rows)
            deletes.Add(new DeleteRequest
            {
                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        ct.ThrowIfCancellationRequested();
        Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(new ExecuteTransactionRequest
        {
            Requests = deletes, ReturnResponses = false
        }));
        foreach (var row in rows)
            Assert.Null(Unique(sdk, row.LogicalName, [], ct, (row.LogicalName + "id", row.Id)));
        Assert.Empty(ReadOwned(sdk, request, role, ct));
        return rows.Length;
    }

    /// <summary>查詢上限兩列，分頁、重複、空主鍵及缺少並行版本一律阻止發布或刪除。每次同步 SDK 操作前後確認取消。</summary>
    private static Entity? Unique(IOrganizationService sdk, string table, string[] columns, CancellationToken ct,
        params (string Field, object Value)[] conditions)
    {
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = new ColumnSet(columns) };
        query.ColumnSet.AddColumn("versionnumber");
        foreach (var (field, value) in conditions) query.Criteria.AddCondition(field, ConditionOperator.Equal, value);
        ct.ThrowIfCancellationRequested();
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        Assert.True(!result.MoreRecords && result.Entities.Count <= 1);
        var row = result.Entities.SingleOrDefault();
        Assert.True(row is null || row.LogicalName == table && row.Id != Guid.Empty && !string.IsNullOrWhiteSpace(row.RowVersion));
        return row;
    }

    /// <summary>只按正式實體與非空 ID 比對關聯，不採名稱或替代鍵認定本輪擁有權。</summary>
    private static bool Matches(Entity row, string field, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference &&
        reference.LogicalName == table && reference.Id == id && id != Guid.Empty;

    /// <summary>寫入及清理均重驗固定組織、產品、測試旗標及代碼；不准以清冊本身代替伺服器權威。</summary>
    private static void VerifyTenant(IOrganizationService sdk, Guid tenant)
    {
        var detail = ((RetrieveCurrentOrganizationResponse)sdk.Execute(new RetrieveCurrentOrganizationRequest())).Detail;
        Assert.True(detail.UniqueName == "goodshepherd20" && detail.OrganizationId == D365TenantApplicationAccountLookup.TestOrganizationId);
        var account = sdk.Retrieve("account", tenant, new ColumnSet("new_tenantcode", "new_product", "new_istenant",
            "new_istesttenant", "statecode"));
        Assert.True(account.Id == tenant && account.GetAttributeValue<string>("new_tenantcode") == "g201" &&
            account.GetAttributeValue<string>("new_product") == Product &&
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
    }

    /// <summary>限定 F12 已確認建立的唯一測試教會。固定路徑及有界讀取避免載入其他組織交接或無界內容。</summary>
    private static Guid ReadTenant(string evidence)
    {
        string path = Path.Combine(evidence, "G1-7", "cx008-g201-handoff", "g201.json");
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = File.OpenRead(path);
        Assert.InRange(stream.Length, 1, 16384);
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        Assert.True(root.GetProperty("organization").GetString() == "goodshepherd20" &&
            root.GetProperty("product").GetString() == Product && root.GetProperty("code").GetString() == "g201" &&
            root.GetProperty("creationOutcome").GetString() == "confirmed");
        var id = Assert.Single(root.GetProperty("records").EnumerateArray(),
            row => row.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    /// <summary>讀取測試環境公開映射，設定覆寫成非 T01 即拒絕。僅傳設定值予 F3 雙向重驗，沒有 LINE 呼叫。</summary>
    private static LiffOptions ReadT01()
    {
        var config = new ConfigurationBuilder().SetBasePath(System.AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: false)
            .AddJsonFile("appsettings.GS2LaneA.json", optional: true, reloadOnChange: false)
            .AddUserSecrets(typeof(D365AdminBindingStore).Assembly, optional: true, reloadOnChange: false)
            .AddEnvironmentVariables().Build();
        using var owner = (IDisposable)config;
        var options = new LiffOptions(config["Liff:LoginChannelId"] ?? "", config["Liff:MessagingChannelKey"] ?? "",
            config["Liff:LiffId"] ?? "");
        Assert.True(options.IsConfigured && options.MessagingChannelKey == "2012804957");
        return options;
    }

    /// <summary>只持久化精確對帳所需的主鍵與版本，使用新檔及同步落盤，不以重跑覆蓋既有事故證據。</summary>
    private static void Save(string directory, string name, object evidence)
    {
        string path = Path.Combine(directory, name);
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, evidence);
        stream.Flush(flushToDisk: true);
    }
}
