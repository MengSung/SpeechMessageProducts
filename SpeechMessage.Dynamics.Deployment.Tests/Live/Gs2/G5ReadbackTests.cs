/*
檔案整體說明
目的與定位：提供 GS2 G5-0 問卷三表、匿名欄邊界及結構重播的實機候選讀回入口。
主要功能與流程：以原計畫和送出標記核對首寫前匯出，另以單一唯讀租約比對獨立的已發布匯出。
從同一發布來源依正式 GUID 讀回三張問卷表與物件型別碼，反轉已驗原生增量，並驗 Core 關聯、匿名欄形、
三把 Active 鍵及三份已發布檢視 XML，再以同一份最終快照回放十個正式階段。
使用邊界與維護：操作者須顯式選取 G5-0。實機只讀固定 goodshepherd20，單案借用環境及組織鎖，
依次釋放 SDK 租約、組態與鎖。原件由有界讀取器關閉，資料只隨當次驗證存活，沒有業務資料列或背景工作。
部分套用有獨立的取證開關。另在同一測試租約核對原送出標記、工作版與已發布快照、正式表及主欄、
服務端物件型別碼與 UI 純值。每個來源在獨立檔案，末尾收據只在全部讀取及核對通過後落檔。
缺件、錯組織、未知變更、匿名欄連回身分及未啟用鍵皆拒絕。資料庫鍵實際拒重另依 02 §7 驗證。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>普通測試無法誤啟實機。只有獲授權的操作者指定 G5-0 與正式測試篩選器才執行。</summary>
public sealed class G5ReadbackFactAttribute : FactAttribute
{
    /// <summary>缺共同測試開關就明確列為未跑。</summary>
    public G5ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G5-0")
            Skip = "G5 readback requires GS2_D365_READBACK=G5-0.";
    }
}

/// <summary>獨立啟用部分套用對帳，避免例行或最終 G5 驗收碰觸曾中斷的測試窗口。</summary>
public sealed class G5SurveyResidueReadbackFactAttribute : FactAttribute
{
    /// <summary>只接受明確的對帳選項，普通與最終實機測試不會執行原件讀回。</summary>
    public G5SurveyResidueReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G5-0-recovery")
            Skip = "G5 residue readback requires GS2_D365_READBACK=G5-0-recovery.";
    }
}

/// <summary>針對同一核定測試複本的唯讀驗收入口，型別或權限政策漂移即失敗。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G5-0")]
public sealed class G5ReadbackTests
{
    /// <summary>使用正式驗證器重新比對已發布三表、三個檢視及全部 Active 替代鍵。</summary>
    [G5ReadbackFact]
    public void Schema_Verify_NoDrift_And_View_Hash_Matches()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var summary = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run(["verify", "--org", "goodshepherd20", "--phase", "13-readonly"],
            connector, summary, _ => { }, cancellationToken: deadline.Token));
    }

    /// <summary>
    /// 唯讀對帳已中斷的首批。先使用原計畫、寫前純值及送出標記，再從同一次已驗證的測試租約
    /// 取得工作版與已發布中繼資料、兩張外殼的正式身分及三表 UI。觀測到的變化保留為證據，但不會發布或重送。
    /// </summary>
    [G5SurveyResidueReadbackFact]
    public void Capture_InterruptedSurvey_SeparatePublishedAndWorking()
    {
        const string organization = "goodshepherd20";
        var repository = DeploymentCli.FindRepositoryRoot();
        var catalog = OrganizationCatalog.Load(repository);
        var target = catalog.GetTest(organization);
        var definition = SchemaFiles.LoadG5ProductPhase(repository);
        var folder = EvidenceDirectory();
        var before = Load(Path.Combine(folder, "before.json"));
        var expectedWorking = Load(Path.Combine(folder, "after.json"));
        var planPath = Path.Combine(folder, "survey-plan.json");
        SchemaDeploymentCli.EnsureNoLinks(planPath);
        var firstPlan = SchemaFiles.ReadPlan(planPath);
        SchemaPlanner.ValidatePlan(firstPlan, definition, before, catalog);
        G5ProductPhase.RequireFirstAdditions(firstPlan, before);
        G5ProductPhase.RequireBaseline(expectedWorking);

        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(Path.Combine(Path.GetDirectoryName(shared)!, "locks"),
            DateTimeOffset.UtcNow, out var remaining, purpose: "Phase13SurveyFirst");
        using var deadline = new CancellationTokenSource(remaining < TimeSpan.FromMinutes(3) ? remaining : TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var artifacts = Path.Combine(repository, "artifacts", "d365", organization);
        using var organizationLock = OrganizationWriteLock.Acquire(artifacts, TimeSpan.FromSeconds(20), shared, ct);
        RequireFirstAttempt(shared, before, firstPlan);

        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var lease = connector.Connect(organization);
        var service = Assert.IsType<OnPremiseClient>(lease.Service);
        service.Timeout = TimeSpan.FromMinutes(10);
        ProductionGuard.VerifyServer(service, target, ct);

        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        var working = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: true);
        G5ProductPhase.RequireBaseline(published);
        G5ProductPhase.RequireBaseline(working);
        var capture = Path.Combine(folder, "survey-recovery-" + Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(capture);
        // 即使觀測與原工作版不符，也保留兩份標明來源的原件供人工對帳，完整收據只在全部契約通過後產生。
        _ = SchemaFiles.WriteNew(capture, "published-metadata.json", published);
        _ = SchemaFiles.WriteNew(capture, "working-metadata.json", working);
        Assert.Equal(SchemaFiles.HashValue(expectedWorking), SchemaFiles.HashValue(working));

        var acceptedNames = new[] { G5ProductPhase.Survey, G5ProductPhase.Answer };
        var created = working.Entities.Where(entity => G5ProductPhase.IsSurveyTable(entity.LogicalName))
            .OrderBy(entity => entity.LogicalName, StringComparer.Ordinal).ToArray();
        Assert.Equal(acceptedNames, created.Select(entity => entity.LogicalName));
        var identities = new List<ResidueTable>(2);
        foreach (var table in created)
        {
            ct.ThrowIfCancellationRequested();
            var primary = Assert.Single(table.Fields, field => field.LogicalName == table.PrimaryName);
            Assert.Empty(table.Keys);
            var expected = definition.Entities.Single(entity => entity.LogicalName == table.LogicalName);
            var wire = UiMetadataPublicationGuard.Check(service, [table.LogicalName], ct);
            UiMetadataPublicationGuard.RequireCreatedTable(wire, expected, table.Id, primary.Id);
            var identity = G4ProductPhase.ReadCreatedPlatformTable(wire, table.LogicalName, table.Id);
            var publishedTable = Assert.Single(published.Entities, entity => entity.LogicalName == table.LogicalName);
            Assert.Equal(table.Id, publishedTable.Id);
            Assert.Equal(primary.Id, Assert.Single(publishedTable.Fields, field => field.LogicalName == table.PrimaryName).Id);
            identities.Add(new(table.LogicalName, table.Id, primary.Id, identity.ObjectTypeCode, SchemaFiles.HashValue(wire.Values)));
        }
        var ui = UiViewDeployment.ReadPublicationScope(service, acceptedNames, ct);
        var pending = UiViewDeployment.Pending(ui);
        Assert.Empty(pending);
        var current = SchemaPlanner.Create(definition, working, DateTimeOffset.UtcNow, catalog) with
        {
            Ui = UiViewDeployment.Plan(service, definition, working, ct),
            Sha256 = "",
        };
        var remainingPlan = current with { Sha256 = SchemaFiles.HashValue(current) };
        var received = identities.Select(table =>
            new G4PlatformNativeAdditions.CreatedTable(table.LogicalName, table.EntityId, table.ObjectTypeCode)).ToArray();
        G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(before, published, received, ct);
        G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(before, working, received, ct);
        G5ProductPhase.RequireResiduePlan(firstPlan, remainingPlan, received);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(capture, "remaining-plan.json", remainingPlan);
        _ = SchemaFiles.WriteNew(capture, "phase13-residue-receipt.json", new
        {
            before.OrganizationId,
            FirstPlanSha256 = firstPlan.Sha256,
            RemainingPlanSha256 = remainingPlan.Sha256,
            PublishedFingerprint = SchemaFiles.HashValue(published),
            WorkingFingerprint = SchemaFiles.HashValue(working),
            Tables = identities,
            PublishedUi = ui.Published.Select(row => new { row.Id, row.Type, row.Entity, row.Hash }).ToArray(),
            WorkingUi = ui.Unpublished.Select(row => new { row.Id, row.Type, row.Entity, row.Hash }).ToArray(),
            PendingUi = pending,
        });
    }

    /// <summary>兩來源均驗過的表、主欄及物件型別，供只讀對帳。清冊只存純值，不含 SDK 或 UI 本文。</summary>
    private sealed record ResidueTable(string LogicalName, Guid EntityId, Guid PrimaryAttributeId, int ObjectTypeCode, string WireSha256);

    /// <summary>以原首批計畫和送出標記確認寫前身分，獨立驗已發布三表、匿名邊界、原生增量及全部既有結構。</summary>
    [G5ReadbackFact]
    public void Schema_AddOnly_BeforeAfterExport()
    {
        const string organization = "goodshepherd20";
        var repository = DeploymentCli.FindRepositoryRoot();
        var catalog = OrganizationCatalog.Load(repository);
        var target = catalog.GetTest(organization);
        var definition = SchemaFiles.LoadG5ProductPhase(repository);
        var folder = EvidenceDirectory();
        var before = Load(Path.Combine(folder, "before.json"));
        var after = Load(Path.Combine(folder, "after.json"));
        var planPath = Path.Combine(folder, "survey-plan.json");
        SchemaDeploymentCli.EnsureNoLinks(planPath);
        var firstPlan = SchemaFiles.ReadPlan(planPath);
        G5ProductPhase.RequireBaseline(before);
        G5ProductPhase.RequireBaseline(after);
        Assert.Equal(47, firstPlan.Operations.Count);
        SchemaPlanner.ValidatePlan(firstPlan, definition, before, catalog);
        G5ProductPhase.RequireFirstAdditions(firstPlan, before);

        var sharedDirectory = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockDirectory = Path.Combine(Path.GetDirectoryName(sharedDirectory)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
            out var remaining, purpose: "Phase13SurveyFirst");
        using var deadline = new CancellationTokenSource(remaining < TimeSpan.FromMinutes(3) ? remaining : TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var artifacts = Path.Combine(repository, "artifacts", "d365", organization);
        using var organizationLock = OrganizationWriteLock.Acquire(artifacts, TimeSpan.FromSeconds(20), sharedDirectory, ct);
        RequireFirstAttempt(sharedDirectory, before, firstPlan);
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var lease = connector.Connect(organization);
        var service = Assert.IsType<OnPremiseClient>(lease.Service);
        service.Timeout = TimeSpan.FromMinutes(10);
        ProductionGuard.VerifyServer(service, target, ct);

        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        G5ProductPhase.RequireBaseline(published);
        Assert.Equal(SchemaFiles.HashValue(after), SchemaFiles.HashValue(published));
        var (tables, components) = ReadPublishedSurvey(service, definition, published, ct);
        G4ProductPhase.RequirePlatformExistingUnchanged(before, published, tables, components, ct, survey: true);
        RequireAnonymousAnswer(published);

        var views = UiViewDeployment.Plan(service, definition, published, ct, publishedOnly: true);
        Assert.Equal(0, views.Changes);
        Assert.Equal(3, views.Views.Count);
        Assert.Equal(3, views.Views.Select(view => view.Id).Distinct().Count());
        Assert.All(views.Views, view =>
        {
            Assert.NotEqual(Guid.Empty, view.Id);
            Assert.True(view.Included);
            Assert.False(view.NeedsWrite);
        });
        RequireTenReplays(repository, published);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>已發布欄位清單禁止 Contact、精確回答時間、其他身分欄及回連匿名答案的資料關聯。</summary>
    [G5ReadbackFact]
    public void Survey_Answer_HasNoContactLookup()
    {
        var after = Load(Path.Combine(EvidenceDirectory(), "after.json"));
        G5ProductPhase.RequireBaseline(after);
        RequireAnonymousAnswer(after);
    }

    /// <summary>以完整既有守門核對可回連匿名答案的欄，再驗匿名表的唯一自訂查閱及鍵狀態。</summary>
    private static void RequireAnonymousAnswer(SchemaSnapshot after)
    {
        var answer = Assert.Single(after.Entities, entity => entity.LogicalName == G5ProductPhase.Answer);
        Assert.Equal("OrganizationOwned", answer.Ownership);
        Assert.False(answer.Audit);
        Assert.DoesNotContain(answer.Fields, field => field.Targets.Contains("contact", StringComparer.Ordinal));
        var customLookup = Assert.Single(answer.Fields, field =>
            field.LogicalName.StartsWith("new_", StringComparison.Ordinal) && field.Type == "lookup");
        Assert.Equal("new_surveyid", customLookup.LogicalName);
        Assert.Equal(G5ProductPhase.Survey, Assert.Single(customLookup.Targets));
        Assert.Equal("Active", Assert.Single(answer.Keys).Status);
    }

    /// <summary>用同一份最後匯出跑十個正式階段的純值 plan，零結構差異且所有替代鍵已 Active。</summary>
    [G5ReadbackFact]
    public void Replay_Plan_NoChanges()
    {
        var snapshot = Load(Path.Combine(EvidenceDirectory(), "after.json"));
        RequireTenReplays(DeploymentCli.FindRepositoryRoot(), snapshot);
    }

    /// <summary>原階段清冊應在同一份快照產生十個已收斂計畫，各自留有固定組織身份。</summary>
    private static void RequireTenReplays(string root, SchemaSnapshot snapshot)
    {
        var plans = G5ReplayChecklist.ReplayMetadata(root, snapshot);
        Assert.Equal(10, plans.Count);
        Assert.All(plans, plan =>
        {
            Assert.Equal(snapshot.OrganizationId, plan.OrganizationId);
            Assert.Empty(plan.Operations);
            Assert.Empty(plan.PendingKeys);
        });
    }

    /// <summary>依正式表 GUID 讀回發布中繼資料，只以核定欄、鍵及關聯身分建構 Core 允許範圍。</summary>
    private static (IReadOnlyCollection<G4PlatformNativeAdditions.CreatedTable> Tables,
        IReadOnlyDictionary<(int Type, Guid ObjectId), Guid> Components) ReadPublishedSurvey(
        OnPremiseClient service, SchemaDefinition definition, SchemaSnapshot published, CancellationToken ct)
    {
        var tables = new List<G4PlatformNativeAdditions.CreatedTable>(3);
        var components = new Dictionary<(int Type, Guid ObjectId), Guid>();
        foreach (var entity in definition.Entities)
        {
            var snapshot = Assert.Single(published.Entities, row => row.LogicalName == entity.LogicalName);
            Assert.Equal(entity.OwnershipType, snapshot.Ownership);
            Assert.Equal(entity.Audit, snapshot.Audit);
            ct.ThrowIfCancellationRequested();
            var metadata = Assert.IsType<RetrieveEntityResponse>(service.Execute(new RetrieveEntityRequest
            {
                MetadataId = snapshot.Id, EntityFilters = EntityFilters.All, RetrieveAsIfPublished = false
            })).EntityMetadata;
            ct.ThrowIfCancellationRequested();
            Assert.Equal(snapshot.Id, metadata.MetadataId);
            Assert.Equal(snapshot.LogicalName, metadata.LogicalName);
            Assert.True(metadata.ObjectTypeCode is >= 10_000);
            tables.Add(new(snapshot.LogicalName, snapshot.Id, metadata.ObjectTypeCode!.Value));
            var component = Assert.Single(published.Components, row => row.Type == 1 && row.ObjectId == snapshot.Id);
            Assert.NotEqual(Guid.Empty, component.Id);
            components.Add((1, snapshot.Id), snapshot.Id);

            foreach (var field in entity.Fields)
            {
                var observed = Assert.Single(snapshot.Fields, row => row.LogicalName == field.LogicalName);
                Assert.True(SchemaPlanner.Matches(field, observed, entity.Audit), entity.LogicalName + "." + field.LogicalName);
                Assert.Equal(entity.Audit || field.RequiresAudit, observed.Audit);
                Assert.Equal(field.Options.Select(option => option.Value).Order(), observed.Options);
                var attribute = Assert.Single(metadata.Attributes, row => row.LogicalName == field.LogicalName);
                Assert.Equal(observed.Id, attribute.MetadataId);
                components.Add((2, observed.Id), snapshot.Id);
                if (field.Type == "lookup")
                {
                    var target = Assert.Single(published.Entities, row => row.LogicalName == field.Target);
                    var relation = Assert.Single(metadata.ManyToOneRelationships, row =>
                        row.ReferencingEntity == snapshot.LogicalName && row.ReferencingAttribute == field.LogicalName);
                    Assert.Equal("new_" + snapshot.LogicalName + "_" + field.LogicalName, relation.SchemaName);
                    Assert.Equal(target.LogicalName, relation.ReferencedEntity);
                    Assert.Equal(target.PrimaryId, relation.ReferencedAttribute);
                    Assert.Equal(CascadeType.Restrict, relation.CascadeConfiguration.Delete);
                    Assert.Equal(field.CascadeMerge == "Cascade" ? CascadeType.Cascade : CascadeType.NoCascade,
                        relation.CascadeConfiguration.Merge);
                    Assert.True(relation.MetadataId is { } id && id != Guid.Empty);
                    components.Add((10, relation.MetadataId!.Value), snapshot.Id);
                }
            }

            var key = Assert.Single(entity.Keys);
            var observedKey = Assert.Single(snapshot.Keys);
            var sdkKey = Assert.Single(metadata.Keys);
            Assert.Equal(key.LogicalName, observedKey.LogicalName);
            Assert.Equal(observedKey.LogicalName, sdkKey.LogicalName);
            Assert.Equal("Active", observedKey.Status);
            Assert.Equal(EntityKeyIndexStatus.Active, sdkKey.EntityKeyIndexStatus);
            Assert.Equal(observedKey.Id, sdkKey.MetadataId);
            Assert.Equal(key.Attributes.Order(StringComparer.Ordinal), observedKey.Attributes);
            Assert.Equal(observedKey.Attributes, sdkKey.KeyAttributes.Order(StringComparer.Ordinal));
            components.Add((14, observedKey.Id), snapshot.Id);
            if (snapshot.LogicalName == G5ProductPhase.Answer)
            {
                Assert.DoesNotContain(metadata.ManyToOneRelationships, row => row.ReferencedEntity == "contact");
                Assert.DoesNotContain(metadata.OneToManyRelationships, row => row.ReferencingEntity == "contact");
                Assert.DoesNotContain(metadata.ManyToManyRelationships, row =>
                    row.Entity1LogicalName == "contact" || row.Entity2LogicalName == "contact");
            }
        }
        return (tables, components);
    }

    /// <summary>只接受正式首批鎖下留存的組織、原計畫及寫前快照指紋。</summary>
    private static void RequireFirstAttempt(string sharedDirectory, SchemaSnapshot before, SchemaPlan plan)
    {
        var path = Path.Combine(sharedDirectory, "g5-phase13-survey-first-goodshepherd20", "in-flight.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 8192) throw new InvalidDataException("G5 survey attempt evidence is incomplete.");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
        var attempt = document.RootElement;
        SchemaFiles.RejectDuplicateProperties(attempt);
        Assert.Equal(before.OrganizationId, attempt.GetProperty("organizationId").GetGuid());
        Assert.Equal(plan.Sha256, attempt.GetProperty("planSha256").GetString());
        Assert.Equal(SchemaFiles.HashValue(before), attempt.GetProperty("metadataFingerprint").GetString());
    }

    /// <summary>三份證據檔固定置於指定輸入根，正式組織名稱只由固定測試案例決定。</summary>
    private static string EvidenceDirectory()
    {
        const string variable = "GS2_G5_EXPORT_DIRECTORY";
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } root)
            throw new InvalidDataException("A G5 readback evidence folder is required for " + variable + ".");
        var directory = Path.GetFullPath(root);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        return directory;
    }

    /// <summary>只讀操作員準備的有界純值匯出檔，拒絕符號連結與聯接點。</summary>
    private static SchemaSnapshot Load(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        return SchemaFiles.ReadBeforeSnapshot(path);
    }
}
