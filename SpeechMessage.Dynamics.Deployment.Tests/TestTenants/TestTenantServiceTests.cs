/*
檔案整體說明
目的與定位：保護 F12 建立、名額錯配復原及清理的測試租戶隔離契約。
主要功能與流程：使用 operation-local 記憶體 SDK 模擬資料庫主鍵、正式 metadata、同步配發結果、交易回復及可控延遲提交；真服務負責選項驗證、manifest 發布及遠端父子範圍判斷，fake 不代做這些規則。
資源擁有權與隔離：所有 GUID、LINE 格式字串及路徑皆為合成；另核對 g201 小組長權限不含管理旗標、LINE 身分或跨教會指派，牧養讀建改權限只授予唯一清冊 admin 並限制在教會範圍，R2-C-024 週報權限依固定租戶與唯一 admin role 核對 Tenant／Group 範圍。每個 fixture 唯一擁有暫存目錄與記憶體列，Dispose 僅刪自身目錄，不連線 D365、SQL 或 LINE。
M2 同輪以合成 SDK 及 LINE 共用 Channel，比對甲乙各自名額、牧養節點、匯入批次、邀請、宮格與綁定。兩份清冊使用同一回合 ID，精確清理只回收所屬資源，第三教會列與宮格保留。另在兩個同名彩排帳戶中只標一筆作為基準，確認清理在任何更新、刪除、名額或 LINE 作業之前拒絕，另一帳戶仍可按原鍵清理。
故障與斷言：注入 Channel 錯配、正式組織、他租戶清單、F5 待對帳或版本改變、牧養清冊缺漏與跨教會關聯、LINE 故障、明確交易回滾、提交前取消及逾時後延遲提交；斷言不擴大清理、錯配精確釋放、無個資 manifest，且失敗保留可續跑證據。通過只表示離線契約成立。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.TestTenants;

/// <summary>以合成 SDK 驗證 F12 交易及範圍，不宣稱任何實機資料已建立。</summary>
public sealed class TestTenantServiceTests
{
    private const string User = "U11111111111111111111111111111111";
    private static readonly int[] RehearsalOperations = [100000000, 100000001, 100000002];
    private static readonly int[] ReadOperation = [100000000];

    /// <summary>正式及錯誤產品在任何 SDK 呼叫前拒絕，不用名稱相似或未知產品後備。</summary>
    [Theory]
    [InlineData("goodshepherdback", "GoodShepherd2")]
    [InlineData("goodshepherd20", "GoodButler")]
    public void Create_ProductionOrganization_Refused(string organization, string product)
    {
        using var fixture = new Fixture();
        Assert.Throws<ArgumentException>(() => new TestTenantService(fixture.Sdk, organization, product, fixture.Root));
        Assert.Empty(fixture.Sdk.Rows);
    }

    /// <summary>真服務建立兩個 choice 旗標、正式試用選項及角色；清單只記錄資料庫身份。</summary>
    [Fact]
    public void Create_OutputContainsNoLineUserId()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("c201", "測試甲", "2012804957", [User], [], default);
        var account = fixture.Sdk.Rows[("account", manifest.TenantId)];
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istenant").Value);
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istesttenant").Value);
        Assert.Equal(912, account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
        Assert.DoesNotContain(User, File.ReadAllText(fixture.Path), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_rolepermission");
        Assert.Single(fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "contact"));
        Assert.Equal(2, fixture.Sdk.Rows.Values.Count(row => row.LogicalName == "new_roleassignment"));
        Assert.All(manifest.Records, record => Assert.True(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
    }

    /// <summary>線 A、B、C 的核定好牧人代碼可用，寫入產品取自組織映射，精確清冊可完整回收。</summary>
    [Theory]
    [InlineData("g101")]
    [InlineData("g201")]
    [InlineData("g399")]
    public async Task LaneFixture_StampsProductAndCleansUp(string code)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create(code, "測試專用教會", "2012804957", [], [], default);
        var account = fixture.Sdk.Rows[("account", manifest.TenantId)];
        Assert.Equal("GoodShepherd2", account.GetAttributeValue<string>("new_product"));
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istesttenant").Value);

        await fixture.Service.CleanupAsync(code, static (_, _, _) => Task.CompletedTask, default);
        Assert.All(manifest.Records, record =>
            Assert.False(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
    }

    /// <summary>g201 小組長角色、合成會友及指派必須共用本輪教會且全部納入精確清冊，清理後零殘留。</summary>
    [Fact]
    public async Task GroupLeaderFixture_SeedsOnlyOneScopedAssignmentAndCleansUp()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試小組長", "2012804957", [], [], default,
            _ => { }, seedGroupLeader: true);
        var role = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_role" &&
            row.GetAttributeValue<string>("new_code") == "gs2.groupleader");
        var contact = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "contact");
        var assignment = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_roleassignment");
        Assert.Equal(manifest.TenantId, role.GetAttributeValue<EntityReference>("new_tenantid").Id);
        Assert.Equal(manifest.TenantId, contact.GetAttributeValue<EntityReference>("parentcustomerid").Id);
        Assert.Equal(role.Id, assignment.GetAttributeValue<EntityReference>("new_roleid").Id);
        Assert.Equal(contact.Id, assignment.GetAttributeValue<EntityReference>("new_contactid").Id);
        Assert.Equal(100000000, role.GetAttributeValue<OptionSetValue>("new_isadmin").Value);
        Assert.False(contact.Attributes.Contains("new_lineid"));

        await fixture.Service.CleanupAsync("g201", static (_, _, _) => Task.CompletedTask, default);
        Assert.All(manifest.Records, record =>
            Assert.False(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
    }

    /// <summary>以合成清冊驗證 CX-008 只寫唯一管理角色，重送沿用正式權限，缺角色或多筆管理角色零寫入，清理回到基線。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Cx008_RequiresUniqueAdmin_AndReplaysExactPermission(int admins)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試審核", "2012804957", [], [], default);
        fixture.Sdk.Rows[("account", manifest.TenantId)]["statecode"] = new OptionSetValue(0);
        var roles = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_role").ToArray();
        var admin = roles.Single(row => row.GetAttributeValue<string>("new_code") == "admin");
        foreach (var role in roles) role["statecode"] = new OptionSetValue(0);
        if (admins == 0) admin["new_isadmin"] = new OptionSetValue(100000000);
        if (admins == 2) roles.Single(row => row.Id != admin.Id)["new_isadmin"] = new OptionSetValue(100000001);
        if (admins != 1)
        {
            _ = Record.Exception(() => fixture.Service.GrantG201Review(manifest, default))
                ?? throw new InvalidOperationException("The invalid scope must be refused.");
            Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_rolepermission");
            return;
        }
        var first = fixture.Service.GrantG201Review(manifest, default);
        var replay = fixture.Service.GrantG201Review(manifest, default);
        Assert.Equal((admin.Id, first.PermissionId, true), first);
        Assert.Equal((admin.Id, first.PermissionId, false), replay);
        Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_rolepermission");
        Assert.Equal(0, fixture.Sdk.UpdateCount);
        await fixture.Service.CleanupAsync("g201", static (_, _, _) => Task.CompletedTask, default);
        Assert.False(fixture.Sdk.Rows.ContainsKey(("new_rolepermission", first.PermissionId)));
    }

    /// <summary>G1-6 的 g201 牧養權限只授予清冊中的唯一管理角色，精確限制讀、建、改與教會範圍，重送沿用原列。</summary>
    [Fact]
    public void G1PastoralPermissions_UseOnlyUniqueManifestAdminAndReplayExactRows()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試牧養權限", "2012804957", [], [], default);
        fixture.Sdk.Rows[("account", manifest.TenantId)]["statecode"] = new OptionSetValue(0);
        foreach (var role in fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_role"))
            role["statecode"] = new OptionSetValue(0);

        var first = fixture.Service.GrantG201PastoralPermissions(manifest, default);
        var replay = fixture.Service.GrantG201PastoralPermissions(manifest, default);

        Assert.Equal([100000000, 100000001, 100000002], first.Permissions.Select(item => item.Operation));
        Assert.Equal(first.Permissions.Select(item => item.PermissionId), replay.Permissions.Select(item => item.PermissionId));
        Assert.All(first.Permissions, item => Assert.True(item.Created));
        Assert.All(replay.Permissions, item => Assert.False(item.Created));
        var admin = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_role" &&
            row.GetAttributeValue<string>("new_code") == "admin");
        var permissions = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_rolepermission").ToArray();
        Assert.Equal([100000000, 100000001, 100000002], permissions.Select(row =>
            row.GetAttributeValue<OptionSetValue>("new_operation").Value).Order());
        Assert.All(permissions, row =>
        {
            Assert.Equal(admin.Id, row.GetAttributeValue<EntityReference>("new_roleid").Id);
            Assert.Equal("new_pastoralnode", row.GetAttributeValue<string>("new_feature"));
            Assert.Equal(100000002, row.GetAttributeValue<OptionSetValue>("new_scope").Value);
            Assert.Contains(first.Permissions, item => item.PermissionId == row.Id);
        });
        Assert.Equal(admin.Id, first.RoleId);
        Assert.Equal(0, fixture.Sdk.UpdateCount);
        Assert.Equal(3, permissions.Length);
    }

    /// <summary>牧養權限缺少或存在多個啟用管理角色時必須拒絕，不能回退到 g201 小組長。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void G1PastoralPermissions_RejectsMissingOrAmbiguousAdmin(int admins)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試牧養權限", "2012804957", [], [], default);
        fixture.Sdk.Rows[("account", manifest.TenantId)]["statecode"] = new OptionSetValue(0);
        var roles = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_role").ToArray();
        foreach (var role in roles) role["statecode"] = new OptionSetValue(0);
        var admin = roles.Single(row => row.GetAttributeValue<string>("new_code") == "admin");
        if (admins == 0) admin["new_isadmin"] = new OptionSetValue(100000000);
        if (admins == 2) roles.Single(row => row.Id != admin.Id)["new_isadmin"] = new OptionSetValue(100000001);

        Assert.Throws<InvalidDataException>(() => fixture.Service.GrantG201PastoralPermissions(manifest, default));
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_rolepermission" &&
            row.GetAttributeValue<string>("new_feature") == "new_pastoralnode");
    }

    /// <summary>R2-C-024 只授予唯一 g201 admin 的 weekly_report Read Tenant、Read Group 與 Create Group，重送沿同一 Active key。</summary>
    [Fact]
    public void R2C024WeeklyPermissions_UseOnlyUniqueAdminAndReplayExactScopes()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試週報權限", "2012804957", [], [], default);
        fixture.Sdk.Rows[("account", manifest.TenantId)]["statecode"] = new OptionSetValue(0);
        foreach (var role in fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_role"))
            role["statecode"] = new OptionSetValue(0);

        var first = fixture.Service.GrantG201WeeklyReportPermissions(manifest, default);
        var replay = fixture.Service.GrantG201WeeklyReportPermissions(manifest, default);
        var expected = new[] { (Operation: 100000000, Scope: 100000002), (Operation: 100000000, Scope: 100000001),
            (Operation: 100000001, Scope: 100000001) };

        Assert.Equal(expected, first.Permissions.Select(item => (item.Operation, item.Scope)));
        Assert.Equal(first.Permissions.Select(item => item.PermissionId), replay.Permissions.Select(item => item.PermissionId));
        Assert.All(first.Permissions, item => Assert.True(item.Created));
        Assert.All(replay.Permissions, item => Assert.False(item.Created));
        var admin = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_role" &&
            row.GetAttributeValue<string>("new_code") == "admin");
        var permissions = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_rolepermission" &&
            row.GetAttributeValue<string>("new_feature") == "weekly_report").ToArray();
        Assert.Equal(3, permissions.Length);
        Assert.All(permissions, row =>
        {
            Assert.Equal(admin.Id, row.GetAttributeValue<EntityReference>("new_roleid").Id);
            Assert.Contains(expected, pair => pair.Operation == row.GetAttributeValue<OptionSetValue>("new_operation").Value &&
                pair.Scope == row.GetAttributeValue<OptionSetValue>("new_scope").Value);
            Assert.Equal(0, row.GetAttributeValue<OptionSetValue>("statecode").Value);
        });
        Assert.Equal(admin.Id, first.RoleId);
        Assert.Equal(0, fixture.Sdk.UpdateCount);
    }

    /// <summary>缺少唯一啟用 admin 時拒絕建立 weekly_report 權限，不能代用牧養或小組長權限。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void R2C024WeeklyPermissions_RejectMissingOrAmbiguousAdmin(int admins)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g201", "測試週報權限", "2012804957", [], [], default);
        fixture.Sdk.Rows[("account", manifest.TenantId)]["statecode"] = new OptionSetValue(0);
        var roles = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_role").ToArray();
        foreach (var role in roles) role["statecode"] = new OptionSetValue(0);
        var admin = roles.Single(row => row.GetAttributeValue<string>("new_code") == "admin");
        if (admins == 0) admin["new_isadmin"] = new OptionSetValue(100000000);
        if (admins == 2) roles.Single(row => row.Id != admin.Id)["new_isadmin"] = new OptionSetValue(100000001);

        Assert.Throws<InvalidDataException>(() => fixture.Service.GrantG201WeeklyReportPermissions(manifest, default));
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_rolepermission" &&
            row.GetAttributeValue<string>("new_feature") == "weekly_report");
    }

    /// <summary>F12 對彩排管理角色建立匯入、牧養與角色清單的最小租戶權限，核對角色旗標與清理後的資源基線。</summary>
    [Fact]
    public async Task M2_Create_SeedsOnlyAdminRehearsalPermissionsAndCleansUp()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g001", "測試彩排", "2012804957", [User], [], default);
        var admin = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_role" &&
            row.GetAttributeValue<string>("new_code") == "admin");

        var member = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "new_role" &&
            row.GetAttributeValue<string>("new_code") == "member");
        Assert.Equal(100000001, admin.GetAttributeValue<OptionSetValue>("new_isadmin").Value);
        Assert.Equal(100000000, member.GetAttributeValue<OptionSetValue>("new_isadmin").Value);

        var permissions = fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_rolepermission").ToArray();
        var features = permissions.GroupBy(row => row.GetAttributeValue<string>("new_feature"))
            .OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        Assert.Equal(["member-import", "new_pastoralnode", "new_role"], features.Select(group => group.Key));
        Assert.All(features, group => Assert.Equal(group.Key == "new_role" ? ReadOperation : RehearsalOperations,
            group.Select(row => row.GetAttributeValue<OptionSetValue>("new_operation").Value).Order()));
        Assert.All(permissions, row =>
        {
            Assert.Equal(admin.Id, row.GetAttributeValue<EntityReference>("new_roleid").Id);
            Assert.Equal(100000002, row.GetAttributeValue<OptionSetValue>("new_scope").Value);
            Assert.Contains(manifest.Records, record => record.EntityLogicalName == row.LogicalName && record.Id == row.Id);
        });

        await fixture.Service.CleanupAsync("g001", static (_, _, _) => Task.CompletedTask, default);
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.Equal(2, fixture.Sdk.Rows.Count);
        Assert.All(fixture.Sdk.Rows.Values, row => Assert.True(row.LogicalName is "new_channelslot" or "new_linechannel"));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "test-tenants", "g001.json")));
    }


    /// <summary>有效及錯型保留識別都拒絕回收；普通同名帳戶可按原 GUID 清理，不動基準及其相依資源。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RehearsalBaseline_CleanupProtectsExactRetainedAccount(bool malformed)
    {
        using var fixture = new Fixture();
        fixture.Sdk.SeedRehearsalSlots();
        var retained = fixture.Service.Create("g001", "彩排基準", "2012804957", [], [], default);
        var neighbor = fixture.Service.Create("g002", "彩排基準", "2012804957", [], [], default);
        var row = fixture.Sdk.Rows[("account", retained.TenantId)];
        const string marker = "new_f12rehearsalbaselineid";
        row[marker] = malformed ? 17 : retained.TenantId.ToString("D");
        var initialIds = fixture.Sdk.Rows.Keys.ToHashSet();
        var manifest = Path.Combine(fixture.Root, "test-tenants", "g001.json");
        var original = File.ReadAllBytes(manifest);

        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CleanupAsync("g001",
            static (_, _, _) => throw new InvalidOperationException("LINE must not be called for the retained tenant."), default));
        Assert.Equal("GS2_F12_REHEARSAL_BASELINE_RETAINED", rejection.Message);
        Assert.Contains(marker, fixture.Sdk.LastAccountColumns);
        Assert.Equal(0, fixture.Sdk.UpdateCount);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
        Assert.True(initialIds.SetEquals(fixture.Sdk.Rows.Keys));
        Assert.Equal(original, File.ReadAllBytes(manifest));

        await fixture.Service.CleanupAsync("g002", static (_, _, _) => Task.CompletedTask, default);
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.False(fixture.Sdk.Rows.ContainsKey(("account", neighbor.TenantId)));
        Assert.All(retained.Records, record => Assert.Contains((record.EntityLogicalName, record.Id), fixture.Sdk.Rows.Keys));
        Assert.Equal(original, File.ReadAllBytes(manifest));
    }

    /// <summary>彩排匯入批次須在操作者前精確清理，兩個方向的跨教會關聯須在 LINE 與刪除前失敗。</summary>
    [Theory]
    [InlineData("owned")]
    [InlineData("foreign tenant")]
    [InlineData("foreign actor")]
    public async Task M2_Cleanup_ValidatesImportJobsAndRemovesThemBeforeContacts(string scenario)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g001", "測試彩排", "2012804957", [User], [], default);
        var actor = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "contact");
        var unrelatedAccount = new EntityReference("account", Guid.NewGuid());
        var unrelatedActor = new EntityReference("contact", Guid.NewGuid());
        var untouched = AddJob(unrelatedAccount, unrelatedActor);
        var job = AddJob(scenario == "foreign tenant" ? unrelatedAccount : new EntityReference("account", manifest.TenantId),
            scenario == "foreign actor" ? unrelatedActor : actor.ToEntityReference());
        var lineCalls = 0;
        Task CleanLine(string channel, IReadOnlyList<string> users, CancellationToken ct)
        {
            lineCalls++;
            return Task.CompletedTask;
        }

        if (scenario == "owned")
        {
            await fixture.Service.CleanupAsync("g001", CleanLine, default);
            Assert.False(fixture.Sdk.Rows.ContainsKey(("new_importjob", job.Id)));
            Assert.False(fixture.Sdk.Rows.ContainsKey(("contact", actor.Id)));
            Assert.Equal(1, lineCalls);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("g001", CleanLine, default));
            Assert.True(fixture.Sdk.Rows.ContainsKey(("new_importjob", job.Id)));
            Assert.Equal(0, fixture.Sdk.DeleteCount);
            Assert.Equal(0, lineCalls);
        }

        Assert.True(fixture.Sdk.Rows.ContainsKey(("new_importjob", untouched.Id)));

        Entity AddJob(EntityReference tenant, EntityReference requestedBy)
        {
            var row = new Entity("new_importjob", Guid.NewGuid())
            {
                ["new_tenantid"] = tenant,
                ["new_requestedbycontactid"] = requestedBy,
                ["new_importtype"] = new OptionSetValue(100000000),
                ["new_jobstatus"] = new OptionSetValue(100000003),
                ["new_filehash"] = new string('A', 64)
            };
            fixture.Sdk.Rows.Add((row.LogicalName, row.Id), row);
            return row;
        }
    }

    /// <summary>
    /// 同一匯入批次的 F5 紀錄必須用正式事件及版本清理。注入異教會、非終態或讀後版本變更時，
    /// 驗證整批保留，並核對無關通知沒被納入清理。
    /// </summary>
    [Theory]
    [InlineData("accepted")]
    [InlineData("foreign tenant")]
    [InlineData("uncertain")]
    [InlineData("foreign channel")]
    [InlineData("foreign batch key")]
    [InlineData("changed version")]
    public async Task M2_Cleanup_ValidatesAndRemovesImportNotifications(string scenario)
    {
        using var fixture = new Fixture();
        const string channel = "2012804957";
        var manifest = fixture.Service.Create("g001", "測試彩排", channel, [User], [], default);
        var tenant = new EntityReference("account", manifest.TenantId);
        var actor = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "contact");
        var job = new Entity("new_importjob", Guid.NewGuid())
        {
            ["new_tenantid"] = tenant,
            ["new_requestedbycontactid"] = actor.ToEntityReference(),
            ["new_importtype"] = new OptionSetValue(100000000),
            ["new_jobstatus"] = new OptionSetValue(100000003),
            ["new_filehash"] = new string('A', 64)
        };
        fixture.Sdk.Rows.Add((job.LogicalName, job.Id), job);
        var correlation = $"member-import:{job.Id:N}";
        var send = AddSend(correlation);
        var unrelated = AddSend($"member-import:{Guid.NewGuid():N}");
        unrelated["new_tenant"] = new EntityReference("account", Guid.NewGuid());
        if (scenario == "foreign tenant") send["new_tenant"] = unrelated["new_tenant"];
        if (scenario == "uncertain") send["new_result"] = new OptionSetValue((int)SendRecordOutcome.Uncertain);
        if (scenario == "foreign channel") send["new_channelkey"] = "2012804966";
        if (scenario == "foreign batch key") send["new_batchkey"] = unrelated["new_batchkey"];
        var lineCalls = 0;

        Task CleanLine(string key, IReadOnlyList<string> users, CancellationToken ct)
        {
            lineCalls++;
            if (scenario == "changed version") send.RowVersion = "24";
            return Task.CompletedTask;
        }

        if (scenario == "accepted")
        {
            await fixture.Service.CleanupAsync("g001", CleanLine, default);
            Assert.False(fixture.Sdk.Rows.ContainsKey((send.LogicalName, send.Id)));
            Assert.False(fixture.Sdk.Rows.ContainsKey((job.LogicalName, job.Id)));
            Assert.Equal(1, lineCalls);
        }
        else
        {
            if (scenario == "changed version")
                await Assert.ThrowsAsync<FaultException<OrganizationServiceFault>>(
                    () => fixture.Service.CleanupAsync("g001", CleanLine, default));
            else
                await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("g001", CleanLine, default));
            Assert.True(fixture.Sdk.Rows.ContainsKey((send.LogicalName, send.Id)));
            Assert.True(fixture.Sdk.Rows.ContainsKey((job.LogicalName, job.Id)));
            Assert.Equal(0, fixture.Sdk.DeleteCount);
            Assert.Equal(scenario == "changed version" ? 1 : 0, lineCalls);
        }

        Assert.True(fixture.Sdk.Rows.ContainsKey((unrelated.LogicalName, unrelated.Id)));

        Entity AddSend(string eventId)
        {
            var row = new Entity("new_sendrecord", Guid.NewGuid())
            {
                RowVersion = "23",
                ["new_tenant"] = tenant,
                ["new_product"] = "GoodShepherd2",
                ["new_channelkey"] = channel,
                ["new_correlationid"] = eventId,
                ["new_category"] = new OptionSetValue((int)MessageCategory.Operational),
                ["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted),
                ["new_batchcount"] = 1,
                ["new_batchindex"] = 0,
                ["new_batchkey"] = SendBatchKeys.Create("GoodShepherd2", channel, tenant.Id, eventId, 0)
            };
            fixture.Sdk.Rows.Add((row.LogicalName, row.Id), row);
            return row;
        }
    }


    /// <summary>只清本輪白名單中的牧養資料，缺清冊或異租戶時拒絕，保留待核對的正式主鍵。</summary>
    [Theory]
    [InlineData("exact")]
    [InlineData("no inventory")]
    [InlineData("missing audit")]
    [InlineData("foreign child")]
    [InlineData("foreign member")]
    [InlineData("linked lesson")]
    public async Task M2_Cleanup_RequiresExactPastoralInventory(string scenario)
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("g001", "測試彩排", "2012804957", [User], [], default);
        var tenant = new EntityReference("account", manifest.TenantId);
        var actor = Assert.Single(fixture.Sdk.Rows.Values, row => row.LogicalName == "contact");
        var root = Add("new_pastoralnode");
        root["new_tenantid"] = tenant;
        root["new_level"] = 1;
        var child = Add("new_pastoralnode");
        child["new_tenantid"] = tenant;
        child["new_level"] = 2;
        child["new_parentnodeid"] = root.ToEntityReference();
        var setting = Add("new_tenantsetting");
        setting["new_tenantid"] = tenant;
        setting["new_settingkey"] = "pastoral-structure";
        var audit = Add("new_auditentry");
        audit["new_tenantid"] = tenant;
        audit["new_actorcontactid"] = actor.ToEntityReference();
        audit["new_entity"] = "new_pastoralnode";
        audit["new_recordid"] = child.Id.ToString("D");
        audit["new_eventid"] = Guid.NewGuid().ToString("D");
        audit["new_field"] = "new_pastoralnode";
        var list = Add("list");
        list["new_pastoralnodeid"] = child.ToEntityReference();
        list["type"] = false;
        list["createdfromcode"] = new OptionSetValue(2);
        var membership = Add("listmember");
        membership["listid"] = list.ToEntityReference();
        membership["entityid"] = scenario == "foreign member" ? Guid.NewGuid() : actor.Id;
        actor["new_cell_list_contact"] = list.ToEntityReference();
        actor.RowVersion = "23";
        root["new_leadercontactid"] = actor.ToEntityReference();
        if (scenario == "linked lesson") Add("new_disciple_lessons")["new_list_new_disciple_lessons"] = list.ToEntityReference();
        if (scenario == "foreign child")
            child["new_tenantid"] = new EntityReference("account", Guid.NewGuid());

        var candidates = new Entity[] { new("account", tenant.Id), root, child, setting, audit, list };
        if (scenario != "no inventory")
        {
            var inventory = new
            {
                organization = "goodshepherd20",
                organizationId = "ec4d281b-bbe7-f111-8cce-00155d007916",
                runId = Guid.NewGuid(),
                capturedAt = DateTimeOffset.UtcNow,
                tenants = new { g001 = tenant.Id, g002 = Guid.NewGuid() },
                records = candidates.Where(row => scenario != "missing audit" || row != audit)
                    .Select(row => new { entity = row.LogicalName, id = row.Id, tenantCode = "g001" })
            };
            File.WriteAllText(Path.Combine(fixture.Root, "test-tenants", "g001.m2-created.json"),
                JsonSerializer.Serialize(inventory));
        }

        var lineCalls = 0;
        Task CleanLine(string channel, IReadOnlyList<string> users, CancellationToken ct)
        {
            lineCalls++;
            return Task.CompletedTask;
        }

        if (scenario == "exact")
        {
            await fixture.Service.CleanupAsync("g001", CleanLine, default);
            Assert.All(candidates, row => Assert.False(fixture.Sdk.Rows.ContainsKey((row.LogicalName, row.Id))));
            Assert.False(fixture.Sdk.Rows.ContainsKey((membership.LogicalName, membership.Id)));
            Assert.Equal(1, lineCalls);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("g001", CleanLine, default));
            Assert.All(candidates, row => Assert.True(fixture.Sdk.Rows.ContainsKey((row.LogicalName, row.Id))));
            Assert.Equal(0, lineCalls);
            Assert.Equal(0, fixture.Sdk.DeleteCount);
        }

        Entity Add(string logicalName)
        {
            var row = new Entity(logicalName, Guid.NewGuid()) { RowVersion = "23" };
            fixture.Sdk.Rows.Add((row.LogicalName, row.Id), row);
            return row;
        }
    }


    /// <summary>
    /// 同輪兩個獨立教會共用一個合成 Channel。兩份原清冊和唯一名額先被讀回，
    /// 再依序使用真正 F12 和宮格清理服務，確認清甲時乙及第三教會的原資源仍存在，
    /// 清乙後 SDK 全部主鍵及 LINE 宮格、alias、綁定與活動操作數都回原基線。
    /// </summary>
    [Fact]
    public async Task M2_SameChannelRound_ExactCleanupLeavesOtherChurchAndReturnsToBaseline()
    {
        using var fixture = new Fixture();
        fixture.Sdk.SeedRehearsalSlots();
        const string channel = "2012804957";
        const string otherUser = "U33333333333333333333333333333333";
        const string secondUser = "U22222222222222222222222222222222";
        var otherAccount = new Entity("account", Guid.NewGuid()) { RowVersion = "17", ["new_tenantcode"] = "g003" };
        fixture.Sdk.Rows.Add((otherAccount.LogicalName, otherAccount.Id), otherAccount);
        var baselineRows = fixture.Sdk.Rows.Keys.ToHashSet();
        var roundId = Guid.NewGuid();
        var first = fixture.Service.Create("g001", "同名測試教會", channel, [User], [], default);
        var second = fixture.Service.Create("g002", "同名測試教會", channel, [secondUser], [], default);
        Assert.NotEqual(first.TenantId, second.TenantId);

        Entity SlotFor(TestTenantManifest manifest)
        {
            var slotId = fixture.Sdk.Rows[("account", manifest.TenantId)]
                .GetAttributeValue<EntityReference>("new_channelslot").Id;
            return fixture.Sdk.Rows[("new_channelslot", slotId)];
        }

        var firstSlot = SlotFor(first);
        var secondSlot = SlotFor(second);
        Assert.NotEqual(firstSlot.Id, secondSlot.Id);
        Assert.Equal(firstSlot.GetAttributeValue<EntityReference>("new_channel").Id,
            secondSlot.GetAttributeValue<EntityReference>("new_channel").Id);

        var firstRows = AddInventory(first, "g001");
        var secondRows = AddInventory(second, "g002");
        var (client, provider) = TestTenantLineCleanupTests.SyntheticLineClient.Create(
            ("g001-main", "menu-first"), ("g002-main", "menu-second"), ("g003-main", "menu-baseline"));
        using var providerOwner = provider;
        using var budget = new TestTenantLineCleanupTests.SyntheticBudget();
        var cleanup = new TestTenantLineCleanup(client, budget, "GoodShepherd2", channel);
        provider.Bindings.Add(User, "menu-first");
        provider.Bindings.Add(secondUser, "menu-second");
        provider.Bindings.Add(otherUser, "menu-baseline");

        await fixture.Service.CleanupAsync("g001", (key, users, ct) =>
        {
            Assert.Equal(channel, key);
            Assert.Equal(User, Assert.Single(users));
            return cleanup.CleanupAsync("g001", users, ct);
        }, default);
        Assert.All(firstRows, key => Assert.False(fixture.Sdk.Rows.ContainsKey(key)));
        Assert.All(secondRows, key => Assert.True(fixture.Sdk.Rows.ContainsKey(key)));
        Assert.Equal(second.TenantId, SlotFor(second).GetAttributeValue<EntityReference>("new_tenant").Id);
        Assert.Equal<string>(["menu-baseline", "menu-second"], provider.Menus.Order(StringComparer.Ordinal));
        Assert.Equal("menu-second", provider.Bindings[secondUser]);

        await fixture.Service.CleanupAsync("g002", (key, users, ct) =>
        {
            Assert.Equal(channel, key);
            Assert.Equal(secondUser, Assert.Single(users));
            return cleanup.CleanupAsync("g002", users, ct);
        }, default);
        Assert.All(secondRows, key => Assert.False(fixture.Sdk.Rows.ContainsKey(key)));
        Assert.True(baselineRows.SetEquals(fixture.Sdk.Rows.Keys));
        Assert.Equal("17", fixture.Sdk.Rows[("account", otherAccount.Id)].RowVersion);
        Assert.Equal(2, fixture.Sdk.ReleaseCount);
        Assert.All(fixture.Sdk.Rows.Values.Where(row => row.LogicalName == "new_channelslot"), row =>
        {
            Assert.Null(row.GetAttributeValue<EntityReference>("new_tenant"));
            Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_slotstatus").Value);
        });
        Assert.Equal("g003-main", Assert.Single(provider.Aliases).RichMenuAliasId);
        Assert.Equal("menu-baseline", Assert.Single(provider.Menus));
        Assert.Equal(KeyValuePair.Create(otherUser, "menu-baseline"), Assert.Single(provider.Bindings));
        Assert.Equal(2, budget.Calls.Count);
        Assert.Equal(0, budget.ActiveOperations);
        Assert.Equal(0, provider.ActiveOperations);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "test-tenants", "g001.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "test-tenants", "g002.json")));

        // 每份精確清冊只供該教會讀取；加入真正讀回會檢查的父參照、狀態和 RowVersion。
        (string Entity, Guid Id)[] AddInventory(TestTenantManifest manifest, string code)
        {
            var tenant = new EntityReference("account", manifest.TenantId);
            var actor = manifest.Records.Single(record => record.EntityLogicalName == "contact");
            var node = new Entity("new_pastoralnode", Guid.NewGuid())
            {
                RowVersion = "21", ["new_tenantid"] = tenant, ["new_level"] = 1
            };
            var import = new Entity("new_importjob", Guid.NewGuid())
            {
                ["new_tenantid"] = tenant, ["new_requestedbycontactid"] = new EntityReference("contact", actor.Id),
                ["new_importtype"] = new OptionSetValue(100000000), ["new_jobstatus"] = new OptionSetValue(100000003),
                ["new_filehash"] = new string('A', 64)
            };
            var invite = new Entity("new_testinvite", Guid.NewGuid())
            {
                RowVersion = "22", ["new_tenant"] = tenant
            };
            foreach (var row in new[] { node, import, invite })
                fixture.Sdk.Rows.Add((row.LogicalName, row.Id), row);

            var inventory = new
            {
                organization = "goodshepherd20",
                organizationId = "ec4d281b-bbe7-f111-8cce-00155d007916",
                runId = roundId,
                capturedAt = DateTimeOffset.UtcNow,
                tenants = new { g001 = first.TenantId, g002 = second.TenantId },
                records = new[]
                {
                    new { entity = "account", id = tenant.Id, tenantCode = code },
                    new { entity = node.LogicalName, id = node.Id, tenantCode = code }
                }
            };
            File.WriteAllText(Path.Combine(fixture.Root, "test-tenants", code + ".m2-created.json"),
                JsonSerializer.Serialize(inventory));
            return manifest.Records.Select(record => (record.EntityLogicalName, record.Id))
                .Concat(new[] { (node.LogicalName, node.Id), (import.LogicalName, import.Id), (invite.LogicalName, invite.Id) })
                .ToArray();
        }
    }

    /// <summary>配到非預期 Channel 必須走正式釋放申請，刪除本次租戶，且回報失敗。</summary>
    [Fact]
    public void Create_ExpectChannelMismatch_ReleasedAndFails()
    {
        using var fixture = new Fixture();
        Assert.Throws<InvalidOperationException>(() => fixture.Service.Create("c201", "測試甲", "2012804966", [], [], default));
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName == "account");
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>正式配發器回待配發且完全沒有 slot／Channel 時，建立失敗仍須清除本次列，不能留下一個永遠無法解析 Channel 的清單。</summary>
    [Fact]
    public void Create_NoCapacity_RemovesUnallocatedTenantWithoutCallingLineOrRelease()
    {
        using var fixture = new Fixture();
        fixture.Sdk.RefuseAllocation = true;
        Assert.Throws<InvalidOperationException>(() => fixture.Service.Create("c201", "測試甲", null, [], [User], default));
        Assert.Empty(fixture.Sdk.Rows);
        Assert.False(File.Exists(fixture.Path));
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>缺 manifest 時不得呼叫 LINE 或任意 SDK 刪除，不能以租戶代碼直接廣域清理。</summary>
    [Fact]
    public async Task Cleanup_WithoutManifest_Refused()
    {
        using var fixture = new Fixture();
        var calls = 0;
        await Assert.ThrowsAsync<FileNotFoundException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => { calls++; return Task.CompletedTask; }, default));
        Assert.Equal(0, calls);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
    }

    /// <summary>完整建立後精確清理，無關同名租戶保留，名額回到可用基線。</summary>
    [Fact]
    public async Task CreateThenCleanup_OnlyOwnTenantAndReturnsToBaseline()
    {
        using var fixture = new Fixture();
        var other = new Entity("account", Guid.NewGuid()) { ["name"] = "測試甲", ["new_tenantcode"] = "c202" };
        fixture.Sdk.Rows.Add((other.LogicalName, other.Id), other);
        fixture.Service.Create("c201", "測試甲", null, [], [User], default);
        var calls = 0;
        await fixture.Service.CleanupAsync("c201", (channel, users, _) =>
        {
            Assert.Equal("2012804957", channel);
            Assert.Equal(User, Assert.Single(users));
            calls++;
            return Task.CompletedTask;
        }, default);
        Assert.Equal(1, calls);
        Assert.Same(other, fixture.Sdk.Rows[("account", other.Id)]);
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.False(File.Exists(fixture.Path));
        Assert.Empty(fixture.Sdk.Rows.Values.Where(row => row.LogicalName is "contact" or "new_role" or "new_roleassignment" or "new_slotrequest"));
    }

    /// <summary>LINE 真故障不繼續刪除 CRM 或釋放 Channel，清單保留供精確重跑。</summary>
    [Fact]
    public async Task Cleanup_LineFailure_PreservesManifestAndTenant()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("c201", "測試甲", null, [], [], default);
        var failure = new IOException("synthetic line fault");
        var actual = await Assert.ThrowsAsync<IOException>(() => fixture.Service.CleanupAsync("c201", (_, _, _) => Task.FromException(failure), default));
        Assert.Same(failure, actual);
        Assert.True(fixture.Sdk.Rows.ContainsKey(("account", manifest.TenantId)));
        Assert.True(File.Exists(fixture.Path));
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>清單列被改指其他租戶時整批拒絕，LINE 也不得先產生副作用。</summary>
    [Fact]
    public async Task Cleanup_ForeignParent_RejectsBeforeAnyMutation()
    {
        using var fixture = new Fixture();
        fixture.Service.Create("c201", "測試甲", null, [], [User], default);
        fixture.Sdk.Rows.Values.Single(row => row.LogicalName == "contact")["parentcustomerid"] = new EntityReference("account", Guid.NewGuid());
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("c201", (_, _, _) => { calls++; return Task.CompletedTask; }, default));
        Assert.Equal(0, calls);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
    }

    /// <summary>角色指派即使指向本租戶 Contact，只要 role 屬他租戶就必須整批拒絕，不能漏查後依 cascade 刪除。</summary>
    [Fact]
    public async Task Cleanup_ContactAssignmentHasForeignRole_RefusedBeforeLine()
    {
        using var fixture = new Fixture();
        fixture.Service.Create("c201", "測試甲", null, [], [User], default);
        var contact = fixture.Sdk.Rows.Values.Single(row => row.LogicalName == "contact");
        var foreign = new Entity("new_roleassignment", Guid.NewGuid())
        { ["new_contactid"] = contact.ToEntityReference(), ["new_roleid"] = new EntityReference("new_role", Guid.NewGuid()) };
        fixture.Sdk.Rows.Add((foreign.LogicalName, foreign.Id), foreign);
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("c201", (_, _, _) => { calls++; return Task.CompletedTask; }, default));
        Assert.Equal(0, calls);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
    }

    /// <summary>同步交易在中途失敗時由伺服器原子回滾，復原必讀回所有預先記錄 ID 均不存在才移除清單。</summary>
    [Fact]
    public void Create_TransactionFailure_RollsBackAndRemovesOnlyEmptyManifest()
    {
        using var fixture = new Fixture();
        fixture.Sdk.FailCreateAt = 2;
        Assert.Same(fixture.Sdk.TransactionFailure, Assert.Throws<FaultException<OrganizationServiceFault>>(
            () => fixture.Service.Create("c201", "測試甲", null, [], [User], default)));
        Assert.Empty(fixture.Sdk.Rows);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>已確認建立且遠端清理完成，本地 manifest 刪除失敗後可精確續跑；唯有完整正式 ID 全不存在才移除清單。</summary>
    [Fact]
    public async Task Cleanup_ConfirmedCreationAlreadyDeleted_RemovesRetainedManifest()
    {
        using var fixture = new Fixture();
        fixture.Service.Create("c201", "測試甲", null, [], [User], default);
        var retained = File.ReadAllBytes(fixture.Path);
        await fixture.Service.CleanupAsync("c201", static (_, _, _) => Task.CompletedTask, default);
        File.WriteAllBytes(fixture.Path, retained);
        await fixture.Service.CleanupAsync("c201", static (_, _, _) => throw new InvalidOperationException("LINE must not be called after confirmed cleanup."), default);
        Assert.False(File.Exists(fixture.Path));
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
    }

    /// <summary>已提交但回應遺失仍屬未知結果；建立不得立即清理，另一服務明確清理時才依持久化正式 ID 釋放。</summary>
    [Fact]
    public async Task Create_ResponseLostAfterCommit_RetainsManifestUntilExplicitCleanup()
    {
        using var fixture = new Fixture();
        fixture.Sdk.LoseNextCommitResponse = true;
        Assert.Throws<IOException>(() => fixture.Service.Create("c201", "測試甲", null, [], [User], default));
        var persisted = TestTenantManifest.Load(fixture.Root, "goodshepherd20", "c201");
        Assert.All(persisted.Records, record => Assert.True(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
        Assert.Equal(0, fixture.Sdk.DeleteCount);

        await fixture.Service.CleanupAsync("c201", (_, _, _) => Task.CompletedTask, default);

        Assert.All(persisted.Records, record => Assert.False(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>伺服器尚未提交便逾時時保留同一原始例外與全部正式 ID；以同步閘門延遲交易，沒有遺留背景工作。</summary>
    [Fact]
    public void Create_TimeoutBeforeLateCommit_PreservesOriginalFailureAndManifest()
    {
        using var fixture = new Fixture();
        var failure = new TimeoutException("synthetic timeout before late commit");
        fixture.Sdk.NextSubmissionFailure = failure;

        Assert.Same(failure, Assert.Throws<TimeoutException>(
            () => fixture.Service.Create("c201", "測試甲", null, [], [User], default)));

        var persisted = TestTenantManifest.Load(fixture.Root, "goodshepherd20", "c201");
        var submitted = Assert.IsType<ExecuteTransactionRequest>(fixture.Sdk.DeferredTransaction).Requests
            .Cast<CreateRequest>().Select(request => (request.Target.LogicalName, request.Target.Id)).ToHashSet();
        Assert.Equal(6, persisted.Records.Count);
        Assert.Equal(submitted.Count, persisted.Records.Count);
        Assert.All(persisted.Records, record => Assert.Contains((record.EntityLogicalName, record.Id), submitted));
        Assert.Empty(fixture.Sdk.Rows);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
    }

    /// <summary>即使程序重啟且所有正式 ID 目前不可見，未知清單仍不可視為空交易刪除；斷言零 LINE／SDK 變更及原檔保留。</summary>
    [Fact]
    public async Task Cleanup_UnknownCreationStillInvisible_RetainsManifestAcrossServiceInstances()
    {
        using var fixture = new Fixture();
        TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", "c201", [
            new TestTenantRecordId("account", Guid.Parse("20100000-0000-0000-0000-000000000001")),
            new TestTenantRecordId("new_slotrequest", Guid.Parse("20100000-0000-0000-0000-000000000002"))
        ]).Save(fixture.Root);
        var before = File.ReadAllBytes(fixture.Path);
        var lineCalls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => { lineCalls++; return Task.CompletedTask; }, default));

        Assert.Equal(before, File.ReadAllBytes(fixture.Path));
        Assert.Equal(0, lineCalls);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>逾時後由測試閘門真正提交原交易，再以新服務載入磁碟清單精確清理；同名不同 ID 租戶保留且名額歸零。</summary>
    [Fact]
    public async Task Cleanup_LateCommitAfterTimeout_ResumesWithExactPersistedIds()
    {
        using var fixture = new Fixture();
        fixture.Sdk.NextSubmissionFailure = new TimeoutException("synthetic delayed server commit");
        Assert.Throws<TimeoutException>(() => fixture.Service.Create("c201", "測試甲", null, [], [User], default));
        var persisted = TestTenantManifest.Load(fixture.Root, "goodshepherd20", "c201");
        var before = File.ReadAllBytes(fixture.Path);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => throw new InvalidOperationException("Invisible tenant cannot call LINE"), default));
        Assert.Equal(before, File.ReadAllBytes(fixture.Path));
        fixture.Sdk.CompleteDeferredCommit();
        var other = new Entity("account", Guid.NewGuid()) { ["name"] = "測試甲", ["new_tenantcode"] = "c202" };
        fixture.Sdk.Rows.Add((other.LogicalName, other.Id), other);
        Assert.All(persisted.Records, record => Assert.True(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
        var lineCalls = 0;

        await fixture.Service.CleanupAsync("c201", (channel, users, _) =>
        {
            Assert.Equal("2012804957", channel);
            Assert.Equal(User, Assert.Single(users));
            lineCalls++;
            return Task.CompletedTask;
        }, default);

        Assert.Equal(1, lineCalls);
        Assert.All(persisted.Records, record => Assert.False(fixture.Sdk.Rows.ContainsKey((record.EntityLogicalName, record.Id))));
        Assert.Same(other, fixture.Sdk.Rows[("account", other.Id)]);
        Assert.Null(fixture.Sdk.DeferredTransaction);
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>一般 SDK fault 不是 ExecuteTransactionFault，不能證明已回滾；保留同一例外及清單，不立即清理或釋放。</summary>
    [Fact]
    public void Create_GenericSdkFault_DoesNotCertifyRollback()
    {
        using var fixture = new Fixture();
        var failure = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220891 });
        fixture.Sdk.NextSubmissionFailure = failure;

        Assert.Same(failure, Assert.Throws<FaultException<OrganizationServiceFault>>(
            () => fixture.Service.Create("c201", "測試甲", null, [], [], default)));

        Assert.True(File.Exists(fixture.Path));
        Assert.Equal(4, TestTenantManifest.Load(fixture.Root, "goodshepherd20", "c201").Records.Count);
        Assert.Empty(fixture.Sdk.Rows);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>程序重啟後只接受已落盤的未送出或正式回滾證據執行空清理，確認零 LINE、零遠端刪除及精確移除清單。</summary>
    [Theory]
    [InlineData("notSubmitted")]
    [InlineData("rolledBack")]
    public async Task Cleanup_ProvenNoCommitAcrossServiceInstances_RemovesOnlyEmptyManifest(string outcome)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fixture.Path)!);
        File.WriteAllText(fixture.Path, $$"""
            {"version":2,"organization":"goodshepherd20","product":"GoodShepherd2","code":"c201","creationOutcome":"{{outcome}}","records":[
            {"entity":"account","id":"20100000-0000-0000-0000-000000000001"},
            {"entity":"new_slotrequest","id":"20100000-0000-0000-0000-000000000002"}]}
            """);

        await fixture.Service.CleanupAsync("c201", (_, _, _) => throw new InvalidOperationException("Empty cleanup cannot call LINE"), default);

        Assert.False(File.Exists(fixture.Path));
        Assert.Empty(fixture.Sdk.Rows);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>呼叫端在送出前已取消時不保存清單也不送 SDK 交易；取消來源維持原 token，沒有不確定寫入。</summary>
    [Fact]
    public void Create_PreSubmitCancellation_DoesNotSendOrLeaveManifest()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = Assert.Throws<OperationCanceledException>(() => fixture.Service.Create(
            "c201", "測試甲", null, [], [], cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(fixture.Sdk.Rows);
        Assert.Null(fixture.Sdk.DeferredTransaction);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>同步提交有完整回應後 caller 才取消，應先記錄已確認結果再精確復原；不能誤當未知而留下租戶。</summary>
    [Fact]
    public void Create_CancellationAfterConfirmedCommit_RecoversBeforeRethrowing()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Sdk.AfterCommit = () => cancellation.Cancel();

        var failure = Assert.Throws<OperationCanceledException>(() => fixture.Service.Create(
            "c201", "測試甲", null, [], [User], cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName is "account" or "contact" or "new_role" or "new_roleassignment" or "new_slotrequest");
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>明確 SDK 交易回滾後讀回故障必須聚合原 fault 與清理故障；重啟服務再清理只依落盤回滾證據移除空清單。</summary>
    [Fact]
    public async Task Create_KnownRollbackCleanupFailure_PreservesBothFailuresAndDurableRecovery()
    {
        using var fixture = new Fixture();
        fixture.Sdk.FailCreateAt = 2;
        var cleanupFailure = new IOException("synthetic recovery read failure");
        fixture.Sdk.AfterRollback = () => fixture.Sdk.RetrieveFailure = cleanupFailure;

        var failure = Assert.Throws<AggregateException>(() => fixture.Service.Create(
            "c201", "測試甲", null, [], [User], default));

        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Same(fixture.Sdk.TransactionFailure, failure.InnerExceptions[0]);
        Assert.Same(cleanupFailure, failure.InnerExceptions[1]);
        Assert.Empty(fixture.Sdk.Rows);
        Assert.True(File.Exists(fixture.Path));
        Assert.Equal(TestTenantCreationOutcome.RolledBack,
            TestTenantManifest.Load(fixture.Root, "goodshepherd20", "c201").CreationOutcome);
        fixture.Sdk.RetrieveFailure = null;
        await fixture.Service.CleanupAsync("c201", (_, _, _) => throw new InvalidOperationException("LINE must not be used"), default);
        Assert.False(File.Exists(fixture.Path));
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.Equal(0, fixture.Sdk.ReleaseCount);
    }

    /// <summary>無指定期望值時保留 F3 的實際配發結果，由命令白名單核對，不能替呼叫端改成第一個 Channel。</summary>
    [Fact]
    public void Create_ChannelValidationUsesAllocatedIdentityAndRecoversRejectedChannel()
    {
        using var fixture = new Fixture();
        string? observed = null;
        fixture.Service.Create("c201", "測試甲", null, [], [], default, channel => observed = channel);
        Assert.Equal("2012804957", observed);
        Assert.Equal(observed, fixture.Service.ReadChannelKey("c201", default));
    }

    /// <summary>配發結果不在命令核定清單時，原始驗證錯誤須保留並精確釋放本次租戶。</summary>
    [Fact]
    public void Create_UnapprovedAllocatedChannel_RecoversBeforeFailure()
    {
        using var fixture = new Fixture();
        var failure = new InvalidDataException("synthetic channel refused");
        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => fixture.Service.Create(
            "c201", "測試甲", null, [], [], default, _ => throw failure)));
        Assert.False(File.Exists(fixture.Path));
        Assert.Equal(1, fixture.Sdk.ReleaseCount);
    }

    /// <summary>撤銷未用邀請後須重新盤點並清除已完成加入的會友；LINE 僅收到第二份完整快照的使用者。</summary>
    [Fact]
    public async Task Cleanup_RevokesInviteAndRefreshesJoinedContactBeforeLine()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("c201", "測試甲", null, [], [], default);
        var invite = new Entity("new_testinvite", Guid.NewGuid())
        { RowVersion = "1", ["new_tenant"] = new EntityReference("account", manifest.TenantId) };
        fixture.Sdk.Rows.Add((invite.LogicalName, invite.Id), invite);
        fixture.Sdk.AfterUpdate = _ =>
        {
            var joined = new Entity("contact", Guid.NewGuid())
            { ["parentcustomerid"] = new EntityReference("account", manifest.TenantId), ["new_lineid"] = User };
            fixture.Sdk.Rows.Add((joined.LogicalName, joined.Id), joined);
        };
        var calls = 0;
        await fixture.Service.CleanupAsync("c201", (_, users, _) =>
        {
            calls++;
            Assert.Equal(User, Assert.Single(users));
            Assert.NotNull(invite.GetAttributeValue<DateTime?>("new_usedon"));
            return Task.CompletedTask;
        }, default);
        Assert.Equal(1, calls);
        Assert.Equal(1, fixture.Sdk.UpdateCount);
        Assert.False(File.Exists(fixture.Path));
        Assert.DoesNotContain(fixture.Sdk.Rows.Values, row => row.LogicalName is "contact" or "new_testinvite");
    }

    /// <summary>第二輪仍有新未用邀請時有界停止；不能無限重試，也不能先呼叫 LINE 或刪資料。</summary>
    [Fact]
    public async Task Cleanup_ContinuouslyChangingInvites_StopsAfterOneRevocation()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("c201", "測試甲", null, [], [], default);
        var invite = new Entity("new_testinvite", Guid.NewGuid())
        { RowVersion = "1", ["new_tenant"] = new EntityReference("account", manifest.TenantId) };
        fixture.Sdk.Rows.Add((invite.LogicalName, invite.Id), invite);
        fixture.Sdk.AfterUpdate = _ =>
        {
            var added = new Entity("new_testinvite", Guid.NewGuid())
            { RowVersion = "1", ["new_tenant"] = new EntityReference("account", manifest.TenantId) };
            fixture.Sdk.Rows.Add((added.LogicalName, added.Id), added);
        };
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => { calls++; return Task.CompletedTask; }, default));
        Assert.Equal(0, calls);
        Assert.Equal(1, fixture.Sdk.UpdateCount);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.True(File.Exists(fixture.Path));
    }

    /// <summary>邀請缺少版本時必須在任何更新或 LINE 副作用前拒絕，不能退回無條件標記已用。</summary>
    [Fact]
    public async Task Cleanup_InviteMissingRowVersion_RefusedBeforeMutation()
    {
        using var fixture = new Fixture();
        var manifest = fixture.Service.Create("c201", "測試甲", null, [], [], default);
        var invite = new Entity("new_testinvite", Guid.NewGuid())
        { ["new_tenant"] = new EntityReference("account", manifest.TenantId) };
        fixture.Sdk.Rows.Add((invite.LogicalName, invite.Id), invite);
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => { calls++; return Task.CompletedTask; }, default));
        Assert.Equal(0, calls);
        Assert.Equal(0, fixture.Sdk.UpdateCount);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.True(File.Exists(fixture.Path));
    }

    /// <summary>caller 在撤銷交易返回時取消，保留可續跑清單；重跑使用已用邀請，不遺棄或重做原 CAS。</summary>
    [Fact]
    public async Task Cleanup_CancellationAfterRevocation_RetainsManifestAndCanResume()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var manifest = fixture.Service.Create("c201", "測試甲", null, [], [], default);
        var invite = new Entity("new_testinvite", Guid.NewGuid())
        { RowVersion = "1", ["new_tenant"] = new EntityReference("account", manifest.TenantId) };
        fixture.Sdk.Rows.Add((invite.LogicalName, invite.Id), invite);
        fixture.Sdk.AfterUpdate = _ => cancellation.Cancel();
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.CleanupAsync("c201",
            (_, _, _) => { calls++; return Task.CompletedTask; }, cancellation.Token));
        Assert.Equal(0, calls);
        Assert.Equal(0, fixture.Sdk.DeleteCount);
        Assert.True(File.Exists(fixture.Path));
        await fixture.Service.CleanupAsync("c201", (_, _, _) => Task.CompletedTask, default);
        Assert.Equal(1, fixture.Sdk.UpdateCount);
        Assert.False(File.Exists(fixture.Path));
    }

    /// <summary>fixture 唯一擁有記憶體 SDK 與隨機暫存根；不存在外部 client 或背景工作。</summary>
    private sealed class Fixture : IDisposable
    {
        /// <summary>案例獨占的隨機本地根，僅儲存合成正式 ID manifest，不使用真實個資。</summary>
        internal string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "f12-" + Guid.NewGuid().ToString("N"));
        /// <summary>真 manifest writer 使用的固定 c201 路徑，供案例驗證失敗保留及成功刪除。</summary>
        internal string Path => System.IO.Path.Combine(Root, "test-tenants", "c201.json");
        /// <summary>案例唯一擁有的記憶體 SDK；沒有外部連線或背景活動。</summary>
        internal MemorySdk Sdk { get; } = new();
        /// <summary>每次借用同一案例 SDK 的真服務，所有可變資料仍由本 fixture 限定。</summary>
        internal TestTenantService Service => new(Sdk, "goodshepherd20", "GoodShepherd2", Root);
        /// <summary>所有作業返回後先清空記憶體列、待提交交易與 callback 參照，再刪案例自己建立的隨機目錄。</summary>
        public void Dispose() { Sdk.Clear(); if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
    }

    /// <summary>僅模擬正式 SDK 的 ID、範圍查詢與同步配發；真服務仍擁有安全驗證及清理順序。</summary>
    private sealed class MemorySdk : IOrganizationService
    {
        /// <summary>依實體及資料庫主鍵保留合成正式列；同名不同 ID 不覆寫。</summary>
        internal Dictionary<(string Entity, Guid Id), Entity> Rows { get; } = new();
        /// <summary>模擬正式 F3 釋放申請次數，不能由刪除 account 直接湊出基線。</summary>
        internal int ReleaseCount { get; private set; }
        /// <summary>精確刪除次數，範圍拒絕時必須維持零。</summary>
        internal int DeleteCount { get; private set; }
        /// <summary>指定第幾次 Create 拋錯，由外層合成交易回滾，零表示不注入。</summary>
        internal int FailCreateAt { get; set; }
        /// <summary>下一筆交易已提交後遺失回應，用以驗證真服務寫前主鍵清單。</summary>
        internal bool LoseNextCommitResponse { get; set; }
        /// <summary>下一筆提交在伺服器執行前回報此原始例外；交易保留給測試明確開啟閘門，沒有背景計時或 task。</summary>
        internal Exception? NextSubmissionFailure { get; set; }
        /// <summary>尚未提交的完整原 SDK 交易，只活到案例明確提交或 fixture Dispose 清空，不跨案例保存。</summary>
        internal ExecuteTransactionRequest? DeferredTransaction { get; private set; }
        /// <summary>以正式 ExecuteTransactionFault 表示整筆已回滾，而非用傳輸 IOException 假冒已確認的伺服器結果。</summary>
        internal FaultException<OrganizationServiceFault> TransactionFailure { get; } = new(
            new ExecuteTransactionFault { ErrorCode = unchecked((int)0x80040265), FaultedRequestIndex = 1 });
        /// <summary>只對精確 Retrieve 注入原始故障，用於驗證清理失敗不覆蓋建立失敗。</summary>
        internal Exception? RetrieveFailure { get; set; }
        /// <summary>同步提交完畢但回應尚未返回時只呼叫一次，模擬 caller 取消；使用後立即解除 closure。</summary>
        internal Action? AfterCommit { get; set; }
        /// <summary>整批回滾完成後注入讀回故障，仍由真服務持有原始 SDK fault。</summary>
        internal Action? AfterRollback { get; set; }
        /// <summary>同步配發器回待配發且不建立任何 Channel／slot lookup 的容量耗盡注入。</summary>
        internal bool RefuseAllocation { get; set; }
        /// <summary>僅在已套用單筆同步更新後注入有界競賽或取消，不建立背景工作。</summary>
        internal Action<Entity>? AfterUpdate { get; set; }
        /// <summary>實際更新次數，證明撤銷沒有無界重試。</summary>
        internal int UpdateCount { get; private set; }
        /// <summary>本案例最近的正式帳戶讀取欄位複本，用於確認保留標記由實際 SDK 查詢取得。</summary>
        internal string[] LastAccountColumns { get; private set; } = [];
        private int creates;
        private readonly Guid channel = Guid.NewGuid();
        private readonly Guid slot = Guid.NewGuid();

        /// <summary>同輪兩教會案例專用的兩個名額基線；每筆名額以正式主鍵分開，未配發前沒有擁有者。</summary>
        internal void SeedRehearsalSlots()
        {
            Rows.Add(("new_linechannel", channel), new Entity("new_linechannel", channel)
            {
                ["new_product"] = "GoodShepherd2", ["new_channelid"] = "2012804957"
            });
            foreach (var slotId in new[] { slot, Guid.NewGuid() })
                Rows.Add(("new_channelslot", slotId), MakeSlot(slotId, null));
        }

        /// <summary>只根據名額正式 ID 和目前擁有者構建合成資料，釋放後還原可回收狀態。</summary>
        private Entity MakeSlot(Guid slotId, EntityReference? owner) => new("new_channelslot", slotId)
        {
            ["new_channel"] = new EntityReference("new_linechannel", channel), ["new_tenant"] = owner,
            ["new_slotstatus"] = new OptionSetValue(owner is null ? 100000000 : 100000001), ["new_usedrichmenus"] = 0
        };

        /// <summary>保存 caller 指定正式主鍵並模擬配發／釋放結果；不代做產品範圍驗證。</summary>
        public Guid Create(Entity entity)
        {
            creates++;
            if (creates == FailCreateAt) throw TransactionFailure;
            entity.Id = entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
            if (entity.LogicalName == "new_rolepermission") entity["statecode"] = new OptionSetValue(0);
            Rows.Add((entity.LogicalName, entity.Id), entity);
            if (entity.LogicalName == "new_slotrequest")
            {
                var account = Rows[("account", entity.GetAttributeValue<EntityReference>("new_tenant").Id)];
                var releasing = entity.GetAttributeValue<OptionSetValue>("new_operation").Value == 100000001;
                if (!releasing && RefuseAllocation)
                {
                    entity["new_result"] = new OptionSetValue(100000001);
                    return entity.Id;
                }
                entity["new_result"] = new OptionSetValue(releasing ? 100000004 : 100000000);
                entity["new_channel"] = new EntityReference("new_linechannel", channel);
                var slotId = releasing
                    ? account.GetAttributeValue<EntityReference>("new_channelslot").Id
                    : Rows.Values.FirstOrDefault(row => row.LogicalName == "new_channelslot" &&
                        row.GetAttributeValue<EntityReference>("new_tenant") is null)?.Id ?? slot;
                entity["new_slot"] = new EntityReference("new_channelslot", slotId);
                account["new_channelslot"] = releasing ? null : new EntityReference("new_channelslot", slotId);
                Rows[("new_channelslot", slotId)] = MakeSlot(slotId, releasing ? null : account.ToEntityReference());
                Rows[("new_linechannel", channel)] = new Entity("new_linechannel", channel)
                { ["new_product"] = "GoodShepherd2", ["new_channelid"] = "2012804957" };
                if (releasing) ReleaseCount++;
            }
            return entity.Id;
        }

        /// <summary>只依精確實體與主鍵讀取；可注入原始讀回故障，不存在時回正式 ObjectDoesNotExist fault 供真服務分類。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (RetrieveFailure is not null) throw RetrieveFailure;
            if (entityName == "account") LastAccountColumns = columnSet.Columns.ToArray();
            return Rows.TryGetValue((entityName, id), out var row)
                ? row : throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 });
        }
        /// <summary>解讀真服務的完整 AND／OR 條件，不用固定回傳清單掩蓋漏查跨租戶指派。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var expression = (QueryExpression)query;
            var result = new EntityCollection();
            foreach (var row in Rows.Values.Where(row => row.LogicalName == expression.EntityName && Matches(row, expression.Criteria)))
                result.Entities.Add(row);
            return result;
        }
        /// <summary>只模擬案例使用的 Equal／In 及巢狀 AND／OR，保留 lookup 的正式 ID 比較。</summary>
        private static bool Matches(Entity row, FilterExpression filter)
        {
            var matches = filter.Conditions.Select(condition =>
            {
                var actual = condition.AttributeName.EndsWith("id", StringComparison.Ordinal) && condition.AttributeName == row.LogicalName + "id"
                ? row.Id : row.Attributes.TryGetValue(condition.AttributeName, out var value) ? value switch
                { EntityReference reference => reference.Id, OptionSetValue choice => choice.Value, _ => value } : null;
                return condition.Operator == ConditionOperator.In ? condition.Values.Contains(actual) : Equals(actual, condition.Values.SingleOrDefault());
            }).Concat(filter.Filters.Select(child => Matches(row, child)));
            return filter.FilterOperator == LogicalOperator.Or ? matches.Any(match => match) : matches.All(match => match);
        }
        /// <summary>回已發布試用 choice 及逐項交易回應；明確子項失敗還原快照，傳輸逾時則保留完整交易供同步閘門後續提交。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse { Results = { ["Detail"] = new OrganizationDetail
                { UniqueName = "goodshepherd20", OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") } } };
            if (request is RetrieveEntityRequest { LogicalName: "new_rolepermission" })
            {
                var key = new EntityKeyMetadata { LogicalName = "new_ak_rolepermission",
                    KeyAttributes = ["new_feature", "new_operation", "new_roleid", "new_scope"] };
                typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
                var entity = new EntityMetadata();
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(entity, new[] { key });
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } };
            }
            if (request is RetrieveAttributeRequest)
            {
                var metadata = new PicklistAttributeMetadata
                { OptionSet = new OptionSetMetadata { Options = { new OptionMetadata(new Label("試用中", 1028), 912) } } };
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = metadata } };
            }
            if (request is ExecuteTransactionRequest transaction)
            {
                if (NextSubmissionFailure is { } submissionFailure)
                {
                    NextSubmissionFailure = null;
                    DeferredTransaction = transaction;
                    throw submissionFailure;
                }
                var before = Rows.ToDictionary(pair => pair.Key, pair => Copy(pair.Value));
                var previousRelease = ReleaseCount;
                var responses = new OrganizationResponseCollection();
                try { foreach (var child in transaction.Requests) responses.Add(Execute(child)); }
                catch
                {
                    Rows.Clear();
                    foreach (var pair in before) Rows.Add(pair.Key, pair.Value);
                    ReleaseCount = previousRelease;
                    AfterRollback?.Invoke();
                    throw;
                }
                var afterCommit = AfterCommit;
                AfterCommit = null;
                afterCommit?.Invoke();
                if (LoseNextCommitResponse)
                {
                    LoseNextCommitResponse = false;
                    throw new IOException("synthetic response loss after commit");
                }
                return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
            }
            if (request is CreateRequest create) return new CreateResponse { Results = { ["id"] = Create(create.Target) } };
            if (request is RemoveMemberListRequest remove)
            {
                var membership = Rows.Values.Single(row => row.LogicalName == "listmember" &&
                    row.GetAttributeValue<EntityReference>("listid")?.Id == remove.ListId &&
                    row.GetAttributeValue<Guid>("entityid") == remove.EntityId);
                Delete(membership.LogicalName, membership.Id);
                return new RemoveMemberListResponse();
            }
            if (request is DeleteRequest delete)
            {
                if (delete.Target.LogicalName is "new_sendrecord" or "list" or "new_pastoralnode" or "new_auditentry" or "new_tenantsetting")
                {
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
                    if (Rows[(delete.Target.LogicalName, delete.Target.Id)].RowVersion != delete.Target.RowVersion)
                        throw TransactionFailure;
                }
                if (delete.Target.LogicalName == "list")
                {
                    Assert.DoesNotContain(Rows.Values, row => row.LogicalName == "listmember" &&
                        row.GetAttributeValue<EntityReference>("listid")?.Id == delete.Target.Id);
                    Assert.DoesNotContain(Rows.Values, row => row.LogicalName == "contact" &&
                        row.GetAttributeValue<EntityReference>("new_cell_list_contact")?.Id == delete.Target.Id);
                }
                if (delete.Target.LogicalName == "new_pastoralnode")
                    Assert.DoesNotContain(Rows.Values, row => row.LogicalName == "new_pastoralnode" &&
                        row.GetAttributeValue<EntityReference>("new_parentnodeid")?.Id == delete.Target.Id);
                if (delete.Target.LogicalName == "contact")
                    Assert.DoesNotContain(Rows.Values, row => row.LogicalName == "new_importjob" &&
                        row.GetAttributeValue<EntityReference>("new_requestedbycontactid")?.Id == delete.Target.Id);
                Delete(delete.Target.LogicalName, delete.Target.Id);
                return new DeleteResponse();
            }
            if (request is UpdateRequest update)
            {
                // fake 只執行 CAS，產品若退成無條件 Update，即使最後清理結果相同仍須失敗。
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.False(string.IsNullOrWhiteSpace(update.Target.RowVersion));
                Assert.Equal(Rows[(update.Target.LogicalName, update.Target.Id)].RowVersion, update.Target.RowVersion);
                Update(update.Target);
                return new UpdateResponse();
            }
            throw new NotSupportedException();
        }
        /// <summary>由案例同步提交先前已送出但回報逾時的原交易；提交一次即清除候選，避免睡眠與排程時序造成假紅綠。</summary>
        internal void CompleteDeferredCommit()
        {
            var transaction = DeferredTransaction ?? throw new InvalidOperationException("No delayed transaction exists.");
            DeferredTransaction = null;
            Execute(transaction);
        }

        /// <summary>fixture 結束時釋放所有合成資料、待提交交易及 callback 參照；不發送或補做任何 SDK 作業。</summary>
        internal void Clear()
        {
            Rows.Clear();
            DeferredTransaction = null;
            NextSubmissionFailure = null;
            RetrieveFailure = null;
            AfterCommit = null;
            AfterRollback = null;
            AfterUpdate = null;
        }

        /// <summary>只複製 fake 交易私有候選，不保留下一交易會原地修改的 Attribute 字典。</summary>
        private static Entity Copy(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
            foreach (var pair in row.Attributes) copy[pair.Key] = pair.Value;
            return copy;
        }
        /// <summary>套用本次 CAS 欄位後再觸發同步故障注入，讓真服務的第二次盤點與取消判斷可被觀察。</summary>
        public void Update(Entity entity)
        {
            foreach (var pair in entity.Attributes) Rows[(entity.LogicalName, entity.Id)][pair.Key] = pair.Value;
            UpdateCount++;
            AfterUpdate?.Invoke(entity);
        }
        /// <summary>只刪指定主鍵，不以名稱或父範圍模擬 cascade；因此遺漏的子列會留在決定性斷言中。</summary>
        public void Delete(string entityName, Guid id) { Rows.Remove((entityName, id)); DeleteCount++; }
        /// <summary>案例不接受關聯捷徑，避免假 SDK 替產品默默建立未追蹤資料。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>案例不接受解除關聯捷徑，清理必須經真服務明列正式 ID。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
