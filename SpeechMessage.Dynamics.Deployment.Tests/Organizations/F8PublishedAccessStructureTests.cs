/*
檔案整體說明
目的與定位：以三個核定測試組織已發布的 Dataverse 結構驗收 F8 四張權限與稽核表及索引。
主要功能與流程：從每個組織的完整分層定義取出 F8 四張表，逐一確認索引名稱、唯一性、擁有權及欄位，再透過既有已發布 Verify 讀回。合成測試修改完整候選，證明重複、缺漏或索引錯誤無法入場。
使用邊界與維護：只有實機案例讀部署 User Secrets。每次只借一個已核定組織的專用租約，在下一次連線前確定關閉。同步 SDK 以獨立傳輸上限循序讀取，期限到期後等待已入場呼叫返回。共用診斷只保留安全資訊。權限判定、稽核寫入和清理另由資料驗收負責。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Organizations;

/// <summary>保護 F8 四表及索引結構驗收的明確組織和唯讀範圍。</summary>
public sealed class F8PublishedAccessStructureTests(ITestOutputHelper output)
{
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

    /// <summary>注入相同表兩次、刪除或替換索引，必須在組態和 SDK 之前拒絕。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("missing-key")]
    [InlineData("other-key")]
    [InlineData("wrong-key-column")]
    public void F8Schema_RejectsAnIncompleteOrUnexpectedSet(string problem)
    {
        var schema = LoadLayer(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var entities = schema.Entities.ToArray();
        int roleIndex = Array.FindIndex(entities, entity => entity.LogicalName == "new_role");
        var role = entities[roleIndex];
        var permission = entities.Single(entity => entity.LogicalName == "new_rolepermission");
        entities[roleIndex] = problem switch
        {
            "duplicate" => permission,
            "missing-key" => role with { Keys = [] },
            "other-key" => role with { Keys = [permission.Keys.Single()] },
            "wrong-key-column" => role with { Keys = [role.Keys.Single() with { Attributes = ["new_name"] }] },
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };
        Assert.Throws<InvalidDataException>(() => RequireLayer(schema with { Entities = entities }));
    }

    /// <summary>明確選取 F8 後，以既有 Verify 讀回三個測試組織的已發布四表及 Active 索引。</summary>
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
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            CancellationToken ct = deadline.Token;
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
                new OnPremiseClient(address, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
            var identities = new HashSet<Guid>();
            for (int index = 0; index < targets.Length; index++)
            {
                var target = targets[index];
                var authorization = ProductionGuard.Authorize(["verify", "--org", names[index]], catalog, null, ct);
                if (authorization.Organization != target || target.Name != names[index]) throw Rejected();
                ct.ThrowIfCancellationRequested();
                using var lease = connector.Connect(target.Name);
                ProductionGuard.VerifyServer(lease.Service, target, ct);
                var plan = new SchemaDeploymentEngine(lease.Service, Path.Combine(artifacts, target.Name),
                    TimeProvider.System, target, catalog).Verify(scopes[index], ct);
                if (plan.OrganizationId == Guid.Empty || !identities.Add(plan.OrganizationId) || plan.Organization != target.Name ||
                    plan.Operations.Count != 0 || plan.PendingKeys.Count != 0 || plan.Ui is not null) throw Rejected();
                ct.ThrowIfCancellationRequested();
            }
            output.WriteLine("F8 published structure: 3 test organizations, 4 tables and 4 active keys each.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F8.PublishedStructure", notify: false);
            throw new InvalidOperationException("F8 published structure was not confirmed (" + failure.GetType().Name + ").");
        }
    }

    /// <summary>透過共用分層載入器解析查閱基礎表的關聯，取出本包結構後不帶入 UI 驗收。</summary>
    private static SchemaDefinition LoadLayer(string root, string organization)
    {
        SchemaDefinition schema = SchemaFiles.LoadForOrganization(root, organization);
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
            Entities = schema.Entities.Where(entity => selected.Contains(entity.LogicalName)).ToArray(),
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
                matches[0].Keys.Count != 1 || matches[0].Keys[0].LogicalName != expected.Key ||
                !matches[0].Keys[0].Attributes.SequenceEqual(expected.KeyColumns, StringComparer.Ordinal))
                throw Rejected();
        }
    }

    /// <summary>回報固定錯誤原因，不附組態、組織識別或資料庫回應。</summary>
    private static InvalidDataException Rejected() => new("F8 schema or target differs from the approved scope.");
}
