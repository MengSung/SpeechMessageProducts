/*
檔案整體說明
目的與定位：M1 好管家實機唯讀入口，以日後 F12 清理的 Windows 身分核對測試平台 SQL 入場條件。
主要功能與流程：從 F12 相同的組態來源取得好管家專屬連線，命令執行者也能在尚未寫入設定前提供單次候選。先用部署 catalog 及 D365 正式組織 ID 約束 construction，再用 M1 清理預檢驗 Strict TLS 與兩個 SQL 登入 SID。
使用邊界與維護：不載入其他產品的連線做後備。單次候選不能蓋過現有 F12 設定，亦不寫回部署設定、資料庫或 D365；只回固定結果及數值錯誤碼。只允許在相同測試資源沒有其他寫入時選取本入口。通過只證明當次連線與執行身分，清理權限、配額及租戶回復仍須另驗。
擁有權與驗證：本測試擁有不重載的組態、五十五秒入口期限及單一診斷 owner；SDK 同步返回後先關連線，SQL 由預檢在有界期限內完成並反序釋放。設定或傳輸中斷交共用診斷，不輸出查詢資料、憑據或 Windows SID。離線契約由 M1GoodButlerSqlPreflightTests 驗證。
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

/// <summary>經已核定的組織綁定，讀回清理程序使用的 SQL 登入與資料庫。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1GoodButlerSqlPreflight")]
public sealed class M1GoodButlerSqlLiveTests(ITestOutputHelper output)
{
    private const string Organization = "construction";
    private const string Scheduling = "TestTenants:Products:GoodButler:SchedulingConnectionString";

    /// <summary>
    /// 固定的 construction 身分與 F12 的產品設定都在 SQL 前驗證；候選只在 F12 尚缺該設定時使用。
    /// SQL 錯誤列印固定欄位與數字，原例外只交共用診斷。
    /// </summary>
    [Fact]
    public async Task ReadOnly_ConfirmsCleanupExecutionIdentity()
    {
        var logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "m1-goodbutler-sql-preflight", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logRoot, outputOptions: new(true, false));
        try
        {
            using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            var configured = deployment[Scheduling] ?? handoff[Scheduling];
            var candidate = Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_GOODBUTLER_SQL_PREFLIGHT");
            if (configured is null && string.IsNullOrWhiteSpace(candidate))
                throw new InvalidDataException("M1 GoodButler has no F12 SQL configuration or single-run candidate.");

            var repository = DeploymentCli.FindRepositoryRoot();
            var catalog = OrganizationCatalog.Load(repository);
            var target = catalog.GetTest(Organization);
            if (target.Name != Organization || target.Kind != "test" ||
                target.Host != "https://construction.speechmessage.com.tw")
                throw new InvalidDataException("M1 GoodButler test organization was refused.");

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            var connector = new UserSecretsOrganizationConnector(deployment, static (url, user, password) =>
                new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(15) }, catalog);
            Guid organization;
            using (var lease = connector.Connect(Organization))
            {
                var service = new ReadOnlyOrganizationService(lease.Service);
                var current = service.Execute(new RetrieveCurrentOrganizationRequest());
                deadline.Token.ThrowIfCancellationRequested();
                if (current is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
                    detail.UniqueName != Organization || detail.OrganizationId == Guid.Empty ||
                    service.Execute(new WhoAmIRequest()) is not WhoAmIResponse who ||
                    who.OrganizationId != detail.OrganizationId || who.UserId == Guid.Empty)
                    throw new InvalidDataException("M1 GoodButler test organization could not be verified.");
                organization = detail.OrganizationId;
            }

            using var settings = (ConfigurationRoot)new ConfigurationBuilder()
                .AddInMemoryCollection([new(Scheduling, configured ?? candidate)]).Build();
            output.WriteLine(configured is null ? "M1 GoodButler SQL source=single-run candidate." :
                "M1 GoodButler SQL source=F12 configuration.");
            await M1GoodButlerSqlPreflight.VerifyAsync(settings, organization, probe: null, deadline.Token);
            output.WriteLine("M1 GoodButler SQL Strict connection and cleanup identity/database proof=7.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1GoodButlerSqlPreflight", notify: false);
            var reason = failure is SqlException sql
                ? string.Create(CultureInfo.InvariantCulture, $"SQL {sql.Number}, state {sql.State}, class {sql.Class}")
                : failure.GetType().Name;
            throw new InvalidOperationException("M1 GoodButler SQL preflight failed (" + reason + ").");
        }
    }
}
