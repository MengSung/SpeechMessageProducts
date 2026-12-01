/*
 * 檔案整體說明
 *
 * 目的與定位：診斷 F9 實機首寫前，審核服務對已發布的 new_approval 能力檢查為何拒絕。
 * 主要功能與流程：先核對固定測試組織及 WhoAmI，再以 Entity 與 Entity|Attributes 各讀一次同一表。
 * 證據只投影所有權、樂觀並行及唯一鍵的欄位、正式 metadata ID 與狀態；寫到 repo 外，不讀業務資料列。
 * 使用邊界與維護：唯讀服務包裝既有 SDK 租約；本案例負責設定、租約、期限及收據串流，
 * 呼叫返回才釋放，不共用快取或保存認證。若 D365 正在寫入則拒絕診斷。
 * 失敗與驗證：離線測試注入缺少 Keys、完整鍵及異常數量；實機由具名 WP 篩選，
 * 兩者都只驗證診斷投影，不表示審核、推播或清理已通過。
 */
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>分開執行合成投影與指定測試組織的唯讀取證；不提供任何寫入組織的入口。</summary>
public sealed class F9ApprovalMetadataEvidenceTests
{
    private const string Organization = "goodshepherd20";
    private const string EntityName = "new_approval";
    private const string KeyName = "new_ak_approval_event";

    /// <summary>投影必須保留 Keys 未回傳、空集合及已回傳欄位的差別，超界則拒絕。</summary>
    [Fact]
    [Trait("Category", "Offline")]
    [Trait("WP", "F9")]
    public void Projection_PreservesMissingKeysAndBoundedStableIdentity()
    {
        var metadata = new EntityMetadata { LogicalName = EntityName };
        var key = new EntityKeyMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = KeyName,
            KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"]
        };
        var keys = typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!;
        keys.SetValue(metadata, null);
        Assert.Null(Project(metadata).Keys);
        keys.SetValue(metadata, Array.Empty<EntityKeyMetadata>());
        Assert.Empty(Project(metadata).Keys!);
        keys.SetValue(metadata, new[] { key });
        var projected = Assert.Single(Project(metadata).Keys!);
        Assert.Equal(key.MetadataId, projected.MetadataId);
        Assert.Equal(key.KeyAttributes, projected.Attributes);
        keys.SetValue(metadata, Enumerable.Repeat(key, 33).ToArray());
        Assert.Throws<InvalidDataException>(() => Project(metadata));
    }

    /// <summary>在核定測試組織各讀一次兩種 metadata 範圍，收據只留核定欄位，不發送或寫入遠端。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F9ApprovalMetadata")]
    public async Task ReadOnly_CollectsApprovalCapabilityUnderBothFilters()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(
            Path.Combine(root, "artifacts", "f9-metadata-readonly", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try
        {
            var locks = Path.Combine(root, "locks");
            AssertNoD365Writer(locks);
            var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
            var target = catalog.GetTest(Organization);
            if (target.Name != Organization || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host))
                throw new InvalidOperationException("F9 metadata target mismatch.");

            using var configuration = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            var connector = new UserSecretsOrganizationConnector(configuration, static (uri, user, password) =>
                new OnPremiseClient(uri, user, password) { Timeout = TimeSpan.FromSeconds(25) }, catalog);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
            using var lease = connector.Connect(Organization);
            var service = new ReadOnlyOrganizationService(lease.Service);
            ProductionGuard.VerifyServer(service, target, deadline.Token);
            var who = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
            var current = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
            if (current?.Detail is not { UniqueName: Organization } detail || detail.OrganizationId == Guid.Empty
                || who?.OrganizationId != detail.OrganizationId || who.UserId == Guid.Empty)
                throw new InvalidOperationException("F9 metadata organization identity mismatch.");

            var entity = Read(service, EntityFilters.Entity, deadline.Token);
            var attributes = Read(service, EntityFilters.Entity | EntityFilters.Attributes, deadline.Token);
            AssertNoD365Writer(locks);
            var directory = Path.Combine(root, "evidence", "lane-b-f9-approval-metadata");
            SchemaDeploymentCli.EnsureNoLinks(directory);
            Directory.CreateDirectory(directory);
            string timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
            using var receipt = new FileStream(Path.Combine(directory, $"f9-approval-{timestamp}.json"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(receipt, new { Organization, detail.OrganizationId, ObservedAtUtc = DateTimeOffset.UtcNow, Entity = entity, EntityAndAttributes = attributes });
            receipt.Flush(flushToDisk: true);
            Assert.Equal(EntityName, entity.LogicalName);
            Assert.Equal(EntityName, attributes.LogicalName);
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F9ApprovalMetadata", notify: false);
            throw new InvalidOperationException($"F9 metadata read-only diagnostic failed ({failure.GetType().Name}).");
        }
    }

    /// <summary>不接手現有寫入窗口；呼叫前後都檢查本機明確鎖及連結。</summary>
    private static void AssertNoD365Writer(string directory)
    {
        foreach (string name in new[] { "test-env.lock", "test-env-d365.lock" })
        {
            var path = Path.Combine(directory, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path)) throw new InvalidOperationException("F9 metadata requires a quiet D365 window.");
        }
    }

    /// <summary>借用已核對組織的唯讀服務，取消前後皆不接受遲到結果。</summary>
    private static Observation Read(ReadOnlyOrganizationService service, EntityFilters filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName, EntityFilters = filter, RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        return Project(response?.EntityMetadata ?? throw new InvalidDataException("F9 metadata response missing."));
    }

    /// <summary>保留診斷需要的實際欄位及正式 metadata ID，不留 SDK 回應、關聯資料或認證。</summary>
    private static Observation Project(EntityMetadata metadata)
    {
        if (metadata.Keys is { Length: > 32 })
            throw new InvalidDataException("F9 metadata key count exceeded its bound.");
        return new(metadata.LogicalName, metadata.MetadataId, metadata.OwnershipType?.ToString(),
            metadata.IsOptimisticConcurrencyEnabled, metadata.Keys?.Select(key =>
            {
                if (key.KeyAttributes is { Length: > 16 }) throw new InvalidDataException("F9 key field count exceeded its bound.");
                return new KeyObservation(key.LogicalName, key.MetadataId, key.EntityKeyIndexStatus.ToString(), key.KeyAttributes?.ToArray());
            }).ToArray());
    }

    /// <summary>核定實體的資料形狀，Keys 缺失與空集合不得合併。</summary>
    private sealed record Observation(string? LogicalName, Guid? MetadataId, string? Ownership, bool? Concurrency, KeyObservation[]? Keys);

    /// <summary>核定實體的鍵名稱、索引狀態與欄位投影，不包括實際交易或審核資料。</summary>
    private sealed record KeyObservation(string? LogicalName, Guid? MetadataId, string? IndexStatus, string[]? Attributes);
}
