/*
檔案整體說明

目的與定位：核對 G4／G5 追加的八對教會守門與兩個獨立範圍步驟、G3 場地鎖獨立建立步驟及僅啟用好牧人必填教會表，並保護 C-013 的平台 Plugin 註冊範本與 phase 9 schema 衍生實體清單，維持 F3 原三事件契約及唯一租戶守門覆蓋。
主要功能與流程：複製正式 schema 與註冊文件到每案例私有目錄，呼叫 SchemaFiles 和 RegistrationManifestLoader。逐組織核對合格 UserOwned／account lookup 實體的 Create／Update PreValidation 步驟、產品啟用旗標、TenantBefore 映像及單實體設定，再注入合格新實體證明步驟由 schema 自動衍生。C-035 以未修改的第二批定義驗證付款意圖觸發欄及映像限定 goodshepherd20。
輸入與依賴：正式 schema／registration JSON、部署 Loader、JsonNode、測試用 SchemaLayerFixture；輸出僅為本機候選文件和斷言結果，不建立組織連線、讀取設定、秘密或 D365 資料。
隔離與資源生命週期：每案例獨占暫存 repository 與可變 JsonNode，唯讀來源只作複製輸入；fixture 是唯一目錄擁有者並在 Dispose 遞迴移除，沒有共享快取、非同步工作或持久資料。
故障注入與決定性斷言：逐一移除 Update、重複 Create、注入未知模組與新合格實體，要求拒絕不完整或形狀漂移的模板，並確認各組織只啟用適用實體。測試僅證明離線清單展開與驗證，不代表外掛已部署、PreImage 已由 D365 支援或實機交易遭拒。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using SpeechMessage.Dynamics.Deployment;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>驗證 C-013 平台 tenant guard 步驟只由 phase schema 衍生並按 layer 範圍部署。</summary>
[Collection("Deployment working directory")]
public sealed class TenantGuardRegistrationTests
{
    private const string GuardType = "SpeechMessage.Dynamics.Platform.Guards.TenantReferenceGuardPlugin";
    private static readonly string[] GuardMessages = ["Create", "Update"];
    private static readonly string[] TenantLookup = ["new_tenantid"];

    /// <summary>各組織只取得其 G1 教會實體 Create／Update 步驟，且 F3 三個核定事件仍原樣保留。</summary>
    [Theory]
    [InlineData("goodshepherd20", 8)]
    [InlineData("construction", 4)]
    [InlineData("association", 4)]
    public void LoadForOrganization_ExpandsSchemaDerivedGuardAndPreservesF3(
        string organization, int tenantEntities)
    {
        using var fixture = CreateFixture();
        var document = RegistrationManifestLoader.LoadForOrganization(fixture.Root, organization);
        var platform = Assert.Single(document.Assemblies, item =>
            item.AssemblyName == "SpeechMessage.Dynamics.Platform.Plugins");

        Assert.Equal(3, platform.Steps.Count(step => step.Type.EndsWith(
            "ChannelPool.SlotRequestPlugin", StringComparison.Ordinal) ||
            step.Type.EndsWith("ChannelPool.ChannelCreatedPlugin", StringComparison.Ordinal)));
        Assert.Equal(3, platform.Steps.Count);
        var guards = RegistrationManifestLoader.LoadTenantGuards(fixture.Root, organization);
        Assert.Equal(RegistrationManifestLoader.GuardAssemblyName, guards.AssemblyName);
        var guardSteps = guards.Steps;
        Assert.Equal(tenantEntities * 2, guardSteps.Count);
        Assert.All(guardSteps, step => Assert.Equal(GuardType, step.Type));
        var grouped = guardSteps.GroupBy(step => step.Entity, StringComparer.Ordinal).ToArray();
        Assert.Equal(tenantEntities, grouped.Length);
        Assert.All(grouped, pair =>
        {
            Assert.Equal(GuardMessages, pair.Select(step => step.Message).Order(StringComparer.Ordinal));
            Assert.All(pair, step =>
            {
                Assert.Equal("PreValidation", step.Stage);
                Assert.Equal("Synchronous", step.Mode);
                Assert.Equal(1, step.Rank);
                using var config = System.Text.Json.JsonDocument.Parse(step.UnsecureConfig);
                Assert.Equal(step.Entity, config.RootElement.GetProperty("entity").GetString());
                Assert.Equal(3, step.EnabledByOrganization.Count);
                Assert.True(step.EnabledByOrganization[organization]);
            });
            var update = Assert.Single(pair, step => step.Message == "Update");
            string[] guarded = pair.Key == "new_paymentintent" ? ["new_tenantid", "new_activationmode"] : TenantLookup;
            Assert.Equal(guarded, update.FilteringAttributes);
            var image = Assert.Single(update.Images);
            Assert.Equal("TenantBefore", image.Name);
            Assert.Equal("PreImage", image.Type);
            Assert.Equal(guarded, image.Attributes);
        });
        Assert.DoesNotContain(guardSteps, step => step.Entity == "new_tenantapplication");
        if (organization == "goodshepherd20")
            Assert.Contains(guardSteps, step => step.Entity == "new_pastoralnode" && step.Message == "Create");
        else
            Assert.DoesNotContain(guardSteps, step => step.Entity == "new_pastoralnode");
    }

    /// <summary>加入新的 phase 9 user-owned required account lookup 後 loader 自動產生兩步，避免註冊另維一份實體清單。</summary>
    [Fact]
    public void LoadForOrganization_NewEligibleSchemaEntity_IsAutomaticallyRegistered()
    {
        using var fixture = CreateFixture();
        var schemaPath = Path.Combine(fixture.Root, "d365", "schema", "platform", "gs2-g1-onboarding.schema.json");
        var schema = JsonNode.Parse(File.ReadAllText(schemaPath))!.AsObject();
        schema["entities"]!.AsArray().Add(JsonNode.Parse(
            """{"logicalName":"new_guardprobe","displayName":"守門合成表","pluralName":"守門合成表","isNew":true,"ownershipType":"UserOwned","audit":true,"primaryName":"new_name","fields":[{"logicalName":"new_name","displayName":"名稱","type":"string","phase":9,"maxLength":100,"required":true},{"logicalName":"new_tenantid","displayName":"教會","type":"lookup","phase":9,"target":"account","cascadeMerge":"Cascade","required":true},{"logicalName":"new_code","displayName":"代碼","type":"string","phase":9,"maxLength":32,"required":true}],"keys":[{"logicalName":"new_ak_guardprobe","attributes":["new_tenantid","new_code"]}]}"""));
        File.WriteAllText(schemaPath, schema.ToJsonString(), new UTF8Encoding(false));

        foreach (var organization in new[] { "goodshepherd20", "construction", "association" })
        {
            var platform = RegistrationManifestLoader.LoadTenantGuards(fixture.Root, organization);
            Assert.Equal(GuardMessages, platform.Steps
                .Where(step => step.Type == GuardType && step.Entity == "new_guardprobe" && step.EnabledByOrganization[organization])
                .Select(step => step.Message).Order(StringComparer.Ordinal));
        }
    }

    /// <summary>直接讀取版控第一批與第二批，確認付款意圖只在好牧人註冊，更新觸發與 PreImage 同時含租戶和付款方式。</summary>
    [Fact]
    public void PaymentIntent_Mode_Guard_Uses_Only_Goodshepherd20()
    {
        using var fixture = CreateFixture();
        var payment = RegistrationManifestLoader.LoadTenantGuards(fixture.Root, "goodshepherd20").Steps
            .Where(step => step.Entity == "new_paymentintent").ToArray();
        Assert.Equal(GuardMessages, payment.Select(step => step.Message).Order(StringComparer.Ordinal));
        foreach (var step in payment)
        {
            Assert.True(step.EnabledByOrganization["goodshepherd20"]);
            Assert.False(step.EnabledByOrganization["construction"]);
            Assert.False(step.EnabledByOrganization["association"]);
        }
        foreach (var organization in new[] { "construction", "association" })
            Assert.DoesNotContain(RegistrationManifestLoader.LoadTenantGuards(fixture.Root, organization).Steps,
                step => step.Entity == "new_paymentintent");
        var update = Assert.Single(payment, step => step.Message == "Update");
        Assert.Equal(["new_tenantid", "new_activationmode"], update.FilteringAttributes);
        Assert.Equal(update.FilteringAttributes, Assert.Single(update.Images).Attributes);
    }

    /// <summary>原始模板缺一筆或重複項目都必須在 connector 前拒絕，不允許 loader 默默去重。</summary>
    [Theory]
    [InlineData("missing-update")]
    [InlineData("duplicate-create")]
    [InlineData("unknown-group")]
    public void LoadDocument_InvalidGuardTemplate_IsRejected(string fault)
    {
        using var fixture = CreateFixture();
        var platform = RegistrationManifestLoader.LoadTenantGuards(fixture.Root, "goodshepherd20");
        var steps = platform.Steps.ToList();
        var guard = steps.Where(step => step.Type == GuardType).ToArray();
        var sampleEntity = guard[0].Entity;
        if (fault == "missing-update")
            steps.Remove(steps.Single(step => step.Type == GuardType && step.Entity == sampleEntity && step.Message == "Update"));
        else if (fault == "duplicate-create")
            steps.Add(guard.Single(step => step.Entity == sampleEntity && step.Message == "Create"));
        else
        {
            var index = steps.FindIndex(step => step.Type == GuardType);
            steps[index] = steps[index] with { Module = "allEntities" };
        }

        var malformed = platform with { Steps = steps };
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.Validate(malformed));
    }

    /// <summary>覆蓋守門批次在新增步驟上補映像，以及拒絕既有步驟與組件漂移。</summary>
    [Theory]
    [InlineData("ReconcileImages", true, true)]
    [InlineData("ReconcileImages", false, false)]
    [InlineData("UpdateAssembly", true, false)]
    public void GuardPlan_OnlyExpandsNewRegistration(string operation, bool addStep, bool accepted)
    {
        var operations = new List<DeploymentOperation>();
        if (addStep) operations.Add(new DeploymentOperation("CreateStep", "tenant-guard"));
        operations.Add(new DeploymentOperation(operation, "tenant-guard"));
        var plan = new DeploymentPlan("goodshepherd20", DateTimeOffset.UnixEpoch, "", "", "", operations, "");
        if (accepted) DeploymentEngine.ValidateGuardAddOnly(plan);
        else Assert.Throws<InvalidDataException>(() => DeploymentEngine.ValidateGuardAddOnly(plan));
    }

    /// <summary>以正式 phase 11 驗證增量只含 21 對同步守門，場地鎖依場地分區，其他組織必須拒絕。</summary>
    [Fact]
    public void G3Guard_OnlyExpandsRequiredAccountLookups()
    {
        var root = FindRepository();
        var original = RegistrationManifestLoader.LoadTenantGuards(root, "goodshepherd20");
        var expanded = RegistrationManifestLoader.LoadG3TenantGuards(root, "goodshepherd20");
        var additional = expanded.Steps.Skip(original.Steps.Count).ToArray();
        Assert.Equal(42, additional.Length);
        var expected = SchemaFiles.LoadG3ProductPhase(root).Entities
            .Where(entity => entity.LogicalName != "new_venueslotlock").Select(entity => entity.LogicalName).Order();
        Assert.Equal(expected, additional.Select(step => step.Entity).Distinct().Order());
        Assert.All(additional.GroupBy(step => step.Entity), group =>
            Assert.Equal(GuardMessages, group.Select(step => step.Message)));
        Assert.All(additional, step =>
        {
            Assert.Equal("PreValidation", step.Stage);
            Assert.Equal("Synchronous", step.Mode);
            Assert.Equal("goodshepherd20", Assert.Single(step.EnabledByOrganization.Where(pair => pair.Value)).Key);
        });
        foreach (var other in new[] { "construction", "association", "goodshepherdback" })
            Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.LoadG3TenantGuards(root, other));
    }

    /// <summary>場地鎖只能向測試複本新增一個同步建立步驟，改指其他實體、其他組織或加步驟均拒絕。</summary>
    [Fact]
    public void VenueSlotGuard_RequiresExactScope()
    {
        var manifest = RegistrationManifestLoader.LoadVenueSlotGuard("goodshepherd20");
        var step = Assert.Single(manifest.Steps);
        Assert.Equal("new_venueslotlock", step.Entity);
        Assert.Equal("Create", step.Message);
        Assert.Equal("PreValidation", step.Stage);
        Assert.Equal("Synchronous", step.Mode);
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.Validate(
            manifest with { Steps = [step with { Entity = "new_venue" }] }));
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.Validate(manifest with { Steps = [step, step] }));
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.LoadVenueSlotGuard("construction"));
    }

    /// <summary>
    /// 使用固定 G4 平台與 G5 問卷版控清冊，逐步比對 G3 前綴及八張教會表的成對事件。
    /// Channel 快照與匿名答案沒有教會欄，誤納任一表、遺漏映像或放寬組織均使本案失敗。
    /// </summary>
    [Fact]
    public void G45Guards_AppendOnlyEightRequiredAccountLookups()
    {
        var root = FindRepository();
        var original = RegistrationManifestLoader.LoadG3TenantGuards(root, "goodshepherd20");
        var expanded = RegistrationManifestLoader.LoadG45TenantGuards(root, "goodshepherd20");
        Assert.Equal(original.AssemblyName, expanded.AssemblyName);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(original.Steps),
            System.Text.Json.JsonSerializer.Serialize(expanded.Steps.Take(original.Steps.Count)));
        var added = expanded.Steps.Skip(original.Steps.Count).ToArray();
        string[] expected = ["new_billingcharge", "new_billingcontact", "new_billingperiod", "new_paymentattempt",
            "new_quotaledger", "new_quotamonth", "new_survey", "new_surveyhandraise"];
        Assert.Equal(expected.SelectMany(entity => GuardMessages.Select(message => (entity, message))),
            added.Select(step => (step.Entity, step.Message)));
        Assert.All(added, step =>
        {
            Assert.Equal(GuardType, step.Type);
            Assert.Equal("PreValidation", step.Stage);
            Assert.Equal("Synchronous", step.Mode);
            Assert.Equal("goodshepherd20", Assert.Single(step.EnabledByOrganization.Where(pair => pair.Value)).Key);
            if (step.Message == "Update")
            {
                Assert.Equal(TenantLookup, step.FilteringAttributes);
                Assert.Equal(TenantLookup, Assert.Single(step.Images).Attributes);
            }
        });
        foreach (var other in new[] { "construction", "association", "goodshepherdback" })
            Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.LoadG45TenantGuards(root, other));
    }

    /// <summary>固定兩個來源各有唯一同步建立步驟。注入交換配置、缺項和錯誤組織，必須整份拒絕。</summary>
    [Fact]
    public void G45Scope_RequiresExactCreateSteps()
    {
        var manifest = RegistrationManifestLoader.LoadG45ScopeGuards("goodshepherd20");
        RegistrationManifestLoader.Validate(manifest);
        Assert.Equal("SpeechMessage.Dynamics.Scope.Guards", manifest.AssemblyName);
        Assert.Equal(["new_platformquotasnapshot", "new_surveyanswer"], manifest.Steps.Select(step => step.Entity));
        Assert.All(manifest.Steps, step =>
        {
            Assert.Equal("SpeechMessage.Dynamics.Scope.Guards.ScopeGuardPlugin", step.Type);
            Assert.Equal("Create", step.Message);
            Assert.Equal("PreValidation", step.Stage);
            Assert.Equal("Synchronous", step.Mode);
            Assert.Equal("{\"entity\":\"" + step.Entity + "\"}", step.UnsecureConfig);
            Assert.Empty(step.Images);
            Assert.Empty(step.FilteringAttributes);
            Assert.Equal("goodshepherd20", Assert.Single(step.EnabledByOrganization.Where(pair => pair.Value)).Key);
        });
        var first = manifest.Steps[0];
        var second = manifest.Steps[1];
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.Validate(manifest with { Steps = [first] }));
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.Validate(manifest with
        {
            Steps = [first with { UnsecureConfig = second.UnsecureConfig }, second]
        }));
        Assert.Throws<InvalidDataException>(() => RegistrationManifestLoader.LoadG45ScopeGuards("association"));
    }

    /// <summary>混用、重複、跨組織或回復命令皆須在租約與寫鎖前拒絕。測試目錄隨案例歸還。</summary>
    [Theory]
    [InlineData("plan --org goodshepherd20 --gs2-guards --include-g45 --include-g3")]
    [InlineData("plan --org goodshepherd20 --gs2-guards --include-g45 --scope-g45")]
    [InlineData("verify --org goodshepherd20 --gs2-guards --scope-g45 --venue-slot")]
    [InlineData("plan --org goodshepherd20 --gs2-guards --scope-g45 --scope-g45")]
    [InlineData("verify --org construction --gs2-guards --include-g45")]
    [InlineData("export --org goodshepherd20 --gs2-guards --scope-g45")]
    public void G45Cli_RejectsConflictingModesBeforeConnect(string arguments)
    {
        using var fixture = CreateFixture();
        var connector = new GuardConnector();
        var result = DeploymentCli.RunSynthetic(arguments.Split(' '), connector, TextWriter.Null, _ => { }, fixture.Root);
        Assert.Equal(2, result);
        Assert.False(connector.Called);
    }

    /// <summary>只記錄本案是否越過參數關卡，遇到連線立即中止，沒有建立服務或待釋放租約。</summary>
    private sealed class GuardConnector : IOrganizationConnector
    {
        /// <summary>每案例獨占的越界指標，與結束碼共同判定拒絕時點。</summary>
        internal bool Called { get; private set; }

        /// <summary>任何組織均視為非預期觸發，先標記再拋錯，避免例外處理掩蓋連線嘗試。</summary>
        public OrganizationLease Connect(string organization)
        {
            Called = true;
            throw new InvalidOperationException();
        }
    }

    /// <summary>每案複製正式清單到私有目錄，fixture 結束時回收複本。</summary>
    private static SchemaLayerFixture CreateFixture()
    {
        var fixture = SchemaLayerFixture.FromRepository();
        var registration = Path.Combine(fixture.Root, "d365", "registration");
        Directory.CreateDirectory(registration);
        var repository = FindRepository();
        File.Copy(Path.Combine(repository, "d365", "registration", "plugins.registration.json"),
            Path.Combine(registration, "plugins.registration.json"));
        return fixture;
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln"))) return directory.FullName;
        throw new InvalidDataException("Synthetic registration repository is unavailable.");
    }
}
