/*
檔案整體說明
目的與定位：M1 的雙產品 SQL 實機唯讀前置；與四租戶寫入分開選取，不啟動建立、清理或 LINE 操作。
主要功能與流程：先驗線 A／M1 的三把外部資源鎖與兩份專屬 F12 設定。依固定 catalog 核對好牧人及好管家測試目標，再以同一租約讀取組織正式名稱及 WhoAmI。依序把兩個相異的組織鍵交給 SQL 前置，兩份來源各須符合原 F12 Strict 憑證釘選及核准網路身分。
使用邊界與維護：只接受固定測試組織與獨立產品設定，沒有跨產品或全域資料庫後備；不讀 SQL 密碼、LINE token，不輸出身分值、連線字串或原例外本文。任何前置拒絕不執行後續輸入。
資源與驗證：單個外部窗口借用三鎖至排空，組態、診斷、每組 SDK 租約及 SQL 讀取均由套件依序釋放；一個總期限且單 SDK 操作有十五秒逾時。合成測試只驗設定轉接，實機成功標記必須由兩組獨立查驗通過後才能發布。
*/
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>選擇本案例只做組織身分讀回與雙產品 Strict SQL 驗證，不進入 M1 寫入或使用其他包的驗收結果。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1SqlIdentity")]
public sealed class M1SqlIdentityPreflightLiveTests(ITestOutputHelper output)
{
    private const string ShepherdSql = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const string ButlerSql = "TestTenants:Products:GoodButler:SchedulingConnectionString";

    /// <summary>持 M1 三鎖後依序驗證兩個測試組織與各自的 SQL 連線；失敗只投影原例外分類及 SQL 數字錯誤碼。</summary>
    [Fact]
    public async Task ReadOnly_ConfirmsBothCleanupConnections()
    {
        var diagnosticPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "m1-sql-identity", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(diagnosticPath, outputOptions: new(true, false));
        try
        {
            using var window = F5PushLiveLockLease.AcquireM1();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
            var ct = deadline.Token;
            using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            using var settings = CaptureConfiguration(deployment, handoff, ct);
            var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
            var shepherd = catalog.GetTest("goodshepherd20");
            var butler = catalog.GetTest("construction");
            if (shepherd is not { Kind: "test", Name: "goodshepherd20", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
                butler is not { Kind: "test", Name: "construction", Host: "https://construction.speechmessage.com.tw" })
                throw Rejected();

            var connector = new UserSecretsOrganizationConnector(deployment, static (url, user, password) =>
                new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(15) }, catalog);
            var shepherdId = ReadOrganizationId(connector, shepherd, ct);
            var butlerId = ReadOrganizationId(connector, butler, ct);
            await M1GoodButlerSqlPreflight.VerifyPairAsync(settings, shepherdId, butlerId, probe: null, ct);
            output.WriteLine("M1 SQL read-only: GoodShepherd2 and GoodButler independently verified; no D365, SQL or LINE writes.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1.SqlIdentity", notify: false);
            var reason = failure is SqlException error
                ? string.Create(CultureInfo.InvariantCulture, $"SQL {error.Number}, state {error.State}, class {error.Class}")
                : failure.GetType().Name;
            throw new InvalidOperationException("M1 paired SQL identity preflight failed (" + reason + ").");
        }
    }

    /// <summary>
    /// 同一產品只可取同名部署鍵或交接鍵；先完整核對兩份才交回局部快照。
    /// 成功後由呼叫者擁有並確定性處置，不提供任意設定、路徑或值回顯。
    /// </summary>
    internal static ConfigurationRoot CaptureConfiguration(IConfiguration deployment, IConfiguration handoff, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var shepherd = deployment[ShepherdSql] ?? handoff[ShepherdSql];
        var butler = deployment[ButlerSql] ?? handoff[ButlerSql];
        if (string.IsNullOrWhiteSpace(shepherd) || string.IsNullOrWhiteSpace(butler))
            throw Rejected();

        return (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            [new(ShepherdSql, shepherd), new(ButlerSql, butler)]).Build();
    }

    /// <summary>對同一 SDK 租約比對正式名稱及 WhoAmI 的正式鍵；不返回連線或任何使用者識別。</summary>
    private static Guid ReadOrganizationId(UserSecretsOrganizationConnector connector, OrganizationDefinition target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = connector.Connect(target.Name);
        var service = new ReadOnlyOrganizationService(lease.Service);
        var current = service.Execute(new RetrieveCurrentOrganizationRequest());
        ct.ThrowIfCancellationRequested();
        if (current is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
            detail.UniqueName != target.Name || detail.OrganizationId == Guid.Empty)
            throw Rejected();

        var who = service.Execute(new WhoAmIRequest());
        ct.ThrowIfCancellationRequested();
        if (who is not WhoAmIResponse identity || identity.OrganizationId != detail.OrganizationId || identity.UserId == Guid.Empty)
            throw Rejected();

        return detail.OrganizationId;
    }

    /// <summary>固定拒絕文字，不回顯秘密、使用者、路徑或不是本輪的環境狀態。</summary>
    private static InvalidDataException Rejected() => new("M1 paired SQL identity preflight scope or configuration was refused.");
}
