/*
檔案整體說明
目的與定位：在 F5 推播實機首寫前，唯讀檢查好牧人測試組織回傳的發送紀錄實體 concurrency 與替代鍵中繼資料。
主要功能與流程：純函式將 SDK EntityMetadata 投影成固定數量的布林旗標；獨立 Live3P 診斷先核對測試目錄與 WhoAmI，再用 RetrieveEntityRequest 讀取 new_sendrecord 的 Entity 範圍。結果只顯示實體名稱相符、concurrency 啟用、Keys 集合存在、核定鍵存在且 Active、核定欄位存在；不輸出 URL、組織 ID、記錄 ID、金鑰值、遠端原文或例外訊息。
使用邊界與隔離：只連固定 goodshepherd20 測試組織。此診斷為唯讀；若 D365／舊資源鎖已存在就拒絕執行，且不建立替代鎖，不與其他寫入者競爭。WhoAmI 和 ProductionGuard 在讀取前核對伺服器實際身分。
資源生命週期：每次測試獨占 User Secrets 根、SDK 租約、取消期限與本機 file-only 診斷；所有同步 SDK 呼叫前後檢查取消，遠端讀取完成後才釋放連線、設定與診斷 owner。沒有共用快取、背景工作或跨回合 mutable 狀態。
失敗與驗證：離線測試以合成 EntityMetadata 驗證有效、缺少與不符的中繼資料只投影正確布林值；實機測試另核對 90 秒期限內的唯讀回應。這些結果只診斷 Metadata API 回應形狀，不代表 F5 發送或清理通過。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>F5 首寫前中繼資料診斷；僅輸出固定旗標，不提供推播或資料寫入入口。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F5")]
public sealed class F5SendRecordMetadataProjectionTests
{
    /// <summary>完整有效的合成中繼資料只在實體、樂觀並行、唯一鍵狀態與鍵欄位全符時放行。</summary>
    [Fact]
    public void Project_CompleteSendRecordMetadata_ReportsAllRequirements()
    {
        var metadata = Metadata(true,
        [
            Key("new_ak_sendrecord", ["new_batchkey"], EntityKeyIndexStatus.Active)
        ]);

        var result = F5SendRecordMetadataDiagnostic.Project(metadata);

        Assert.Equal(new F5SendRecordMetadataObservation(true, true, true, 1, true, true, true), result);
    }

    /// <summary>EntityFilters.Entity 若未回 concurrency 或 Keys，投影須如實指出缺項，不可補成成功。</summary>
    [Fact]
    public void Project_MissingConcurrencyAndKeys_ReportsMissingRequirements()
    {
        var metadata = Metadata(false, null);

        var result = F5SendRecordMetadataDiagnostic.Project(metadata);

        Assert.False(result.ConcurrencyEnabled);
        Assert.False(result.KeysPresent);
        Assert.False(result.ExpectedKeyPresent);
        Assert.False(result.ExpectedKeyActive);
        Assert.False(result.BatchKeyIncluded);
    }

    /// <summary>同名欄位但錯狀態、錯欄位或錯實體，不可誤認為核定替代鍵。</summary>
    [Fact]
    public void Project_WrongEntityKeyOrAttribute_ReportsMismatch()
    {
        var metadata = Metadata(true,
        [
            Key("new_ak_other", ["new_batchkey"], EntityKeyIndexStatus.Active),
            Key("new_ak_sendrecord", ["new_tenant"], EntityKeyIndexStatus.Pending)
        ], "new_other");

        var result = F5SendRecordMetadataDiagnostic.Project(metadata);

        Assert.False(result.EntityMatches);
        Assert.Equal(2, result.KeyCount);
        Assert.True(result.ExpectedKeyPresent);
        Assert.False(result.ExpectedKeyActive);
        Assert.False(result.BatchKeyIncluded);
    }

    /// <summary>不可信的大型 Keys 回應 fail closed，避免無界診斷掃描與誤導結論。</summary>
    [Fact]
    public void Project_ExcessiveKeyCount_Rejects()
    {
        var metadata = Metadata(true, Enumerable.Range(0, 65)
            .Select(index => Key("new_ak_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["new_batchkey"], EntityKeyIndexStatus.Active)).ToArray());

        Assert.Throws<InvalidDataException>(() => F5SendRecordMetadataDiagnostic.Project(metadata));
    }

    /// <summary>合成 SDK metadata 的 setter 透過型別屬性設定，避免依賴特定 SDK 版本的欄位建構子。</summary>
    private static EntityMetadata Metadata(bool concurrency, EntityKeyMetadata[]? keys, string logicalName = "new_sendrecord")
    {
        var metadata = new EntityMetadata { LogicalName = logicalName };
        Set(metadata, "IsOptimisticConcurrencyEnabled", concurrency);
        Set(metadata, "Keys", keys);
        return metadata;
    }

    /// <summary>建立一把無遠端連線的合成鍵，屬性與狀態均由測試案例固定。</summary>
    private static EntityKeyMetadata Key(string name, string[] attributes, EntityKeyIndexStatus status)
    {
        var key = new EntityKeyMetadata { LogicalName = name, KeyAttributes = attributes };
        Set(key, "EntityKeyIndexStatus", status);
        return key;
    }

    /// <summary>設定 SDK 合成 DTO 屬性；若套件型別契約改變，測試直接失敗而不略過。</summary>
    private static void Set<T>(object target, string propertyName, T value)
    {
        var property = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException("Synthetic metadata property was not found.");
        property.SetValue(target, value);
    }
}

/// <summary>執行 F5 發送紀錄中繼資料投影的唯讀實機診斷。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F5SendRecordMetadata")]
public sealed class F5SendRecordMetadataLiveTests(ITestOutputHelper output)
{
    /// <summary>只讀 goodshepherd20 的單一實體中繼資料，輸出核定欄位的布林狀態。</summary>
    [Fact]
    public async Task ReadOnly_ReportsSendRecordConcurrencyAndAlternateKeyShape()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(
            Path.Combine(root, "artifacts", "f5-metadata-readonly", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try
        {
            var result = await F5SendRecordMetadataDiagnostic.ReadOnlyAsync();
            output.WriteLine(FormattableString.Invariant(
                $"F5 metadata read-only Entity: concurrency={result.EntityOnly.ConcurrencyEnabled}; keys-present={result.EntityOnly.KeysPresent}; key-count={result.EntityOnly.KeyCount}; expected-key={result.EntityOnly.ExpectedKeyPresent}; expected-key-active={result.EntityOnly.ExpectedKeyActive}; batch-key={result.EntityOnly.BatchKeyIncluded}."));
            output.WriteLine(FormattableString.Invariant(
                $"F5 metadata read-only EntityAndAttributes: concurrency={result.EntityAndAttributes.ConcurrencyEnabled}; keys-present={result.EntityAndAttributes.KeysPresent}; key-count={result.EntityAndAttributes.KeyCount}; expected-key={result.EntityAndAttributes.ExpectedKeyPresent}; expected-key-active={result.EntityAndAttributes.ExpectedKeyActive}; batch-key={result.EntityAndAttributes.BatchKeyIncluded}."));
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F5SendRecordMetadata", notify: false);
            throw new InvalidOperationException("F5 metadata read-only diagnostic failed (" + failure.GetType().Name + ").");
        }
    }
}

/// <summary>唯讀且有界的 F5 metadata 擷取與固定欄位投影。</summary>
internal static class F5SendRecordMetadataDiagnostic
{
    private const string Organization = "goodshepherd20";
    private const string EntityName = "new_sendrecord";
    private const string KeyName = "new_ak_sendrecord";
    private const string KeyAttribute = "new_batchkey";

    /// <summary>只傳回可比較的旗標與有界計數，不保留 SDK metadata 或遠端識別值。</summary>
    internal static F5SendRecordMetadataObservation Project(EntityMetadata? metadata)
    {
        if (metadata is null) return default;
        var keys = metadata.Keys;
        if (keys is { Length: > 64 })
            throw new InvalidDataException("F5 send record metadata key count exceeded its diagnostic bound.");

        bool present = false;
        bool active = false;
        bool attribute = false;
        if (keys is not null)
        {
            foreach (var key in keys)
            {
                if (key?.LogicalName != KeyName) continue;
                present = true;
                active |= key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active;
                attribute |= key.KeyAttributes?.Contains(KeyAttribute, StringComparer.Ordinal) == true;
            }
        }

        return new(
            metadata.LogicalName == EntityName,
            metadata.IsOptimisticConcurrencyEnabled == true,
            keys is not null,
            keys?.Length ?? 0,
            present,
            active,
            attribute);
    }

    /// <summary>核對無待執行的 D365 寫入鎖後讀取固定 Entity metadata；重複檢查邊界並驗 WhoAmI。</summary>
    internal static Task<F5SendRecordMetadataReadObservation> ReadOnlyAsync()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var lockDirectory = Path.Combine(root, "locks");
        var legacy = Path.Combine(lockDirectory, "test-env.lock");
        var d365 = Path.Combine(lockDirectory, "test-env-d365.lock");
        SchemaDeploymentCli.EnsureNoLinks(legacy);
        SchemaDeploymentCli.EnsureNoLinks(d365);
        if (File.Exists(legacy) || File.Exists(d365))
            throw new InvalidOperationException("F5 metadata diagnostic refused while a D365 write lock exists.");

        var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
        var target = catalog.GetTest(Organization);
        if (target.Name != Organization || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host))
            throw new InvalidDataException("F5 metadata diagnostic target is not the fixed test organization.");

        using var configuration = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        var connector = new UserSecretsOrganizationConnector(configuration, static (uri, user, password) =>
            new OnPremiseClient(uri, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var lease = connector.Connect(Organization);
        var service = new ReadOnlyOrganizationService(lease.Service);
        ProductionGuard.VerifyServer(service, target, deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
        var who = service.Execute(new WhoAmIRequest()) as WhoAmIResponse
            ?? throw new InvalidDataException("F5 metadata diagnostic WhoAmI response was invalid.");
        var current = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse
            ?? throw new InvalidDataException("F5 metadata diagnostic current-organization response was invalid.");
        if (current.Detail?.UniqueName != Organization || current.Detail.OrganizationId == Guid.Empty ||
            who.OrganizationId != current.Detail.OrganizationId || who.UserId == Guid.Empty)
            throw new InvalidDataException("F5 metadata diagnostic organization identity was mismatched.");
        deadline.Token.ThrowIfCancellationRequested();
        var entityOnly = ReadEntity(service, EntityFilters.Entity, deadline.Token);
        var entityAndAttributes = ReadEntity(service, EntityFilters.Entity | EntityFilters.Attributes, deadline.Token);
        return Task.FromResult(new F5SendRecordMetadataReadObservation(entityOnly, entityAndAttributes));
    }

    /// <summary>執行一個核定實體與欄位範圍的 metadata 讀取，不列印 SDK 回應。</summary>
    private static F5SendRecordMetadataObservation ReadEntity(
        ReadOnlyOrganizationService service, EntityFilters filters, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName,
            EntityFilters = filters,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        token.ThrowIfCancellationRequested();
        return Project(response?.EntityMetadata);
    }
}

/// <summary>同一測試組織的兩種窄 metadata 投影，用來定位 Entity 欄位選擇差異。</summary>
internal readonly record struct F5SendRecordMetadataReadObservation(
    F5SendRecordMetadataObservation EntityOnly,
    F5SendRecordMetadataObservation EntityAndAttributes);

/// <summary>不含 SDK 物件的固定 metadata 投影。</summary>
internal readonly record struct F5SendRecordMetadataObservation(
    bool EntityMatches,
    bool ConcurrencyEnabled,
    bool KeysPresent,
    int KeyCount,
    bool ExpectedKeyPresent,
    bool ExpectedKeyActive,
    bool BatchKeyIncluded);
