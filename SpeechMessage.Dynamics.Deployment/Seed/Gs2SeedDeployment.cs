/*
 * 檔案整體說明
 *
 * 目的與定位：提供 G3-0 測試教會種子的唯讀盤點與 goodshepherd20 實機執行入口，只接受線 C 固定測試教會代碼。
 * 主要流程：嚴格解析命令、持有 G3-0 D365 環境鎖與組織鎖、確認伺服器及測試 Account、驗四把 Active key；
 * 盤點命令只查詢及輸出逐鍵回執，寫入命令則依同教會已發布列執行只 Create 的單一交易，先保存交易回覆的正式識別，之後重新查詢並以主鍵及欄值逐筆驗證 95 個穩定替代鍵。
 * 使用邊界與維護：SDK lease、寫鎖、取消期限及查詢快照只由本次命令持有；資料查詢依唯一 Account GUID 限定，最多收取 400 列，資源反序釋放。
 * 失敗行為：拒絕非測試組織／教會、欄鍵或清冊漂移、重複身份、既有種子值修改及 transaction 回應不完整；未知結果不重送，重跑須先依鍵讀回。
 * 驗證：離線 Create plan 測試不連線；LiveGS2 與實際命令成功回執才可證明 D365 種子已寫入及讀回。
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
            var key = metadata.Keys?.SingleOrDefault(item => item.LogicalName == expected.Key);
            if (key?.EntityKeyIndexStatus != EntityKeyIndexStatus.Active || key.KeyAttributes is null ||
                !key.KeyAttributes.ToHashSet(StringComparer.Ordinal).SetEquals(expected.Attributes) ||
                key.KeyAttributes.Length != expected.Attributes.Length)
                throw new InvalidDataException("A G3 seed alternate key is not Active with the exact declared attributes.");
        }
    }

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
