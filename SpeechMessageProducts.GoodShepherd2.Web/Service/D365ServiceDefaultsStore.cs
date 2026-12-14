/*
檔案整體說明
目的與定位：G3-3 首次開啟服務管理頁時，將已核對的公版職分、互斥群組及關聯冪等投影至固定 goodshepherd20 組織。
主要功能與流程：先以同一部署的 Published metadata 驗證三個既有實體、必要欄位、型別、Owner、Audit、並行能力與 Active alternate key，
再按教會與穩定代碼讀取現況。只建立缺少的列，既有列必須與版次化種子投影完全相符；所有缺列以一筆 ExecuteTransactionRequest 提交，
並以新租約按原商業鍵讀回未知結果。D365 只保存運行投影，MaximumCount、Description、Reason 仍由版本化內嵌種子提供。
信任邊界與資源生命週期：Host 僅在通過當次 F6／F8 後呼叫本介面，部署組織固定為 goodshepherd20；組織、教會與服務代碼共同隔離讀寫。
本類只借用 Host 擁有的 Dataverse manager，每次同步操作用 WhoAmI 驗證租約，取消或錯誤由租約 helper fault 並 Dispose；不保存操作者、連線、快取或背景工作。
失敗與驗證：未知欄鍵、重複鍵、投影漂移、範圍錯誤或交易後讀回不完整皆拒絕；合成 SDK 測試只證明離線契約，不代表 Published 實機或 LiveGS2 已完成。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>只在已發布服務預設結構完全相符時允許初始化資料列。</summary>
internal static class D365ServiceDefaultsSchemaCapability
{
    private static readonly Guid GoodsShepherd20Organization =
        Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const int Yes = 100000001;
    private const int RedConflict = 100000000;

    /// <summary>於固定 goodshepherd20 租約逐表核對三個既有服務預設實體。</summary>
    internal static IReadOnlyList<string> ReadMissing(IDataverseConnectionManager manager, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization,
            service =>
            {
                var missing = new List<string>();
                Validate(ReadPublished(service, "new_servicerole"), "new_servicerole", "new_serviceroleid",
                    "new_ak_servicerole", ["new_code", "new_tenantid"], missing, serviceRole: true);
                Validate(ReadPublished(service, "new_conflictgroup"), "new_conflictgroup", "new_conflictgroupid",
                    "new_ak_conflictgroup", ["new_code", "new_tenantid"], missing, conflictGroup: true);
                Validate(ReadPublished(service, "new_conflictmember"), "new_conflictmember", "new_conflictmemberid",
                    "new_ak_conflictmember", ["new_conflictgroupid", "new_serviceroleid"], missing, conflictMember: true);
                return (IReadOnlyList<string>)Array.AsReadOnly(missing.OrderBy(value => value, StringComparer.Ordinal).ToArray());
            }, ct);

    /// <summary>只讀已發布 metadata，避免把未發布候選或工作中欄位當成資料端能力。</summary>
    private static EntityMetadata? ReadPublished(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        return response?.EntityMetadata is { } metadata && metadata.LogicalName == logicalName ? metadata : null;
    }

    /// <summary>核對主鍵、擁有權、稽核、並行、必要欄型與唯一 Active 鍵。</summary>
    private static void Validate(EntityMetadata? metadata, string logicalName, string primaryId, string keyName,
        string[] keyAttributes, List<string> missing, bool serviceRole = false, bool conflictGroup = false,
        bool conflictMember = false)
    {
        if (metadata is null)
        {
            missing.Add($"{logicalName}:published-entity");
            return;
        }

        if (metadata.PrimaryIdAttribute != primaryId || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true)
            missing.Add($"{logicalName}:primary-owner-audit-concurrency");
        if (!HasActiveKey(metadata, keyName, keyAttributes)) missing.Add($"{logicalName}.{keyName}:active-key");

        RequireString(metadata, "new_name", 100, true, logicalName, missing);
        RequireLookup(metadata, "new_tenantid", "account", true, logicalName, missing);
        if (serviceRole)
        {
            RequireString(metadata, "new_code", 50, true, logicalName, missing);
            RequireString(metadata, "new_aliases", 200, false, logicalName, missing);
            RequireInteger(metadata, "new_requiredcount", false, logicalName, missing);
            RequireInteger(metadata, "new_sortorder", false, logicalName, missing);
            RequirePicklist(metadata, "new_category", Enumerable.Range(100000000, 8).ToArray(), logicalName, missing);
            RequirePicklist(metadata, "new_isactive", [100000000, Yes], logicalName, missing);
        }
        if (conflictGroup)
        {
            RequireString(metadata, "new_code", 50, true, logicalName, missing);
            RequirePicklist(metadata, "new_level", [RedConflict, 100000001], logicalName, missing);
        }
        if (conflictMember)
        {
            RequireLookup(metadata, "new_conflictgroupid", "new_conflictgroup", true, logicalName, missing);
            RequireLookup(metadata, "new_serviceroleid", "new_servicerole", true, logicalName, missing);
        }
    }

    /// <summary>字串長度、型別與必要性須完全符合已發布 metadata。</summary>
    private static void RequireString(EntityMetadata metadata, string name, int length, bool required,
        string entity, List<string> missing)
    {
        var field = metadata.Attributes?.SingleOrDefault(item => item?.LogicalName == name) as StringAttributeMetadata;
        if (field?.MaxLength != length || Required(field) != required)
            missing.Add($"{entity}.{name}:string-shape");
    }

    /// <summary>查閱欄須保留指定目標，避免錯表識別被接受。</summary>
    private static void RequireLookup(EntityMetadata metadata, string name, string target, bool required,
        string entity, List<string> missing)
    {
        var field = metadata.Attributes?.SingleOrDefault(item => item?.LogicalName == name) as LookupAttributeMetadata;
        if (field?.Targets is not { Length: 1 } targets || targets[0] != target || Required(field) != required)
            missing.Add($"{entity}.{name}:lookup-shape");
    }

    /// <summary>整數欄須明確存在並符合 RequiredLevel。</summary>
    private static void RequireInteger(EntityMetadata metadata, string name, bool required,
        string entity, List<string> missing)
    {
        var field = metadata.Attributes?.SingleOrDefault(item => item?.LogicalName == name) as IntegerAttributeMetadata;
        if (field is null || Required(field) != required) missing.Add($"{entity}.{name}:integer-shape");
    }

    /// <summary>Choice 必須是局部選項且包含目前投影會寫入的全部整數代碼。</summary>
    private static void RequirePicklist(EntityMetadata metadata, string name, int[] expected,
        string entity, List<string> missing)
    {
        var field = metadata.Attributes?.SingleOrDefault(item => item?.LogicalName == name) as PicklistAttributeMetadata;
        var actual = field?.OptionSet?.Options?.Where(option => option?.Value is not null)
            .Select(option => option!.Value!.Value).ToHashSet();
        if (field?.OptionSet?.IsGlobal != false || actual is null || expected.Any(value => !actual.Contains(value)))
            missing.Add($"{entity}.{name}:choice-values");
    }

    /// <summary>Active 鍵名稱與欄序均須吻合，不接受同欄但不同順序的替代索引。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string keyName, string[] attributes) =>
        metadata.Keys?.Count(key => key?.LogicalName == keyName &&
            key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes?.SequenceEqual(attributes, StringComparer.Ordinal) == true) == 1;

    /// <summary>將 Microsoft metadata RequiredLevel 轉為穩定布林條件。</summary>
    private static bool? Required(AttributeMetadata? metadata) => metadata?.RequiredLevel?.Value switch
    {
        AttributeRequiredLevel.ApplicationRequired => true,
        AttributeRequiredLevel.None or AttributeRequiredLevel.Recommended => false,
        _ => null
    };
}

/// <summary>將內嵌 G3-3 種子投影至 phase 11 既有表，使用原鍵冪等建立且不更新任何既有列。</summary>
internal sealed class D365ServiceDefaultsStore : IServiceDefaultsStore
{
    private const string RoleTable = "new_servicerole";
    private const string GroupTable = "new_conflictgroup";
    private const string MemberTable = "new_conflictmember";
    private const int MaximumRowsPerRead = 500;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>建立固定測試組織的 scoped store；連線池由 Host 擁有，本物件只借用 lease。</summary>
    internal D365ServiceDefaultsStore(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("服事預設資料端只允許固定 goodshepherd20 部署。");
    }

    /// <summary>先核 Published 結構，再以單一交易補齊缺列；已存在資料只驗證、不覆寫。</summary>
    public Task EnsureAsync(Guid organizationId, Guid churchId, ServiceDefaultsSnapshot seeds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organizationId != deployment.OrganizationId || organizationId == Guid.Empty || churchId == Guid.Empty)
            throw new InvalidOperationException("服事預設資料範圍與固定部署不符。");
        ArgumentNullException.ThrowIfNull(seeds);
        ValidateSeeds(seeds);
        EnsurePublishedSchema(ct);

        try
        {
            if (!Run(service => EnsureWithService(service, churchId, seeds, ct), ct))
                throw new InvalidOperationException("服事預設建立後未讀回完整三表。");
            return Task.CompletedTask;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception writeFailure)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                EnsurePublishedSchema(ct);
                var complete = Run(service => IsComplete(service, churchId, seeds, ct), ct);
                if (complete) return Task.CompletedTask;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception readbackFailure)
            {
                throw new AggregateException("服事預設交易結果未知，依原教會及代碼讀回亦失敗。",
                    writeFailure, readbackFailure);
            }

            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>每次操作重新讀 Published metadata；缺欄、鍵或權限前置時不查任何業務列。</summary>
    private void EnsurePublishedSchema(CancellationToken ct)
    {
        var missing = D365ServiceDefaultsSchemaCapability.ReadMissing(manager, ct);
        if (missing.Count != 0)
            throw new InvalidOperationException("G3-3 服務預設 Published schema 未通過：" + string.Join("、", missing));
    }

    /// <summary>一個 lease 僅處理單教會，不將 SDK 物件帶離同步呼叫或跨請求保存。</summary>
    private T Run<T>(Func<IOrganizationService, T> operation, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, operation, ct);

    /// <summary>讀取現況、建立缺少的角色／群組／成員並在提交後重讀完整原鍵集合。</summary>
    private static bool EnsureWithService(IOrganizationService service, Guid churchId,
        ServiceDefaultsSnapshot seeds, CancellationToken ct)
    {
        var roles = ReadByTenant(service, RoleTable, churchId,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_category", "new_aliases", "new_requiredcount", "new_sortorder", "new_isactive", "statecode"));
        var groups = ReadByTenant(service, GroupTable, churchId,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_level", "statecode"));
        var requests = new OrganizationRequestCollection();
        var roleIds = ValidateRoles(churchId, seeds, roles, requests);
        var groupIds = ValidateGroups(churchId, seeds, groups, requests);
        var members = ReadMembers(service, churchId, groupIds.Values);
        ValidateMembers(churchId, seeds, roleIds, groupIds, members, requests);
        if (requests.Count > 100)
            throw new InvalidOperationException("服事預設初始化請求數超出單一交易上限。");
        ct.ThrowIfCancellationRequested();
        if (requests.Count != 0)
        {
            var response = service.Execute(new ExecuteTransactionRequest
            {
                Requests = requests,
                ReturnResponses = false
            });
            if (response is not ExecuteTransactionResponse)
                throw new InvalidOperationException("服事預設建立交易未回傳確認回應。");
        }
        ct.ThrowIfCancellationRequested();
        return IsComplete(service, churchId, seeds, ct);
    }

    /// <summary>依教會及預期種子商業鍵讀回三表並檢查全部投影，額外自訂角色仍保留。</summary>
    private static bool IsComplete(IOrganizationService service, Guid churchId, ServiceDefaultsSnapshot seeds,
        CancellationToken ct)
    {
        var roles = ReadByTenant(service, RoleTable, churchId,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_category", "new_aliases", "new_requiredcount", "new_sortorder", "new_isactive", "statecode"));
        var groups = ReadByTenant(service, GroupTable, churchId,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_level", "statecode"));
        var roleMap = ValidateRoles(churchId, seeds, roles);
        var groupMap = ValidateGroups(churchId, seeds, groups);
        var members = ReadMembers(service, churchId, groupMap.Values);
        ValidateMembers(churchId, seeds, roleMap, groupMap, members);
        ct.ThrowIfCancellationRequested();
        return true;
    }

    /// <summary>規劃只建立缺少鍵的請求；已存在欄位若漂移立即拒絕，絕不靜默更新。</summary>
    internal static ServiceDefaultsCreatePlan BuildCreatePlan(Guid churchId, ServiceDefaultsSnapshot seeds,
        IReadOnlyList<Entity> existingRoles, IReadOnlyList<Entity> existingGroups, IReadOnlyList<Entity> existingMembers)
    {
        if (churchId == Guid.Empty) throw new ArgumentException("教會識別不可為空。", nameof(churchId));
        var requests = new OrganizationRequestCollection();
        var roleMap = ValidateRoles(churchId, seeds, existingRoles, requests);
        var groupMap = ValidateGroups(churchId, seeds, existingGroups, requests);
        ValidateMembers(churchId, seeds, roleMap, groupMap, existingMembers, requests);
        if (requests.Count > 100)
            throw new InvalidOperationException("服事預設初始化請求數超出單一交易上限。");
        return new ServiceDefaultsCreatePlan(requests, groupMap);
    }

    /// <summary>比對既有角色的固定投影，並以 stable code 建立缺少角色。</summary>
    private static Dictionary<string, Guid> ValidateRoles(Guid churchId, ServiceDefaultsSnapshot seeds,
        IReadOnlyList<Entity> rows, OrganizationRequestCollection? requests = null)
    {
        var byCode = Index(rows, RoleTable, "new_code", churchId);
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        for (var index = 0; index < seeds.Roles.Count; index++)
        {
            var seed = seeds.Roles[index];
            if (byCode.TryGetValue(seed.Code, out var row))
            {
                ValidateRole(row, churchId, seed, index + 1);
                ids.Add(seed.Code, row.Id);
            }
            else
            {
                var id = Guid.NewGuid();
                ids.Add(seed.Code, id);
                requests?.Add(new CreateRequest { Target = BuildRole(id, churchId, seed, index + 1) });
            }
        }
        return ids;
    }

    /// <summary>比對既有互斥群組並建立缺列；種子 level 不可被轉成其他 Choice。</summary>
    private static Dictionary<string, Guid> ValidateGroups(Guid churchId, ServiceDefaultsSnapshot seeds,
        IReadOnlyList<Entity> rows, OrganizationRequestCollection? requests = null)
    {
        var byCode = Index(rows, GroupTable, "new_code", churchId);
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var seed in seeds.Groups)
        {
            if (byCode.TryGetValue(seed.Code, out var row))
            {
                ValidateGroup(row, churchId, seed);
                ids.Add(seed.Code, row.Id);
            }
            else
            {
                var id = Guid.NewGuid();
                ids.Add(seed.Code, id);
                requests?.Add(new CreateRequest { Target = BuildGroup(id, churchId, seed) });
            }
        }
        return ids;
    }

    /// <summary>同一教會每個預期群組只能有種子列出的互斥成員，不覆寫或刪除額外資料。</summary>
    private static void ValidateMembers(Guid churchId, ServiceDefaultsSnapshot seeds,
        Dictionary<string, Guid> roleIds, Dictionary<string, Guid> groupIds,
        IReadOnlyList<Entity> rows, OrganizationRequestCollection? requests = null)
    {
        var expected = new HashSet<(Guid GroupId, Guid RoleId)>();
        var actual = new Dictionary<(Guid GroupId, Guid RoleId), Entity>();
        foreach (var group in seeds.Groups)
        foreach (var roleCode in group.RoleCodes)
        {
            var key = (groupIds[group.Code], roleIds[roleCode]);
            expected.Add(key);
        }

        foreach (var row in rows)
        {
            if (row.LogicalName != MemberTable || row.Id == Guid.Empty ||
                ReferenceId(row, "new_tenantid", "account") != churchId ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("服事互斥成員的實體、教會或狀態無效。");
            var key = (ReferenceId(row, "new_conflictgroupid", GroupTable),
                ReferenceId(row, "new_serviceroleid", RoleTable));
            if (!expected.Contains(key) || !actual.TryAdd(key, row))
                throw new InvalidOperationException("服事互斥成員含未預期或重複關聯。");
        }

        foreach (var group in seeds.Groups)
        foreach (var roleCode in group.RoleCodes)
        {
            var groupId = groupIds[group.Code];
            var roleId = roleIds[roleCode];
            if (actual.TryGetValue((groupId, roleId), out var row))
            {
                if (row.GetAttributeValue<string>("new_name") != MemberName(group.Code, roleCode))
                    throw new InvalidOperationException("既有服事互斥成員名稱與固定代碼投影不一致。");
            }
            else
            {
                var member = new Entity(MemberTable, Guid.NewGuid())
                {
                    ["new_name"] = MemberName(group.Code, roleCode),
                    ["new_tenantid"] = new EntityReference("account", churchId),
                    ["new_conflictgroupid"] = new EntityReference(GroupTable, groupId),
                    ["new_serviceroleid"] = new EntityReference(RoleTable, roleId)
                };
                requests?.Add(new CreateRequest { Target = member });
            }
        }
    }

    /// <summary>建立角色運行投影；MaximumCount 與 Description 只由固定內嵌 seed 提供。</summary>
    private static Entity BuildRole(Guid id, Guid churchId, ServiceRoleSeed seed, int sortOrder) => new(RoleTable, id)
    {
        ["new_name"] = seed.Name,
        ["new_tenantid"] = new EntityReference("account", churchId),
        ["new_code"] = seed.Code,
        ["new_category"] = new OptionSetValue(seed.Category),
        ["new_aliases"] = JsonSerializer.Serialize(seed.Aliases),
        ["new_requiredcount"] = seed.MinimumCount,
        ["new_sortorder"] = sortOrder,
        ["new_isactive"] = new OptionSetValue(seed.DefaultEnabled ? 100000001 : 100000000)
    };

    /// <summary>建立已核對互斥群組投影，靜態原因文字由內嵌 seed 保存。</summary>
    private static Entity BuildGroup(Guid id, Guid churchId, ServiceConflictSeed seed) => new(GroupTable, id)
    {
        ["new_name"] = seed.Name,
        ["new_tenantid"] = new EntityReference("account", churchId),
        ["new_code"] = seed.Code,
        ["new_level"] = new OptionSetValue(seed.Level)
    };

    /// <summary>驗證既有角色與固定 seed 的完整運行欄位投影。</summary>
    private static void ValidateRole(Entity row, Guid churchId, ServiceRoleSeed seed, int sortOrder)
    {
        var expectedAliases = JsonSerializer.Serialize(seed.Aliases);
        if (row.LogicalName != RoleTable || row.Id == Guid.Empty || row.GetAttributeValue<string>("new_name") != seed.Name ||
            ReferenceId(row, "new_tenantid", "account") != churchId || row.GetAttributeValue<string>("new_code") != seed.Code ||
            row.GetAttributeValue<OptionSetValue>("new_category")?.Value != seed.Category ||
            row.GetAttributeValue<string>("new_aliases") != expectedAliases ||
            row.GetAttributeValue<int?>("new_requiredcount") != seed.MinimumCount ||
            row.GetAttributeValue<int?>("new_sortorder") != sortOrder ||
            row.GetAttributeValue<OptionSetValue>("new_isactive")?.Value != (seed.DefaultEnabled ? 100000001 : 100000000) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("既有服事項目與固定版次 seed 投影不一致。");
    }

    /// <summary>驗證既有互斥群組及啟用狀態。</summary>
    private static void ValidateGroup(Entity row, Guid churchId, ServiceConflictSeed seed)
    {
        if (row.LogicalName != GroupTable || row.Id == Guid.Empty || row.GetAttributeValue<string>("new_name") != seed.Name ||
            ReferenceId(row, "new_tenantid", "account") != churchId || row.GetAttributeValue<string>("new_code") != seed.Code ||
            row.GetAttributeValue<OptionSetValue>("new_level")?.Value != seed.Level ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("既有互斥群組與固定版次 seed 投影不一致。");
    }

    /// <summary>讀取已發布且屬於單一教會的有限列集合，超量時拒絕不完整快照。</summary>
    private static Entity[] ReadByTenant(IOrganizationService service, string table, Guid churchId, ColumnSet columns)
    {
        var query = new QueryExpression(table) { ColumnSet = columns, TopCount = MaximumRowsPerRead + 1 };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > MaximumRowsPerRead)
            throw new InvalidOperationException("服事預設讀回超過安全上限。");
        return rows.ToArray();
    }

    /// <summary>按預期群組主鍵讀關聯；不以名稱、順位或其他可變顯示欄作識別。</summary>
    private static Entity[] ReadMembers(IOrganizationService service, Guid churchId,
        IEnumerable<Guid> groupIds)
    {
        var ids = groupIds.ToArray();
        if (ids.Length == 0) return Array.Empty<Entity>();
        var query = new QueryExpression(MemberTable)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_conflictgroupid", "new_serviceroleid", "statecode"),
            TopCount = MaximumRowsPerRead + 1
        };
        query.Criteria.AddCondition("new_conflictgroupid", ConditionOperator.In, ids.Cast<object>().ToArray());
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > MaximumRowsPerRead)
            throw new InvalidOperationException("服事互斥關聯讀回超過安全上限。");
        return rows.ToArray();
    }

    /// <summary>依種子代碼建立索引，重複代碼與異教會資料均拒絕。</summary>
    private static Dictionary<string, Entity> Index(IReadOnlyList<Entity> rows, string logicalName,
        string codeField, Guid churchId)
    {
        var result = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (row.LogicalName != logicalName || row.Id == Guid.Empty ||
                ReferenceId(row, "new_tenantid", "account") != churchId ||
                string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(codeField)) ||
                !result.TryAdd(row.GetAttributeValue<string>(codeField)!, row))
                throw new InvalidOperationException("服事預設資料含重複、停用或跨教會代碼。");
        }
        return result;
    }

    /// <summary>以純種子完整性檢查限制請求批次與固定業務鍵，避免錯誤資料進入 SDK。</summary>
    private static void ValidateSeeds(ServiceDefaultsSnapshot seeds)
    {
        if (seeds.Roles is null || seeds.Groups is null || seeds.Roles.Count != 61 || seeds.Groups.Count != 5 ||
            seeds.Roles.Select(role => role.Code).Distinct(StringComparer.Ordinal).Count() != seeds.Roles.Count ||
            seeds.Groups.Select(group => group.Code).Distinct(StringComparer.Ordinal).Count() != seeds.Groups.Count ||
            seeds.Groups.Any(group => group.Level != 100000000 || group.RoleCodes.Count < 2 ||
                group.RoleCodes.Any(code => !seeds.Roles.Any(role => role.Code == code))))
            throw new InvalidOperationException("服事預設必須是完整且版本核對的 61／5 種子。");
    }

    /// <summary>查閱值須同時比對邏輯表與 GUID，避免將同值錯表識別接受。</summary>
    private static Guid ReferenceId(Entity row, string field, string target) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var actualTarget, Id: var id } && actualTarget == target
            ? id : Guid.Empty;

    /// <summary>以固定種子代碼形成可檢查且長度有界的關聯顯示值。</summary>
    private static string MemberName(string groupCode, string roleCode) => $"{groupCode}:{roleCode}";
}

/// <summary>單次初始化的純 Create 計畫，不保留 SDK service 或連線。</summary>
internal sealed record ServiceDefaultsCreatePlan(OrganizationRequestCollection Requests,
    IReadOnlyDictionary<string, Guid> GroupIds);
