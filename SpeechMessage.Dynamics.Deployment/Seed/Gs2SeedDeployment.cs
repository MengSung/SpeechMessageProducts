/*
 * 檔案整體說明
 *
 * 目的與定位：提供 G3-0 測試教會種子的唯讀盤點與 goodshepherd20 實機執行入口，只接受線 C 固定測試教會代碼。
 * 主要流程：嚴格解析命令、持有 G3-0 D365 環境鎖與組織鎖、確認伺服器及測試 Account、驗四把 Active key；
 * 盤點命令只查詢及輸出逐鍵回執，寫入命令則依同教會已發布列執行只 Create 的單一交易，先保存交易回覆的正式識別，之後重新查詢並以主鍵及欄值逐筆驗證 95 個穩定替代鍵。
 * 使用邊界與維護：SDK lease、寫鎖、取消期限及查詢快照只由本次命令持有；資料查詢依唯一 Account GUID 限定，最多收取 400 列，資源反序釋放。
 * 失敗行為：寫入前以 Published metadata 核對每個 Create 欄位的型別、長度、RequiredLevel、Lookup 目標、Choice 值與欄位稽核；
 * 任何結構漂移、錯教會、重複身份、既有種子值修改或 transaction 回應不完整都拒絕，未知結果不重送。
 * 驗證：合成測試在每類欄位漂移時確認交易呼叫為零；LiveGS2 與實際命令回執才證明 D365 種子已寫入及讀回。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Seed;

/// <summary>G3-0 測試教會種子 CLI，採 key-first 讀回與單一 Create transaction，不 Update／Upsert 舊列。</summary>
internal static class Gs2SeedDeployment
{
    internal const string CommandName = "seed-gs2";
    internal const string InspectCommandName = "inspect-gs2-seed";
    private const int MaximumExistingRowsPerBatch = 400;
    private static readonly Guid Goodshepherd20Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly (string Entity, string Key, string[] Attributes)[] RequiredKeys =
    [
        ("new_servicerole", "new_ak_servicerole", ["new_tenantid", "new_code"]),
        ("new_conflictgroup", "new_ak_conflictgroup", ["new_tenantid", "new_code"]),
        ("new_conflictmember", "new_ak_conflictmember", ["new_conflictgroupid", "new_serviceroleid"]),
        ("new_leavetype", "new_ak_leavetype", ["new_tenantid", "new_code", "new_version"])
    ];

    private static readonly SeedAttributeContract[] RequiredAttributes =
    [
        new("new_servicerole", "new_name", AttributeTypeCode.String, 100, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_servicerole", "new_tenantid", AttributeTypeCode.Lookup, null, ["account"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_servicerole", "new_code", AttributeTypeCode.String, 50, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_servicerole", "new_category", AttributeTypeCode.Picklist, null, [], [100000000, 100000001, 100000002, 100000003, 100000004, 100000005, 100000006, 100000007], AttributeRequiredLevel.None, null),
        new("new_servicerole", "new_aliases", AttributeTypeCode.String, 200, [], [], AttributeRequiredLevel.None, null),
        new("new_servicerole", "new_requiredcount", AttributeTypeCode.Integer, null, [], [], AttributeRequiredLevel.None, null),
        new("new_servicerole", "new_isactive", AttributeTypeCode.Picklist, null, [], [100000000, 100000001], AttributeRequiredLevel.None, null),
        new("new_servicerole", "new_qualification", AttributeTypeCode.String, 200, [], [], AttributeRequiredLevel.None, null),
        new("new_conflictgroup", "new_name", AttributeTypeCode.String, 100, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictgroup", "new_tenantid", AttributeTypeCode.Lookup, null, ["account"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictgroup", "new_code", AttributeTypeCode.String, 50, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictgroup", "new_level", AttributeTypeCode.Picklist, null, [], [100000000, 100000001], AttributeRequiredLevel.None, null),
        new("new_conflictmember", "new_name", AttributeTypeCode.String, 100, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictmember", "new_tenantid", AttributeTypeCode.Lookup, null, ["account"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictmember", "new_conflictgroupid", AttributeTypeCode.Lookup, null, ["new_conflictgroup"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_conflictmember", "new_serviceroleid", AttributeTypeCode.Lookup, null, ["new_servicerole"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_leavetype", "new_name", AttributeTypeCode.String, 100, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_leavetype", "new_tenantid", AttributeTypeCode.Lookup, null, ["account"], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_leavetype", "new_code", AttributeTypeCode.String, 30, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_leavetype", "new_version", AttributeTypeCode.Integer, null, [], [], AttributeRequiredLevel.ApplicationRequired, null),
        new("new_leavetype", "new_rules", AttributeTypeCode.Memo, 2000, [], [], AttributeRequiredLevel.None, null),
        new("new_leavetype", "new_effectivefrom", AttributeTypeCode.DateTime, null, [], [], AttributeRequiredLevel.None, "DateOnly")
    ];

    /// <summary>只接受 goodshepherd20 與既有 F12 核准代碼；所有參數在取得鎖或連線前驗完。</summary>
    internal static int Run(string[] args, OrganizationDefinition target, IOrganizationConnector connector, TextWriter output,
        Action<Exception> report, string sharedLockDirectory, string? artifactRoot, TimeSpan? writeLockTimeout,
        CancellationToken cancellationToken)
    {
        if (!TryParse(args, target, out var code, out var inspect))
        {
            output.WriteLine("G3 seed command arguments are invalid or outside goodshepherd20 test scope.");
            return 2;
        }

        var environmentDirectory = Path.Combine(Path.GetDirectoryName(sharedLockDirectory)!, "locks");
        var environmentRemaining = TimeSpan.Zero;
        try
        {
            var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(environmentDirectory, DateTimeOffset.Now,
                out environmentRemaining, "G3Seed");
            using (environmentLock)
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(environmentRemaining);
                var repositoryRoot = DeploymentCli.FindRepositoryRoot();
                var artifactsRoot = Path.GetFullPath(artifactRoot ?? Path.Combine(repositoryRoot, "artifacts", "d365"));
                var organizationRoot = Path.Combine(artifactsRoot, target.Name);
                SchemaDeploymentCli.EnsureNoLinks(organizationRoot);
                using var organizationLock = OrganizationWriteLock.Acquire(organizationRoot,
                    writeLockTimeout ?? TimeSpan.FromMinutes(5), sharedLockDirectory, deadline.Token);
                var operationRoot = DeploymentCli.CreateOperationDirectory(organizationRoot);
                using var lease = connector.Connect(target.Name);
                ProductionGuard.VerifyServer(lease.Service, target, deadline.Token);
                RequireServerIdentity(lease.Service, target, deadline.Token);
                var account = ReadTestChurch(lease.Service, code, deadline.Token);
                Gs2SeedCommand.RequireTestChurch(target.Name, Goodshepherd20Id, account.Id, account);
                Gs2SeedCommand.RequireSeedSources(repositoryRoot, target.Name, Goodshepherd20Id, account.Id, account);

                var expectedRows = Gs2SeedCommand.PrepareRows(repositoryRoot, account.Id);
                RequirePublishedSeedTables(lease.Service, deadline.Token);
                var before = ReadTenantRows(lease.Service, expectedRows, account.Id, deadline.Token);
                var batch = Gs2SeedCreatePlan.Build(expectedRows, before, account.Id);
                if (inspect)
                {
                    _ = SchemaFiles.WriteNew(operationRoot, "seed-gs2-inspection.json", new
                    {
                        Organization = target.Name,
                        OrganizationId = Goodshepherd20Id,
                        TenantCode = code,
                        TenantId = account.Id,
                        ExpectedCount = expectedRows.Count,
                        ExistingVerifiedCount = batch.ReadbackCount,
                        MissingCount = batch.CreateCount,
                        Rows = batch.VerifiedRows
                    });
                    output.WriteLine("G3 seed inspection completed without D365 writes; verified=" +
                        batch.ReadbackCount.ToString(CultureInfo.InvariantCulture) + "; missing=" +
                        batch.CreateCount.ToString(CultureInfo.InvariantCulture) + "; tenant=" + code + ".");
                    return 0;
                }

                _ = SchemaFiles.WriteNew(operationRoot, "seed-gs2-in-flight.json", new
                {
                    Organization = target.Name,
                    OrganizationId = Goodshepherd20Id,
                    TenantCode = code,
                    TenantId = account.Id,
                    CandidateCount = expectedRows.Count,
                    batch.CreateCount,
                    batch.ReadbackCount,
                    ExpectedIdentities = batch.VerifiedRows.Select(row => new { row.Entity, row.SeedIdentity }).ToArray()
                });
                var expectedIdentities = batch.VerifiedRows;
                if (batch.CreateCount != 0)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var response = lease.Service.Execute(batch.Transaction) as ExecuteTransactionResponse;
                    expectedIdentities = BindCreatedIdentities(batch, response);
                    _ = SchemaFiles.WriteNew(operationRoot, "seed-gs2-submitted.json", new
                    {
                        Organization = target.Name,
                        OrganizationId = Goodshepherd20Id,
                        TenantId = account.Id,
                        Rows = expectedIdentities
                    });
                }

                deadline.Token.ThrowIfCancellationRequested();
                var after = ReadTenantRows(lease.Service, expectedRows, account.Id, deadline.Token);
                var readback = Gs2SeedCreatePlan.Build(expectedRows, after, account.Id);
                if (readback.CreateCount != 0 || readback.ReadbackCount != expectedRows.Count ||
                    !readback.VerifiedRows.SequenceEqual(expectedIdentities))
                    throw new InvalidDataException("The G3 seed rows did not pass exact alternate-key and primary ID readback.");
                _ = SchemaFiles.WriteNew(operationRoot, "seed-gs2-readback.json", new
                {
                    Organization = target.Name,
                    OrganizationId = Goodshepherd20Id,
                    TenantCode = code,
                    TenantId = account.Id,
                    ReadbackUtc = DateTimeOffset.UtcNow,
                    batch.CreateCount,
                    batch.ReadbackCount,
                    Rows = readback.VerifiedRows
                });

                output.WriteLine("G3 seed transaction and readback passed; created=" + batch.CreateCount.ToString(CultureInfo.InvariantCulture) +
                    "; retained=" + batch.ReadbackCount.ToString(CultureInfo.InvariantCulture) + "; tenant=" + code + ".");
                return 0;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("G3 seed command cancelled.");
            return 130;
        }
        catch (Gs2SeedMismatchException exception)
        {
            try { report(exception); } catch { }
            output.WriteLine("G3 seed readback mismatch; entity=" + exception.Entity + "; identity=" +
                exception.SeedIdentity + "; attribute=" + exception.Attribute + "; expected=" + exception.ExpectedShape +
                "; actual=" + exception.ActualShape + ". No transaction retry was attempted.");
            return 1;
        }
        catch (Exception exception)
        {
            try { report(exception); } catch { }
            output.WriteLine("G3 seed command failed (" + exception.GetType().Name + "). No automatic transaction retry was attempted.");
            return 1;
        }
    }

    /// <summary>
    /// 以交易子請求之順序將正式 Create 主鍵綁回穩定種子鍵。已存在的主鍵沿用寫前讀回，
    /// 不允許同表重複主鍵或回覆缺件。輸出只含可保存的純值，原 SDK 回覆不跨越本次呼叫。
    /// </summary>
    private static ReadOnlyCollection<Gs2SeedVerifiedRow> BindCreatedIdentities(Gs2SeedCreateBatch batch,
        ExecuteTransactionResponse? response)
    {
        if (response?.Responses is not { } responses || responses.Count != batch.CreateCount)
            throw new InvalidDataException("The G3 seed transaction returned an incomplete create response.");

        var nextResponse = 0;
        var identities = new List<Gs2SeedVerifiedRow>(batch.VerifiedRows.Count);
        var seen = new HashSet<(string Entity, Guid Id)>();
        foreach (var row in batch.VerifiedRows)
        {
            var bound = row;
            if (row.Id == Guid.Empty)
            {
                if (responses[nextResponse++] is not CreateResponse create || create.id == Guid.Empty)
                    throw new InvalidDataException("The G3 seed transaction returned an invalid create ID.");
                bound = row with { Id = create.id };
            }
            if (!seen.Add((bound.Entity, bound.Id)))
                throw new InvalidDataException("The G3 seed transaction returned a repeated create identity.");
            identities.Add(bound);
        }
        return identities.AsReadOnly();
    }

    /// <summary>固定語法只允許一個已核准好牧人測試教會代碼，不接收 caller 提供的 Account GUID。</summary>
    internal static bool TryParse(string[] args, OrganizationDefinition target, out string code)
        => TryParse(args, target, out code, out _);

    /// <summary>盤點命令與寫入命令共用固定教會白名單，呼叫端可區分唯讀模式而不擴大資料範圍。</summary>
    internal static bool TryParse(string[] args, OrganizationDefinition target, out string code, out bool inspect)
    {
        code = "";
        inspect = args.Length > 0 && args[0] == InspectCommandName;
        if (args.Length != 5 || args[0] is not (CommandName or InspectCommandName) || target is not { Kind: "test", Name: "goodshepherd20" } ||
            args[1] != "--org" || args[2] != "goodshepherd20" || args[3] != "--tenant-code" ||
            !TestTenantService.IsAllowedCode("GoodShepherd2", args[4]) || !IsLaneCCode(args[4]))
            return false;
        code = args[4];
        return true;
    }

    /// <summary>G3-0 種子只進入 02 §5.5 的線 C 代碼，不使用線 A／B 或彩排代碼。</summary>
    private static bool IsLaneCCode(string code) => code.Length == 4 && code.StartsWith("g3", StringComparison.Ordinal) &&
        int.TryParse(code.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= 99;

    private static Entity ReadTestChurch(IOrganizationService service, string code, CancellationToken ct)
    {
        var query = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode")
        };
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, code);
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, "GoodShepherd2");
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows.MoreRecords || rows.Entities.Count != 1) throw new InvalidDataException("The test church code did not resolve to one Account.");
        return rows.Entities[0];
    }

    private static void RequireServerIdentity(IOrganizationService service, OrganizationDefinition target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse
            { Detail: { UniqueName: "goodshepherd20", OrganizationId: var id } } || id != Goodshepherd20Id || target.Name != "goodshepherd20")
            throw new InvalidDataException("The G3 seed server identity is not the approved test organization.");
        ct.ThrowIfCancellationRequested();
    }

    private static void RequirePublishedSeedTables(IOrganizationService service, CancellationToken ct)
    {
        foreach (var expected in RequiredKeys)
        {
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new RetrieveEntityRequest
                { LogicalName = expected.Entity, EntityFilters = EntityFilters.Entity | EntityFilters.Attributes, RetrieveAsIfPublished = false })
                is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.MetadataId == Guid.Empty ||
                metadata.LogicalName != expected.Entity || metadata.OwnershipType != OwnershipTypes.UserOwned ||
                metadata.IsAuditEnabled?.Value != true || metadata.IsOptimisticConcurrencyEnabled != true)
                throw new InvalidDataException("A G3 seed table is missing its published owner, audit, or concurrency contract.");
            RequirePublishedSeedAttributes(metadata, expected.Entity);
            var key = metadata.Keys?.SingleOrDefault(item => item.LogicalName == expected.Key);
            if (key?.EntityKeyIndexStatus != EntityKeyIndexStatus.Active || key.KeyAttributes is null ||
                !key.KeyAttributes.ToHashSet(StringComparer.Ordinal).SetEquals(expected.Attributes) ||
                key.KeyAttributes.Length != expected.Attributes.Length)
                throw new InvalidDataException("A G3 seed alternate key is not Active with the exact declared attributes.");
        }
    }

    /// <summary>欄位不完整或形狀漂移時，在任何既有列盤點與交易之前拒絕種子操作。
    /// 稽核、選項值及 RequiredLevel 也屬已發布契約，不能依 SDK Create 失敗來試探。
    /// </summary>
    private static void RequirePublishedSeedAttributes(EntityMetadata metadata, string entityName)
    {
        foreach (var expected in RequiredAttributes.Where(item => item.Entity == entityName))
        {
            var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == expected.LogicalName).Take(2).ToArray() ?? [];
            if (matches.Length != 1 || !MatchesPublishedAttribute(matches[0], expected))
                throw new InvalidDataException("A G3 seed field differs from its published type, length, required, lookup, choice, date, or audit contract.");
        }
    }

    /// <summary>只比較本命令會寫入的明列欄位；不接受多型Lookup、Choice值缺漏或稽核停用。
    /// 所有 metadata 都來自本次 RetrieveAsIfPublished=false 回應，不快取跨命令結果。
    /// </summary>
    private static bool MatchesPublishedAttribute(AttributeMetadata attribute, SeedAttributeContract expected)
    {
        if (attribute.AttributeType != expected.Type || attribute.RequiredLevel?.Value != expected.RequiredLevel ||
            attribute.IsAuditEnabled?.Value != true || ReadMaxLength(attribute) != expected.MaxLength)
            return false;

        if (attribute is LookupAttributeMetadata lookup && !SameSet(lookup.Targets, expected.Targets))
            return false;
        if (expected.Targets.Length != 0 && attribute is not LookupAttributeMetadata)
            return false;

        if (attribute is PicklistAttributeMetadata choice)
        {
            var values = choice.OptionSet?.Options?.Where(option => option.Value.HasValue).Select(option => option.Value!.Value).ToArray() ?? [];
            if (!SameSet(values, expected.ChoiceValues)) return false;
        }
        else if (expected.ChoiceValues.Length != 0)
        {
            return false;
        }

        if (expected.DateTimeBehavior is not null &&
            (attribute is not DateTimeAttributeMetadata date || date.DateTimeBehavior?.Value != expected.DateTimeBehavior))
            return false;
        return true;
    }

    /// <summary>依子類型讀取文字長度；其他型別回傳 null，避免錯型欄位沿用相同上限蒙混通過。</summary>
    private static int? ReadMaxLength(AttributeMetadata attribute) => attribute switch
    {
        StringAttributeMetadata text => text.MaxLength,
        MemoAttributeMetadata memo => memo.MaxLength,
        _ => null
    };

    /// <summary>Lookup target 與 Choice 值以集合比對但仍檢查筆數，拒絕重複或額外契約元素。</summary>
    private static bool SameSet<T>(IReadOnlyCollection<T>? actual, IReadOnlyCollection<T> expected) where T : notnull =>
        actual is not null && actual.Count == expected.Count && actual.ToHashSet().SetEquals(expected);

    /// <summary>單一操作使用的固定欄位metadata契約；不含可由呼叫者擴張的欄位名稱或目標。</summary>
    private sealed record SeedAttributeContract(string Entity, string LogicalName, AttributeTypeCode Type, int? MaxLength,
        string[] Targets, int[] ChoiceValues, AttributeRequiredLevel RequiredLevel, string? DateTimeBehavior);

    private static List<Entity> ReadTenantRows(IOrganizationService service, IReadOnlyList<Entity> expectedRows,
        Guid tenantId, CancellationToken ct)
    {
        var result = new List<Entity>();
        foreach (var entityName in expectedRows.Select(row => row.LogicalName).Distinct(StringComparer.Ordinal))
        {
            var columns = expectedRows.Where(row => row.LogicalName == entityName).SelectMany(row => row.Attributes.Keys)
                .Append(entityName + "id").Append("new_tenantid").Append("statecode").Distinct(StringComparer.Ordinal).ToArray();
            var query = new QueryExpression(entityName)
            {
                ColumnSet = new ColumnSet(columns),
                PageInfo = new PagingInfo { Count = 200, PageNumber = 1 }
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
            var seen = new HashSet<Guid>();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = service.RetrieveMultiple(query);
                ct.ThrowIfCancellationRequested();
                if (result.Count + page.Entities.Count > MaximumExistingRowsPerBatch || page.Entities.Any(row => row.Id == Guid.Empty || !seen.Add(row.Id)))
                    throw new InvalidDataException("The G3 seed readback exceeded its bounded unique-row budget.");
                result.AddRange(page.Entities);
                if (!page.MoreRecords) break;
                if (string.IsNullOrEmpty(page.PagingCookie)) throw new InvalidDataException("The G3 seed page continuation is invalid.");
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
        return result;
    }
}
