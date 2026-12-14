/*
 * 檔案整體說明
 *
 * 目的與定位：讀取受版控的第二版 Plugin／活動多組件清單；舊格式、未知／重複欄位、重複身分及不合法設定均在組織讀寫前拒絕。
 *
 * 主要功能與流程：
 * 本檔宣告 RegistrationManifestLoader。
 * - 從 repo 的固定清單位置讀取並驗證可解析的 JSON 結構。
 * - 非diagnostics的live分級與完整pass摘要必須有效；活動不能攜帶tokenKey，未驗收不當成功。
 * - 精確平台組件保留 F3 核定的兩個型別及三個同步步驟；G1 guard 型別與步驟另依 phase 9 schema 展開、驗證。
 * - 場地鎖另用單獨組件與唯一同步建立步驟，核對完整固定清冊及測試組織。
 * - G4／G5 沿 G3 追加六張平台表與兩張問卷表的必填教會守門。頻道快照與匿名答案另由獨立組件核對來源，只註冊建立事件。
 * - LoadG3TenantGuards 僅於好牧人測試組織追加固定 phase 11 教會查閱守門，缺表、欄型漂移或重複步驟即拒絕。
 * - LoadTenantGuards 依各組織 G1 phase 9 新實體的必填 account lookup 建立獨立組件清單，
 *   好牧人採包含第二批的完整結構；另外兩個組織沿用原平台定義。
 *   C-035 付款意圖只允許 goodshepherd20 且須有核定的兩種付款方式，Update 映像包含其原值。
 *   逐組織核對完整 Create／Update PreValidation 步驟集合，F3 三步驟由原入口讀取。
 * - 整份來源先驗證，再按已核定組織選取適用組件；好管家／好學會只取平台，
 *   好牧人取三組件，既有組織只取舊兩組件。模組切換另排除平台，不把產品池當 Shadow 模組。
 * 主要操作入口包含 Load。
 *
 * 使用邊界與維護：
 * 本檔的前置條件、錯誤及資源責任以各型別／成員契約為準；此導讀不把呼叫參數視為授權，也不擴張被借入依賴的所有權。
 * 變更介面、資料格式、取消或清理順序時，須一併核對下列合作檔案及對應測試，不能只改目前檔案。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>
/// 讀取最多 1 MiB 的第二版清單，檔案與 JSON document 只活在一次呼叫。
/// 不解析秘密；所有失敗回固定摘要，不攜帶 JSON 原文或內層例外。
/// </summary>
internal static class RegistrationManifestLoader
{
    private const long MaximumManifestBytes = 1024 * 1024;
    private const string PlatformAssemblyName = "SpeechMessage.Dynamics.Platform.Plugins";
    /// <summary>C-019 獨立組件的固定簡名，僅核定測試組織可規劃。</summary>
    internal const string VenueAssemblyName = "SpeechMessage.Dynamics.Venue.Guards";
    /// <summary>兩個非教會查閱範圍共用獨立組件，僅可從專屬模式建立固定清冊。</summary>
    internal const string ScopeAssemblyName = "SpeechMessage.Dynamics.Scope.Guards";
    internal const string GuardAssemblyName = "SpeechMessage.Dynamics.Platform.Guards";
    private const string PlatformSlotRequestType =
        "SpeechMessage.Dynamics.Platform.Plugins.ChannelPool.SlotRequestPlugin";
    private const string PlatformChannelCreatedType =
        "SpeechMessage.Dynamics.Platform.Plugins.ChannelPool.ChannelCreatedPlugin";
    private const string TenantReferenceGuardType =
        "SpeechMessage.Dynamics.Platform.Guards.TenantReferenceGuardPlugin";
    private const string TenantReferenceAttribute = "new_tenantid";
    private const string TenantReferenceImage = "TenantBefore";
    private const string PaymentIntentEntity = G1SecondBatch.PaymentIntent;
    private const string ActivationModeAttribute = "new_activationmode";
    private static readonly string[] PlatformOrganizations = ["goodshepherd20", "construction", "association"];
    /// <summary>固定 schema 名稱與深度；序列化測試清單亦沿用此規約，未知欄位不得靜默丟棄。</summary>
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32,
        WriteIndented = true
    };

    /// <summary>
    /// 既有單組件命令的入口；多組件文件需走 LoadDocument，不能攤平或忽略後續組件。
    /// </summary>
    public static RegistrationManifest Load(string repositoryRoot)
    {
        var document = LoadDocument(repositoryRoot);
        if (document.Assemblies.Count != 1) throw InvalidManifest();
        return document.Assemblies[0];
    }

    /// <summary>
    /// 從 repo 固定位置完整載入與驗證多組件清單；取得 handle 後再驗長度，
    /// 避免初次 FileInfo 檢查與開檔之間的成長繞過容量上限。
    /// </summary>
    /// <param name="repositoryRoot">CLI 核定的本工作樹根目錄。</param>
    /// <returns>本次操作的純結構候選；不持有 stream、document 或 SDK。</returns>
    internal static RegistrationDocument LoadDocument(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var path = Path.Combine(repositoryRoot, "d365", "registration", "plugins.registration.json");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length <= 0 || file.Length > MaximumManifestBytes ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0) throw InvalidManifest();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > MaximumManifestBytes) throw InvalidManifest();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
            Schema.SchemaFiles.RejectDuplicateProperties(document.RootElement);
            var registration = document.RootElement.Deserialize<RegistrationDocument>(Json) ?? throw InvalidManifest();
            ValidateDocument(registration);
            if (registration.Assemblies.Any(assembly => assembly.AssemblyName is GuardAssemblyName or VenueAssemblyName or ScopeAssemblyName)) throw InvalidManifest();
            return registration;
        }
        catch (JsonException)
        {
            throw InvalidManifest();
        }
    }

    /// <summary>
    /// 完整來源全部驗證後才選取本組織的組件；不藉過濾掩蓋未知、重複或壞設定。
    /// 組織授權仍由 catalog／ProductionGuard 負責，本方法不連線或載入 DLL；
    /// 回傳集合是本次命令的新容器，候選只存活至同步命令結束。
    /// </summary>
    /// <param name="repositoryRoot">本命令核定的方案根。</param>
    /// <param name="organization">catalog 已核定的 canonical 名稱。</param>
    /// <param name="legacyOnly">舊 Shadow／切換只允許既有教會兩組件，不操作平台池。</param>
    internal static RegistrationDocument LoadForOrganization(string repositoryRoot, string organization, bool legacyOnly = false)
    {
        var document = LoadDocument(repositoryRoot);
        var selected = document.Assemblies.Where(assembly => IsAssemblyAllowed(assembly.AssemblyName, organization) &&
            (!legacyOnly || assembly.AssemblyName != PlatformAssemblyName)).ToArray();
        if (selected.Length == 0) throw InvalidManifest();
        return document with { Assemblies = selected };
    }

    /// <summary>
    /// 從核定組織的 phase 9 清單產生獨立守門註冊。以單一組件邊界驗證完整候選，
    /// 保留其他組件的既有註冊路徑。這個同步純值操作不載入 DLL 或持有服務。
    /// </summary>
    internal static RegistrationManifest LoadTenantGuards(string repositoryRoot, string organization)
    {
        if (!IsAssemblyAllowed(GuardAssemblyName, organization)) throw InvalidManifest();
        var manifest = new RegistrationManifest
        {
            AssemblyName = GuardAssemblyName,
            Steps = Array.AsReadOnly(BuildTenantGuardSteps(repositoryRoot)[organization])
        };
        Validate(manifest);
        return manifest;
    }

    /// <summary>
    /// 從固定版本的產品清單展開 21 張必填教會表，保留原組件的所有 G1 步驟。
    /// 場地時段鎖的分區欄指向場地，必須排除以免拒絕合法預約。組織向量只啟用好牧人。
    /// </summary>
    internal static RegistrationManifest LoadG3TenantGuards(string repositoryRoot, string organization)
    {
        if (organization != G1SecondBatch.Organization) throw InvalidManifest();
        var original = LoadTenantGuards(repositoryRoot, organization);
        var steps = original.Steps.ToList();
        var schema = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        var enabled = PlatformOrganizations.ToDictionary(name => name, name => name == organization, StringComparer.Ordinal);
        var tables = schema.Entities.Where(entity => entity.LogicalName != "new_venueslotlock").ToArray();
        if (tables.Length != 21 || schema.Entities.Count != 22) throw InvalidManifest();
        foreach (var table in tables.OrderBy(entity => entity.LogicalName, StringComparer.Ordinal))
        {
            if (!table.IsNew || !table.Fields.Any(field => field.LogicalName == TenantReferenceAttribute &&
                    field is { Phase: 11, Required: true, Type: "lookup", Target: "account" }))
                throw InvalidManifest();
            steps.Add(GuardStep(table.LogicalName, "Create", enabled));
            steps.Add(GuardStep(table.LogicalName, "Update", enabled));
        }
        var manifest = original with { Steps = steps.AsReadOnly() };
        Validate(manifest);
        return manifest;
    }

    /// <summary>
    /// 以 G3 完整結果為前綴，只追加平台與問卷中必填教會查閱的守門。
    /// 快照及匿名答案各自依頻道、問卷分區，缺少教會欄是預期契約，須交給獨立範圍組件。
    /// 候選只在本次呼叫累積，表數、階段、查閱目標或步驟唯一性不符即整份拒絕。
    /// </summary>
    internal static RegistrationManifest LoadG45TenantGuards(string repositoryRoot, string organization)
    {
        var original = LoadG3TenantGuards(repositoryRoot, organization);
        var platform = SchemaFiles.LoadG4PlatformPhase(repositoryRoot, organization);
        var survey = SchemaFiles.LoadG5ProductPhase(repositoryRoot);
        var tables = platform.Entities.Concat(survey.Entities)
            .Where(entity => entity.LogicalName is not ("new_platformquotasnapshot" or G5ProductPhase.Answer))
            .OrderBy(entity => entity.LogicalName, StringComparer.Ordinal).ToArray();
        if (tables.Length != 8 || platform.Entities.Count != 7 || survey.Entities.Count != 3)
            throw InvalidManifest();

        var enabled = PlatformOrganizations.ToDictionary(name => name, name => name == organization, StringComparer.Ordinal);
        var steps = original.Steps.ToList();
        foreach (var table in tables)
        {
            var phase = G4ProductPhase.IsPlatformTable(table.LogicalName) ? G4ProductPhase.Number : G5ProductPhase.Number;
            if (!table.IsNew || !table.Fields.Any(field => field.LogicalName == TenantReferenceAttribute &&
                    field.Phase == phase && field is { Required: true, Type: "lookup", Target: "account" }))
                throw InvalidManifest();
            steps.Add(GuardStep(table.LogicalName, "Create", enabled));
            steps.Add(GuardStep(table.LogicalName, "Update", enabled));
        }
        var manifest = original with { Steps = steps.AsReadOnly() };
        Validate(manifest);
        return manifest;
    }

    /// <summary>
    /// 僅為好牧人測試組織產生兩個同步建立步驟。各自設定只含固定表名，
    /// 不接受外部傳入範圍識別，也不建立需要教會欄的更新映像。
    /// </summary>
    internal static RegistrationManifest LoadG45ScopeGuards(string organization)
    {
        if (organization != G1SecondBatch.Organization) throw InvalidManifest();
        var enabled = PlatformOrganizations.ToDictionary(name => name, name => name == organization, StringComparer.Ordinal);
        string[] entities = ["new_platformquotasnapshot", G5ProductPhase.Answer];
        var steps = entities.Select(entity => GuardStep(entity, "Create", enabled) with
        {
            Type = "SpeechMessage.Dynamics.Scope.Guards.ScopeGuardPlugin"
        }).ToArray();
        return new RegistrationManifest { AssemblyName = ScopeAssemblyName, Steps = Array.AsReadOnly(steps) };
    }

    /// <summary>自各組織有效 G1 結構推導必填教會業務表。僅好牧人納入驗證後的第二批結構。</summary>
    private static Dictionary<string, StepRegistration[]> BuildTenantGuardSteps(string repositoryRoot)
    {
        var schemas = PlatformOrganizations.ToDictionary(
            organization => organization,
            organization => organization == G1SecondBatch.Organization
                ? SchemaFiles.LoadG1SecondBatch(repositoryRoot)
                : SchemaFiles.LoadForOrganization(repositoryRoot, organization),
            StringComparer.Ordinal);
        foreach (var (organization, schema) in schemas)
        {
            var intent = schema.Entities.SingleOrDefault(entity => entity.LogicalName == PaymentIntentEntity);
            if (intent is null) continue;
            if (organization != G1SecondBatch.Organization || !IsTenantGuardEntity(intent) ||
                intent.Fields.SingleOrDefault(field => field.LogicalName == ActivationModeAttribute) is not
                {
                    Phase: 9, Required: true, Type: "choice", Options:
                    [{ Value: 100000000, Label: "試用綁卡" }, { Value: 100000001, Label: "直接付款" }]
                })
                throw InvalidManifest();
        }

        var namesByOrganization = schemas.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Entities.Where(IsTenantGuardEntity)
                .Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var allNames = namesByOrganization.Values.SelectMany(names => names).ToHashSet(StringComparer.Ordinal);
        if (allNames.Count == 0) throw InvalidManifest();

        var result = new Dictionary<string, StepRegistration[]>(StringComparer.Ordinal);
        foreach (var organization in PlatformOrganizations)
        {
            var steps = new List<StepRegistration>();
            foreach (var entity in namesByOrganization[organization].Order(StringComparer.Ordinal))
            {
                var enabled = namesByOrganization.ToDictionary(pair => pair.Key,
                    pair => pair.Value.Contains(entity), StringComparer.Ordinal);
                steps.AddRange(new[]
                {
                    GuardStep(entity, "Create", enabled),
                    GuardStep(entity, "Update", enabled)
                });
            }
            result[organization] = steps.ToArray();
        }
        return result;
    }

    /// <summary>只納入 G1 新表的必填 account 教會查閱，保留組織擁有的宮格組。</summary>
    private static bool IsTenantGuardEntity(Schema.SchemaEntity entity)
    {
        if (!entity.IsNew || entity.Fields.All(field => field.Phase != 9)) return false;
        return entity.Fields.Any(field => field.LogicalName == TenantReferenceAttribute && field.Phase == 9 &&
            field.Type == "lookup" && field.Target == "account" && field.Required);
    }

    /// <summary>限制本次產品增量與付款意圖的啟用向量，防止記憶體候選擴張至其他測試組織。</summary>
    private static bool IsGoodShepherdGuard(string entity) =>
        entity == PaymentIntentEntity || G4ProductPhase.IsPlatformTable(entity) || G5ProductPhase.IsSurveyTable(entity);

    /// <summary>付款意圖更新同時監看租戶與啟用方式。其他 G1 實體維持單欄觸發與映像。</summary>
    private static IReadOnlyList<string> GuardUpdateAttributes(string entity) => entity == PaymentIntentEntity
        ? [TenantReferenceAttribute, ActivationModeAttribute]
        : [TenantReferenceAttribute];

    /// <summary>場地鎖的範圍來自場地，獨立組件只可對指定測試組織建立單一步驟，完整配置由本地生成。</summary>
    internal static RegistrationManifest LoadVenueSlotGuard(string organization)
    {
        if (organization != "goodshepherd20") throw InvalidManifest();
        var enabled = PlatformOrganizations.ToDictionary(name => name, name => name == organization, StringComparer.Ordinal);
        var step = GuardStep("new_venueslotlock", "Create", enabled) with
        {
            Type = "SpeechMessage.Dynamics.Venue.Guards.VenueSlotGuardPlugin"
        };
        return new RegistrationManifest { AssemblyName = VenueAssemblyName, Steps = Array.AsReadOnly(new[] { step }) };
    }

    /// <summary>為一個 schema 衍生實體建立固定 PreValidation 步驟及精確組織啟用向量。</summary>
    private static StepRegistration GuardStep(string entity, string message,
        IReadOnlyDictionary<string, bool> enabledByOrganization) => new()
    {
        Module = "platform",
        Type = TenantReferenceGuardType,
        Message = message,
        Entity = entity,
        Stage = "PreValidation",
        Mode = "Synchronous",
        Rank = 1,
        FilteringAttributes = message == "Update" ? GuardUpdateAttributes(entity) : Array.Empty<string>(),
        Images = message == "Update" ? [new RegistrationImage
        {
            Name = TenantReferenceImage,
            Type = "PreImage",
            Attributes = GuardUpdateAttributes(entity)
        }] : Array.Empty<RegistrationImage>(),
        UnsecureConfig = "{\"entity\":\"" + entity + "\"}",
        SecureConfig = "",
        EnabledByOrganization = new Dictionary<string, bool>(enabledByOrganization, StringComparer.Ordinal),
        Legacy = Array.Empty<LegacyStepReference>(),
        ShadowReport = new ShadowReport(),
        Live = new StepLiveRegistration { Tier = "live", TokenKey = false }
    };

    /// <summary>
    /// 核心入口驗證完整候選及組件產品邊界，不會默默刪去呼叫端傳入的不適用組件。
    /// 既有正式組織的 catalog／人工確認規則由上層保留；此純值關卡不授予連線權。
    /// </summary>
    internal static void ValidateForOrganization(RegistrationDocument document, string organization)
    {
        ValidateDocument(document);
        if (document.Assemblies.Any(assembly => !IsAssemblyAllowed(assembly.AssemblyName, organization) ||
            assembly.AssemblyName == GuardAssemblyName && organization != G1SecondBatch.Organization &&
            assembly.Steps.Any(step => IsGoodShepherdGuard(step.Entity))))
            throw InvalidManifest();
    }

    /// <summary>
    /// 精確組件用途映射：平台僅三個新產品，教會組件不得進好管家與好學會。
    /// 其他既有組織只保留原教會組件相容性；未知組織仍須先由 catalog 拒絕。
    /// </summary>
    internal static bool IsAssemblyAllowed(string assemblyName, string organization) => assemblyName switch
    {
        VenueAssemblyName or ScopeAssemblyName => organization == "goodshepherd20",
        PlatformAssemblyName or GuardAssemblyName => organization is "goodshepherd20" or "construction" or "association",
        "SpeechMessage.Dynamics.Plugins" or "SpeechMessage.Dynamics.Workflows" =>
            !string.IsNullOrWhiteSpace(organization) && organization is not ("construction" or "association"),
        _ => false
    };

    /// <summary>磁碟與程式內候選共用三組件上限及精確身分驗證，重複組件不得被投影隱藏。</summary>
    private static void ValidateDocument(RegistrationDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.SchemaVersion != 2 || document.Assemblies is null || document.Assemblies.Count is < 1 or > 3)
            throw InvalidManifest();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in document.Assemblies)
        {
            if (assembly is null || !names.Add(assembly.AssemblyName)) throw InvalidManifest();
            Validate(assembly);
        }
    }

    /// <summary>核心亦呼叫此驗證，防止程式內自行建立的候選繞過檔案格式關卡。</summary>
    internal static void Validate(RegistrationManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        // 專用清冊沒有外部輸入，連啟用向量與映像也必須逐值等於固定來源。
        if (manifest.AssemblyName is VenueAssemblyName or ScopeAssemblyName)
        {
            var expected = manifest.AssemblyName == VenueAssemblyName
                ? LoadVenueSlotGuard("goodshepherd20")
                : LoadG45ScopeGuards("goodshepherd20");
            if (JsonSerializer.Serialize(manifest) != JsonSerializer.Serialize(expected))
                throw InvalidManifest();
            return;
        }
        if (manifest.SchemaVersion != 2 || manifest.AssemblyName is not
            ("SpeechMessage.Dynamics.Plugins" or "SpeechMessage.Dynamics.Workflows" or PlatformAssemblyName or GuardAssemblyName) ||
            manifest.Steps is null || manifest.Activities is null ||
            manifest.Steps.Count + manifest.Activities.Count is < 1 or > 256) throw InvalidManifest();
        var isPlatformAssembly = manifest.AssemblyName == PlatformAssemblyName;
        var isGuardAssembly = manifest.AssemblyName == GuardAssemblyName;
        if (isGuardAssembly && (manifest.Activities.Count != 0 || manifest.ActivityGroup != "")) throw InvalidManifest();
        if (isPlatformAssembly && (manifest.Steps.Count is < 3 or > 256 || manifest.Activities.Count != 0 ||
            !string.IsNullOrEmpty(manifest.ActivityGroup))) throw InvalidManifest();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var legacyIds = new HashSet<Guid>();
        foreach (var step in manifest.Steps)
        {
            if (step is null || !ValidModule(manifest.AssemblyName, step.Module) || string.IsNullOrWhiteSpace(step.Type) ||
                !ValidName(step.Entity) || step.Message is not ("Create" or "Update" or "Delete") ||
                step.Stage is not ("PreValidation" or "PreOperation" or "PostOperation") ||
                step.Mode is not ("Synchronous" or "Asynchronous") || step.Rank <= 0 ||
                (step.Mode == "Asynchronous" && step.Stage != "PostOperation") ||
                step.FilteringAttributes is null || step.Images is null || step.Legacy is null ||
                step.EnabledByOrganization is null || step.ShadowReport is null ||
                step.SecureConfig is null || step.UnsecureConfig is null ||
                (step.Message == "Update" && step.FilteringAttributes.Count == 0) ||
                (step.Message != "Update" && step.FilteringAttributes.Count != 0) ||
                !ValidNames(step.FilteringAttributes) ||
                !keys.Add(StepKey(step))) throw InvalidManifest();
            var imageNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var image in step.Images)
            {
                if (image is null || !ValidName(image.Name) || !imageNames.Add(image.Name) ||
                    image.Type is not ("PreImage" or "PostImage") || image.Attributes is null ||
                    image.Attributes.Count == 0 || !ValidNames(image.Attributes) ||
                    (step.Message == "Create" && image.Type == "PreImage") ||
                    (step.Message == "Delete" && image.Type == "PostImage") ||
                    (image.Type == "PostImage" && step.Stage != "PostOperation")) throw InvalidManifest();
            }
            if (step.EnabledByOrganization.Keys.Any(organization => !IsKnownOrganization(organization))) throw InvalidManifest();
            ValidateReport(step.ShadowReport);
            if (step.Module == "diagnostics")
            {
                if (step.Live is not null) throw InvalidManifest();
            }
            else ValidateLive(step.Live);
            foreach (var legacy in step.Legacy)
                if (legacy is null || string.IsNullOrWhiteSpace(legacy.Assembly) || string.IsNullOrWhiteSpace(legacy.Type) ||
                    !Guid.TryParseExact(legacy.StepId, "D", out var id) || id == Guid.Empty || !legacyIds.Add(id)) throw InvalidManifest();
            ValidateConfiguration(manifest.AssemblyName, step);
        }
        if (isPlatformAssembly || isGuardAssembly) ValidatePlatformSteps(manifest.Steps, isGuardAssembly);
        var activityTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var activity in manifest.Activities)
        {
            if (activity is null || !ValidModule(activity.Module) || string.IsNullOrWhiteSpace(activity.Type) ||
                string.IsNullOrWhiteSpace(activity.DisplayName) || string.IsNullOrWhiteSpace(manifest.ActivityGroup) ||
                !activityTypes.Add(activity.Type) || activity.Legacy is null || activity.ShadowReport is null) throw InvalidManifest();
            ValidateReport(activity.ShadowReport);
            ValidateLive(activity.Live);
            foreach (var legacy in activity.Legacy)
                if (legacy is null || string.IsNullOrWhiteSpace(legacy.Assembly) || string.IsNullOrWhiteSpace(legacy.Type)) throw InvalidManifest();
        }
    }

    /// <summary>diagnostics 保留舊設定語法，其餘外殼只接受 Shadow／Live 及 scalar options。</summary>
    private static void ValidateConfiguration(string assemblyName, StepRegistration step)
    {
        if (step.UnsecureConfig.Length is < 1 or > 4096 || step.SecureConfig.Length > 4096) throw InvalidManifest();
        try
        {
            using var document = JsonDocument.Parse(step.UnsecureConfig, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw InvalidManifest();
            Schema.SchemaFiles.RejectDuplicateProperties(root);
            if (step.Module == "diagnostics")
            {
                DeploymentEngine.ValidateConfigurationTemplate(step);
                return;
            }
            if (assemblyName is PlatformAssemblyName or GuardAssemblyName)
            {
                if (assemblyName == GuardAssemblyName) ValidateTenantGuardConfiguration(root, step);
                else ValidatePlatformConfiguration(root, step);
                return;
            }
            if (!root.TryGetProperty("mode", out var mode) || mode.ValueKind != JsonValueKind.String ||
                mode.GetString() is not ("Shadow" or "Live") ||
                root.EnumerateObject().Any(property => property.Name is not ("mode" or "options"))) throw InvalidManifest();
            if (mode.GetString() == "Shadow" && step.SecureConfig.Length != 0) throw InvalidManifest();
            if (mode.GetString() == "Live" && step.SecureConfig is not ("" or "${secret:TokenKey}")) throw InvalidManifest();
            if (root.TryGetProperty("options", out var options) &&
                (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any(property =>
                    property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)))) throw InvalidManifest();
        }
        catch (JsonException)
        {
            throw InvalidManifest();
        }
    }

    /// <summary>活動只使用既有模組白名單；活動清單沒有組件專屬 platform 模組。</summary>
    private static bool ValidModule(string value) =>
        value is "diagnostics" or "localization" or "weeklyreports" or "attendance" or "lessons" or
            "appointments" or "qrcodes" or "care" or "fees" or "messaging";

    /// <summary>步驟沿用既有模組白名單；platform 僅在精確 F3 組件身分下開放。</summary>
    private static bool ValidModule(string assemblyName, string value) =>
        ValidModule(value) ||
        (assemblyName is PlatformAssemblyName or GuardAssemblyName && value == "platform");

    /// <summary>
    /// 依各自組件驗證 F3 的三個固定事件或依 phase 清單產生的守門步驟。
    /// guard 只接受受限 Create／Update PreValidation 形狀，實體名單由 LoadTenantGuards 自核定組織的分層清單推導。
    /// </summary>
    /// <param name="steps">已通過通用資料欄位、組織代碼及唯一步驟鍵檢查的本組件候選。</param>
    /// <param name="guards">指定驗證獨立守門組件的同步步驟契約。</param>
    private static void ValidatePlatformSteps(IReadOnlyList<StepRegistration> steps, bool guards)
    {
        foreach (var step in steps)
        {
            var validEvent = guards
                ? step.Entity is not ("new_platformquotasnapshot" or G5ProductPhase.Answer) &&
                    step.Type == TenantReferenceGuardType && step.Module == "platform" && step.Entity.StartsWith("new_", StringComparison.Ordinal) && step.Rank == 1 &&
                    step.Mode == "Synchronous" && step.Stage == "PreValidation" &&
                    (step.Message == "Create" && step.FilteringAttributes.Count == 0 && step.Images.Count == 0 ||
                     step.Message == "Update" && step.FilteringAttributes.SequenceEqual(GuardUpdateAttributes(step.Entity), StringComparer.Ordinal) &&
                     step.Images.Count == 1 && step.Images[0].Name == TenantReferenceImage && step.Images[0].Type == "PreImage" &&
                     step.Images[0].Attributes.SequenceEqual(GuardUpdateAttributes(step.Entity), StringComparer.Ordinal))
                : step.Type switch
            {
                PlatformSlotRequestType => step.Module == "platform" && step.Message == "Create" &&
                    step.Entity == "new_slotrequest" && step.Stage == "PreOperation" && step.Mode == "Synchronous" &&
                    step.Rank == 1 && step.FilteringAttributes.Count == 0 && step.Images.Count == 0,
                PlatformChannelCreatedType when step.Message == "Create" =>
                    step.Module == "platform" && step.Entity == "new_linechannel" &&
                    step.Stage == "PostOperation" && step.Mode == "Synchronous" && step.Rank == 1 &&
                    step.FilteringAttributes.Count == 0 && step.Images.Count == 0,
                PlatformChannelCreatedType when step.Message == "Update" =>
                    step.Module == "platform" && step.Entity == "new_linechannel" &&
                    step.Stage == "PreOperation" && step.Mode == "Synchronous" && step.Rank == 1 &&
                    step.FilteringAttributes.Count == 1 &&
                    string.Equals(step.FilteringAttributes[0], "new_product", StringComparison.Ordinal) &&
                    step.Images.Count == 1 && step.Images[0].Name == "ProductBefore" &&
                    step.Images[0].Type == "PreImage" && step.Images[0].Attributes.Count == 1 &&
                    string.Equals(step.Images[0].Attributes[0], "new_product", StringComparison.Ordinal),
                _ => false
            };
            var validOrganizationFlags = guards
                ? step.EnabledByOrganization.Count == PlatformOrganizations.Length &&
                    PlatformOrganizations.All(name => step.EnabledByOrganization.TryGetValue(name, out var enabled) &&
                        (!IsGoodShepherdGuard(step.Entity) || enabled == (name == "goodshepherd20")))
                : step.EnabledByOrganization.Count == PlatformOrganizations.Length &&
                    PlatformOrganizations.All(name => step.EnabledByOrganization.TryGetValue(name, out var enabled) && enabled);
            if (!validEvent || step.Legacy.Count != 0 ||
                step.Live is not { Tier: "live", TokenKey: false, Reason: "" } ||
                step.Live.Evidence is not { File: "", Sha256: "", At: "", Result: "" } ||
                step.ShadowReport is not { File: "", Differences: null, Basis: "" } ||
                !validOrganizationFlags)
                throw InvalidManifest();
        }

        if (guards)
        {
            foreach (var group in steps.GroupBy(step => step.Entity, StringComparer.Ordinal))
            {
                if (group.Count() != 2 || !group.Select(step => step.Message).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(["Create", "Update"]) || PlatformOrganizations.Any(name =>
                        group.First().EnabledByOrganization[name] != group.Last().EnabledByOrganization[name]))
                    throw InvalidManifest();
            }
            return;
        }

        var eventKeys = steps.Select(step => string.Join("|", step.Type, step.Message, step.Entity,
            step.Stage, step.Mode, step.Rank.ToString(CultureInfo.InvariantCulture)))
            .ToHashSet(StringComparer.Ordinal);
        if (steps.Count != 3 || eventKeys.Count != 3 ||
            !eventKeys.Contains(string.Join("|", PlatformSlotRequestType, "Create", "new_slotrequest",
                "PreOperation", "Synchronous", "1")) ||
            !eventKeys.Contains(string.Join("|", PlatformChannelCreatedType, "Create", "new_linechannel",
                "PostOperation", "Synchronous", "1")) ||
            !eventKeys.Contains(string.Join("|", PlatformChannelCreatedType, "Update", "new_linechannel",
                "PreOperation", "Synchronous", "1")))
            throw InvalidManifest();
    }

    /// <summary>平台設定只接受完整三組織 products map；未知鍵、缺鍵、額外欄位與 secure config 均 fail closed。</summary>
    /// <param name="root">已解析且已拒絕遞迴重複屬性的 JSON 物件。</param>
    /// <param name="step">本次平台步驟純資料；不解析或保留任何秘密值。</param>
    private static void ValidatePlatformConfiguration(JsonElement root, StepRegistration step)
    {
        if (step.SecureConfig.Length != 0 || root.ValueKind != JsonValueKind.Object ||
            root.EnumerateObject().Count() != 1 || !root.TryGetProperty("products", out var products) ||
            products.ValueKind != JsonValueKind.Object || products.EnumerateObject().Count() != 3 ||
            !HasProduct(products, "goodshepherd20", "GoodShepherd2") ||
            !HasProduct(products, "construction", "GoodButler") ||
            !HasProduct(products, "association", "GoodGuild")) throw InvalidManifest();
    }

    /// <summary>守門步驟設定只綁定 manifest 自身的單一 entity 身分，沒有產品或 caller 傳入的 tenant 值。</summary>
    private static void ValidateTenantGuardConfiguration(JsonElement root, StepRegistration step)
    {
        if (step.SecureConfig.Length != 0 || root.ValueKind != JsonValueKind.Object ||
            root.EnumerateObject().Count() != 1 || !root.TryGetProperty("entity", out var entity) ||
            entity.ValueKind != JsonValueKind.String || !string.Equals(entity.GetString(), step.Entity, StringComparison.Ordinal))
            throw InvalidManifest();
    }

    /// <summary>以精確 key 與字串值查驗單一產品，不接受大小寫變體、非字串或呼叫端新增名稱。</summary>
    private static bool HasProduct(JsonElement products, string organization, string product) =>
        products.TryGetProperty(organization, out var value) && value.ValueKind == JsonValueKind.String &&
        string.Equals(value.GetString(), product, StringComparison.Ordinal);

    /// <summary>穩定鍵涵蓋所有註冊語意；同型別不同順位仍為不同步驟。</summary>
    internal static string StepKey(StepRegistration step) => string.Join("|", step.Type, step.Message, step.Entity,
        step.Stage, step.Mode, step.Rank.ToString(CultureInfo.InvariantCulture));

    /// <summary>欄位或映像名使用有長度上限的 ASCII schema 識別字，不允許任意字串。</summary>
    private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    /// <summary>欄位清單必須有界、合法且逐筆唯一，不以 Distinct 隱藏衝突。</summary>
    private static bool ValidNames(IReadOnlyList<string> values) => values.Count <= 128 &&
        values.All(ValidName) && values.Distinct(StringComparer.Ordinal).Count() == values.Count;

    /// <summary>註冊旗標只接受本階段四個核定測試組織，不以任意 caller key 擴張 Plugin 範圍。</summary>
    private static bool IsKnownOrganization(string value) =>
        value is "goodshepherdback" or "goodshepherd20" or "construction" or "association";

    /// <summary>報告基準保持未驗收與實機、離線、閱讀對照的區別，不自行推導證據。</summary>
    private static void ValidateReport(ShadowReport report)
    {
        if (report.Differences < 0 || report.Basis is not ("" or "legacy-golden" or
            "reading" or "deferred-to-P7" or "new")) throw InvalidManifest();
    }

    /// <summary>
    /// 分級及證據只在本次結構候選驗證；dormant必有理由，pass必有可定位的完整摘要。
    /// 不讀取證據檔、不解析金鑰，失敗在任何SDK連線或切換之前拒絕整份文件。
    /// </summary>
    /// <param name="live">步驟或活動的操作區域純資料；缺少一律拒絕。</param>
    private static void ValidateLive(LiveRegistration? live)
    {
        if (live is null || live.Tier is not ("live" or "dormant") || live.Reason is null ||
            (live.Tier == "dormant" && !HasProposalPrefix(live.Reason)) ||
            live.Evidence is not { } evidence || evidence.Result is not ("" or "pass") ||
            evidence.File is null || evidence.Sha256 is null || evidence.At is null) throw InvalidManifest();
        if (evidence.Result == "pass" &&
            (string.IsNullOrWhiteSpace(evidence.File) || evidence.Sha256.Length != 64 ||
             !evidence.Sha256.All(char.IsAsciiHexDigit) ||
             !DateTime.TryParseExact(evidence.At, "yyyy-MM-dd HH:mm 'Asia/Taipei (UTC+08:00)'",
                 CultureInfo.InvariantCulture, DateTimeStyles.None, out _))) throw InvalidManifest();
    }

    /// <summary>線性檢查固定提案前綴，不配置正規運算式、保留理由或允許無編號的dormant決策。</summary>
    /// <param name="reason">本次候選理由；格式為P加階段數字、-PROP-及三位編號。</param>
    /// <returns>前綴完整且編號不是四位以上時為true，後續中文說明不受影響。</returns>
    private static bool HasProposalPrefix(string reason)
    {
        var separator = reason.IndexOf("-PROP-", StringComparison.Ordinal);
        if (separator < 2 || reason.Length < separator + 9 || reason[0] != 'P') return false;
        for (var index = 1; index < separator; index++)
            if (!char.IsAsciiDigit(reason[index])) return false;
        for (var index = separator + 6; index < separator + 9; index++)
            if (!char.IsAsciiDigit(reason[index])) return false;
        return reason.Length == separator + 9 || !char.IsAsciiDigit(reason[separator + 9]);
    }

    /// <summary>固定摘要不攜帶 JSON、secret、檔案內容或內層解析例外。</summary>
    private static InvalidDataException InvalidManifest() => new("註冊清單版本、身分或設定無效。");
}
