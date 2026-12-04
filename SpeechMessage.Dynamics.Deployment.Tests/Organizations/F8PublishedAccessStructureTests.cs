/*
檔案整體說明
目的與定位：以三個核定測試組織已發布的 Dataverse 結構驗收 F8 四張權限與稽核表及索引。
主要功能與流程：先從每個組織的 phase 1–8 結構取出 F8 四張表與原有相依實體，逐一確認索引名稱、唯一性、擁有權及欄位。在僅供本案例使用的 Verify 候選內加入精確條件刪除能力期待，再透過既有已發布 Verify 一併讀回；不修改正式 FS 佈署計畫或遠端結構。合成測試修改完整候選，證明重複、缺漏或索引錯誤無法入場。
使用邊界與維護：只有實機案例讀部署 User Secrets。每次只借一個已核定組織的專用租約，在下一次連線前確定關閉。同步 SDK 沿用同一已發布 Verify 在 FS 驗過的單次三分鐘傳輸上限；每組織另有三分鐘合作期限，只有當次租約排空才換下一個，絕不重試或合併部分證據。失敗只標固定階段與核定組織別名。共用診斷只保留安全資訊。權限判定、稽核寫入和清理另由資料驗收負責。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Organizations;

/// <summary>保護 F8 四表及索引結構驗收的明確組織和唯讀範圍。</summary>
public sealed class F8PublishedAccessStructureTests(ITestOutputHelper output)
{
    private static readonly TimeSpan MetadataReadBudget = TimeSpan.FromMinutes(3);
    private static readonly (string Table, string Key, string Owner, string[] KeyColumns)[] RequiredTables =
    [
        ("new_role", "new_ak_role", "UserOwned", ["new_tenantid", "new_code"]),
        ("new_rolepermission", "new_ak_rolepermission", "UserOwned", ["new_roleid", "new_feature", "new_operation", "new_scope"]),
        ("new_roleassignment", "new_ak_roleassignment", "UserOwned", ["new_contactid", "new_roleid"]),
        ("new_auditentry", "new_ak_auditevent", "OrganizationOwned", ["new_tenantid", "new_eventid"])
    ];

    /// <summary>三個組織的分層清單都須包含相同四張 F8 表及各自的正式索引。</summary>
    [Theory]
    [InlineData("goodshepherd20")]
    [InlineData("construction")]
    [InlineData("association")]
    public void F8Schema_ContainsAllFourExactTableAndKeyPairs(string organization)
    {
        var definition = LoadLayer(DeploymentCli.FindRepositoryRoot(), organization);
        SchemaFiles.Validate(definition);
        RequireLayer(definition);
    }

    /// <summary>已發布 Verify 必須攜帶三張可清理表的精確樂觀併行要求，不可由空白預設跳過判定。</summary>
    [Theory]
    [InlineData("new_rolepermission")]
    [InlineData("new_roleassignment")]
    [InlineData("new_auditentry")]
    public void F8Schema_PublishedVerificationPinsDeleteCapability(string table)
    {
        var definition = LoadLayer(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        Assert.True(definition.Entities.Single(entity => entity.LogicalName == table).OptimisticConcurrency);
        // 不要求未由本案例做條件刪除的角色表順帶改變能力。
        Assert.Null(definition.Entities.Single(entity => entity.LogicalName == "new_role").OptimisticConcurrency);
    }

    /// <summary>注入相同表兩次、刪除或替換索引，以及缺失／拒絕精確版本能力，必須在組態和 SDK 之前拒絕。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("missing-key")]
    [InlineData("other-key")]
    [InlineData("wrong-key-column")]
    [InlineData("capability-absent")]
    [InlineData("capability-false")]
    public void F8Schema_RejectsAnIncompleteOrUnexpectedSet(string problem)
    {
        var schema = LoadLayer(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var entities = schema.Entities.ToArray();
        int roleIndex = Array.FindIndex(entities, entity => entity.LogicalName == "new_role");
        var role = entities[roleIndex];
        int permissionIndex = Array.FindIndex(entities, entity => entity.LogicalName == "new_rolepermission");
        var permission = entities[permissionIndex];
        if (problem == "capability-absent") entities[permissionIndex] = permission with { OptimisticConcurrency = null };
        if (problem == "capability-false") entities[permissionIndex] = permission with { OptimisticConcurrency = false };
        entities[roleIndex] = problem switch
        {
            "duplicate" => permission,
            "missing-key" => role with { Keys = [] },
            "other-key" => role with { Keys = [permission.Keys.Single()] },
            "wrong-key-column" => role with { Keys = [role.Keys.Single() with { Attributes = ["new_name"] }] },
            "capability-absent" or "capability-false" => role,
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };
        Assert.Throws<InvalidDataException>(() => RequireLayer(schema with { Entities = entities }));
    }

    /// <summary>模擬 WCF 單次回應超過舊 30 秒、仍小於已確認可用上限；不做遠端 I/O 或真實等待。</summary>
    [Fact]
    public void F8PublishedBudget_AllowsBoundedFullMetadataRead()
    {
        var responseTime = TimeSpan.FromSeconds(45);
        TimeSpan configured = default;
        var result = ReadPublishedWithBudget((timeout, token) =>
        {
            configured = timeout;
            token.ThrowIfCancellationRequested();
            if (timeout < responseTime) throw new TimeoutException("Synthetic WCF RequestChannel timeout.");
            return 1;
        }, CancellationToken.None);
        Assert.Equal(1, result);
        Assert.InRange(configured, responseTime, TimeSpan.FromMinutes(3));
    }

    /// <summary>傳輸逾時原樣傳出且不自動重試；封閉取消前不得啟動該組織的任何讀取。</summary>
    [Fact]
    public void F8PublishedBudget_DoesNotRetryTransportOrOpenAfterCancellation()
    {
        var expected = new TimeoutException("Synthetic WCF RequestChannel timeout.");
        int calls = 0;
        int Fail(TimeSpan _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            throw expected;
        }
        Assert.Same(expected, Assert.Throws<TimeoutException>(() => ReadPublishedWithBudget(Fail, CancellationToken.None)));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ReadPublishedWithBudget(Fail, cancelled.Token));
        Assert.Equal(1, calls);
    }

    /// <summary>明確選取 F8 後，以既有 Verify 讀回三個測試組織的已發布四表、Active 索引與三張精確版本能力。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F8")]
    public async Task F8_PublishedTablesAndActiveKeys_MatchEachTestOrganization()
    {
        string root = DeploymentCli.FindRepositoryRoot();
        string artifacts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f8-live", Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(artifacts);
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(artifacts, "Logs"), outputOptions: new(true, false));
        string stage = "local-schema";
        string organization = "not-opened";
        try
        {
            string[] names = ["goodshepherd20", "construction", "association"];
            var scopes = names.Select(name => LoadLayer(root, name)).ToArray();
            foreach (var schema in scopes)
            {
                SchemaFiles.Validate(schema);
                RequireLayer(schema);
            }
            var catalog = OrganizationCatalog.Load(root);
            var targets = names.Select(catalog.GetTest).ToArray();
            var settings = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configOwner = (IDisposable)settings;
            var connector = new UserSecretsOrganizationConnector(settings, static (address, user, password) =>
                new OnPremiseClient(address, user, password), catalog);
            var identities = new HashSet<Guid>();
            for (int index = 0; index < targets.Length; index++)
            {
                var target = targets[index];
                organization = names[index];
                stage = "authorize";
                var plan = ReadPublishedWithBudget((timeout, ct) =>
                {
                    var authorization = ProductionGuard.Authorize(["verify", "--org", organization], catalog, null, ct);
                    if (authorization.Organization != target || target.Name != organization) throw Rejected();
                    ct.ThrowIfCancellationRequested();
                    stage = "connect";
                    using var lease = connector.Connect(target.Name);
                    if (lease.Service is not OnPremiseClient service) throw Rejected();
                    service.Timeout = timeout;
                    ct.ThrowIfCancellationRequested();
                    stage = "identity";
                    ProductionGuard.VerifyServer(service, target, ct);
                    stage = "published-verify";
                    return new SchemaDeploymentEngine(service, Path.Combine(artifacts, target.Name),
                        TimeProvider.System, target, catalog).Verify(scopes[index], ct);
                }, CancellationToken.None);
                if (plan.OrganizationId == Guid.Empty || !identities.Add(plan.OrganizationId) || plan.Organization != target.Name ||
                    plan.Operations.Count != 0 || plan.PendingKeys.Count != 0 || plan.Ui is not null) throw Rejected();
            }
            output.WriteLine("F8 published structure: 3 test organizations, 4 tables, 4 active keys and 3 conditional-delete-capable tables each.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F8.PublishedStructure", notify: false);
            throw new InvalidOperationException("F8 published structure was not confirmed (" + failure.GetType().Name +
                "; " + organization + "/" + stage + ").");
        }
    }

    /// <summary>為一個組織建立有限讀取窗口，SDK owner 同步返回前不切換，不重試失敗或發布逾時結果。</summary>
    private static T ReadPublishedWithBudget<T>(Func<TimeSpan, CancellationToken, T> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(MetadataReadBudget);
        T result = read(MetadataReadBudget, deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>透過共用分層載入器解析查閱基礎表的關聯，取出本包結構後不帶入 UI 驗收。</summary>
    private static SchemaDefinition LoadLayer(string root, string organization)
    {
        SchemaDefinition schema = G1SchemaOwnershipTests.OriginalStructure(SchemaFiles.LoadForOrganization(root, organization));
        var selected = RequiredTables.Select(table => table.Table).ToHashSet(StringComparer.Ordinal);
        // Planner 會重驗所有 lookup 目標。保留這些宣告需要的完整相依閉包，避免省略 account／contact 而無法驗收。
        for (int count = 0; count != selected.Count;)
        {
            count = selected.Count;
            foreach (var entity in schema.Entities)
                if (selected.Contains(entity.LogicalName))
                    foreach (var field in entity.Fields.Where(field => field.Type == "lookup"))
                        selected.Add(field.Target);
        }
        return schema with
        {
            // 遠端 Verify 以非空 true 比對已發布能力。只加到本次唯讀候選，保留其他 FS 計畫指紋；
            // 宣告若主動設為 false 則不可覆蓋為 true，讓後續守門報出契約衝突。
            Entities = schema.Entities.Where(entity => selected.Contains(entity.LogicalName))
                .Select(entity => RequiresConditionalDelete(entity.LogicalName) && entity.OptimisticConcurrency is null
                    ? entity with { OptimisticConcurrency = true } : entity).ToArray(),
            Views = []
        };
    }

    /// <summary>所有表及索引都須恰有一份，防止按集合數量或顯示文字掩蓋缺漏。</summary>
    private static void RequireLayer(SchemaDefinition definition)
    {
        if (definition.Entities.Count < RequiredTables.Length || definition.Views.Count != 0) throw Rejected();
        foreach (var expected in RequiredTables)
        {
            var matches = definition.Entities.Where(entity => entity.LogicalName == expected.Table).ToArray();
            if (matches.Length != 1 || !matches[0].IsNew || matches[0].OwnershipType != expected.Owner ||
                RequiresConditionalDelete(expected.Table) && matches[0].OptimisticConcurrency is not true ||
                matches[0].Keys.Count != 1 || matches[0].Keys[0].LogicalName != expected.Key ||
                !matches[0].Keys[0].Attributes.SequenceEqual(expected.KeyColumns, StringComparer.Ordinal))
                throw Rejected();
        }
    }

    /// <summary>只有 F8 實機新增／撤銷後會條件清理的這三張表，需要已發布伺服器能力的肯定證據。</summary>
    private static bool RequiresConditionalDelete(string table) => table is "new_rolepermission" or "new_roleassignment" or "new_auditentry";

    /// <summary>回報固定錯誤原因，不附組態、組織識別或資料庫回應。</summary>
    private static InvalidDataException Rejected() => new("F8 schema or target differs from the approved scope.");
}
