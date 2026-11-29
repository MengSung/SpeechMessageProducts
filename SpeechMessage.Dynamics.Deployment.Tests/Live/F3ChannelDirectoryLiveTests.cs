/*
檔案整體說明
目的與定位：提供 F3 唯讀 Live3P 檢查，使用網站同款 DataverseChannelDirectorySource 與實際 IFD 傳輸讀取兩個已核定測試組織。
主要功能與流程：先比對資源鎖、部署白名單、伺服器組織及版本，再用產品限定的來源重驗 WhoAmI 並讀公開中繼資料。將結果與交接設定的公開 Channel 鍵比對，僅輸出產品及營運／登錄筆數。
使用邊界與維護：只用 goodshepherd20 和 construction，ReadAsync 固定 false，不讀 Channel 密文、不建立 LINE client、不執行資料寫入。每案借用獨占連線與靜態快照設定；執行期限兩分鐘，同步 SDK 上限三十秒。取消等 IFD 請求排空，先退目錄租約再處置連線、設定、診斷，不把故障連線歸入資源池。
失敗與驗證：共用檔案診斷保留原始例外，測試輸出固定階段及型別。離線驗精確集合、狀態、重複與秘密排除；實機只證明 IFD 與產品中繼資料，不證明完整網站就緒、Webhooks 或配發。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using PowerPlatform.Dataverse.Client;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>兩個精確組織的唯讀案例。執行者須先排除同資源的其他操作並持有 F3 專用測試鎖。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F3DirectoryMetadata")]
public sealed class F3ChannelDirectoryLiveTests(ITestOutputHelper output)
{
    /// <summary>以已註冊的公開 Channel 身分核對新版目錄在實際 IFD 上的完整中繼資料讀回。</summary>
    [Theory]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    public async Task ReadOnly_VerifiesProductChannelMetadataThroughIfd(string organization, int count) =>
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadRuntimeDirectoryMetadataAsync(organization, count));
}

/// <summary>透過既有 F3 檢查確認唯一的組織、產品與測試鎖界線，再借用產品目錄來源。</summary>
internal static partial class F3ChannelPoolLiveSupport
{
    /// <summary>透過新目錄用既有 IFD 獨占租約讀公開中繼資料，兩側伺服器組織確認一致才會投影結果。</summary>
    internal static async Task<string> ReadRuntimeDirectoryMetadataAsync(string organization, int count)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(root, "artifacts", "f3-live", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        var phase = "directory-preflight";
        try
        {
            var product = Product(organization, count);
            CheckLock(Path.Combine(root, "locks", D365LockName));
            var catalog = OrganizationCatalog.Load(Repository());
            var target = catalog.GetTest(organization);
            RequireTarget(target, organization);

            using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            var aliases = ChannelAliases(organization);
            var keys = aliases.Select(alias => handoff["ThreeProducts:Line:" + alias + ":ChannelId"] ?? "").ToArray();
            ValidateChannelKeys(keys, aliases.Length);
            if (product == "GoodShepherd2" && keys[2] != "1548216924") throw Invalid("approved-channel");

            var connector = new UserSecretsOrganizationConnector(deployment, static (url, user, password) =>
                new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var connection = connector.Connect(organization);
            ProductionGuard.VerifyServer(connection.Service, target, deadline.Token);
            var organizationId = RequireServer(connection.Service, organization);

            phase = "directory-open";
            var source = new DataverseChannelDirectorySource(product, organizationId,
                _ => new RuntimeDirectoryBorrow(connection), new CommonChannelDiagnostics(diagnostics));
            await using var sourceLease = await source.OpenAsync(deadline.Token).ConfigureAwait(false);
            phase = "directory-read";
            var rows = await sourceLease.ReadAsync(includeCredentials: false, deadline.Token).ConfigureAwait(false);
            phase = "directory-expectations";
            return SummarizeDirectoryMetadata(product, keys, rows);
        }
        catch (Exception failure)
        {
            throw SafeFailure(phase, failure, (exception, operation) =>
            {
                _ = diagnostics.Report(exception, operation, notify: false);
            });
        }
    }

    /// <summary>核對固定產品的精確集合與狀態。離線與實機皆使用此契約，只回傳可公開的產品及筆數。</summary>
    internal static string SummarizeDirectoryMetadata(string product, IReadOnlyList<string> keys, IReadOnlyList<ChannelDirectoryRecord> rows)
    {
        var expected = product switch
        {
            "GoodShepherd2" => 3,
            "GoodButler" => 1,
            _ => throw Invalid("directory-metadata")
        };
        if (rows.Count != expected || keys.Count != expected || keys.Distinct(StringComparer.Ordinal).Count() != expected ||
            rows.Select(row => row.Id).Distinct().Count() != expected ||
            rows.Any(row => row.Id == Guid.Empty || row.Product != product ||
                row.TokenEncrypted is not null || row.SecretEncrypted is not null))
            throw Invalid("directory-metadata");

        for (var index = 0; index < keys.Count; index++)
        {
            var status = index == 2 ? DirectoryChannelStatus.Registered : DirectoryChannelStatus.Operating;
            if (rows.Count(row => row.ChannelKey == keys[index] && row.Status == status) != 1)
                throw Invalid("directory-metadata");
        }

        return product == "GoodShepherd2" ? "GoodShepherd2 operating=2 registered=1" : "GoodButler operating=1 registered=0";
    }

    /// <summary>目錄借用此命令的獨占服務。SDK 只有外層連線擁有者可以關閉，來源歸還時先解除自己的引用。</summary>
    private sealed class RuntimeDirectoryBorrow(OrganizationLease owner) : IClientLease
    {
        private OrganizationLease? connection = owner;

        /// <summary>取得本案唯一 SDK，來源歸還後禁止再使用借用物件。</summary>
        public IOrganizationService Service =>
            (connection ?? throw new ObjectDisposedException(nameof(RuntimeDirectoryBorrow))).Service;

        /// <summary>本案沒有可重新借用的資源池，外層無論成功或失敗都關閉獨占連線。</summary>
        public void MarkFaulted() { }

        /// <summary>解除借用引用。實際傳輸由外層在來源排空之後依序關閉。</summary>
        public void Dispose() => connection = null;
    }
}
