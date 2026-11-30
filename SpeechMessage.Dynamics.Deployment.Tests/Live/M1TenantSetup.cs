/*
檔案整體說明
目的與定位：M1 四個測試租戶建立、確認與清理的協調入口。
主要功能與流程：正式入口先以同一執行者和 F12 設定分別驗兩產品的原始／有效 SQL 登入身分和資料庫。成功後才核對四碼無舊資料、凍結兩組織的基線，確認每個清冊與已配發 Channel 後才進下一筆；四份都確認後保全可供同輪清理比對的清冊摘要。
使用邊界與維護：只接受核定測試組織及 Channels；兩個正式入口驗證呼叫端借入的 M1 三資源租約仍開啟，不接受 F5 的租約。呼叫端先驗環境與兩支產品管道，並在工作完整排空後才釋放租約。手機識別僅借給當次 F12 呼叫，不寫入 M1 收據；故障不盲目重送。清理須從同次機器及手機階段收束後呼叫，呼叫端先清除獨立擁有的推播與審核紀錄，並排空測試操作。
資源與驗證：F12 擁有寫入鎖及命令租約，本檔獨立擁有每次唯讀 SDK 租約。雙產品 SQL 預檢依序擁有兩條互不共用的有界唯讀連線，完成釋放後才開 SDK，呼叫端擁有推播及後續清理。此協調器只持少量純值並等待每個已開始任務排空，清理保全原基線、四份清冊及發送意圖，逐筆命令排空並確認清冊移除，最後才比對兩組織的獨立讀回。離線測試驗缺少專屬 SQL 設定阻斷、清冊順序、重入、部分清理與基線不符。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>四個固定 F12 案的共用工作順序，只在測試邊界內接受委派。</summary>
internal static class M1TenantSetup
{
    /// <summary>
    /// 將 M1 建立步驟接到正式 F12 CLI，沿用其機器級寫入鎖及正式清冊路徑。呼叫端仍須持有
    /// 正在借用中的 M1 三資源租約並完成測試前置、LINE 身分與基線核對，且使用日後執行清理的 Windows 身分與設定。
    /// 在連到 D365、保存基線或建立租戶前，按兩組專屬設定驗證各自的 SQL 登入與資料庫。D365 連線以本輪
    /// 核定目錄與實際組織主鍵再次比對，未知寫入保留 F12 清冊及 M1 基線。
    /// </summary>
    internal static async Task<TestTenantManifest[]> RunF12Async(string evidenceRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler, string shepherdPhone, string butlerPhone, OrganizationCatalog catalog,
        IOrganizationConnector connector, IConfiguration settings, ExceptionDiagnostics diagnostics, F5PushLiveLockLease window,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(window);
        ct.ThrowIfCancellationRequested();
        window.RequireActiveM1();
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);
        var verified = new VerifiedSetupConnector(connector, catalog.GetTest(shepherd.Organization), shepherd.OrganizationId,
            catalog.GetTest(butler.Organization), butler.OrganizationId, ct);
        var artifactRoot = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts");
        await M1GoodButlerSqlPreflight.VerifyPairAsync(settings, shepherd.OrganizationId, butler.OrganizationId, probe: null, ct)
            .ConfigureAwait(false);
        return await RunAsync(evidenceRoot, artifactRoot, run, shepherd, butler, shepherdPhone, butlerPhone,
            CheckUnusedAsync, CreateAsync, VerifyAllocationAsync, ct).ConfigureAwait(false);

        Task CheckUnusedAsync(string organization, string code, CancellationToken token)
        {
            using var lease = verified.Open(organization, token);
            var service = new ReadOnlyOrganizationService(lease.Service);
            var query = new QueryExpression("account") { ColumnSet = new ColumnSet("accountid"), TopCount = 2 };
            query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, code);
            var rows = service.RetrieveMultiple(query);
            token.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
            return Task.CompletedTask;
        }

        async Task CreateAsync(string[] args, CancellationToken token)
        {
            var result = await TestTenantCli.RunAsync(args, catalog, verified, TextWriter.Null, settings,
                failure => diagnostics.Report(failure, "Live3P.M1.TenantSetup", notify: false),
                artifactRoot: null, diagnostics, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result != 0) throw Rejected();
        }

        Task VerifyAllocationAsync(TestTenantManifest manifest, string expectedChannel, CancellationToken token)
        {
            using var lease = verified.Open(manifest.Organization, token);
            var service = new ReadOnlyOrganizationService(lease.Service);
            var tenants = new TestTenantService(service, manifest.Organization, manifest.Product, artifactRoot);
            if (tenants.ReadChannelKey(manifest.Code, token) != expectedChannel) throw Rejected();
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 只接受本輪兩個已核身組織的基線與手機識別。寫前委派只讀，建立及讀回各自耗用一個獨立操作。
    /// </summary>
    internal static async Task<TestTenantManifest[]> RunAsync(string evidenceRoot, string artifactRoot, Guid run,
        M1CleanupBaseline shepherd, M1CleanupBaseline butler, string shepherdPhone, string butlerPhone,
        Func<string, string, CancellationToken, Task> requireUnused,
        Func<string[], CancellationToken, Task> execute,
        Func<TestTenantManifest, string, CancellationToken, Task> verifyAllocation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requireUnused);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(verifyAllocation);
        ct.ThrowIfCancellationRequested();
        if (run == Guid.Empty || !Path.IsPathFullyQualified(evidenceRoot) || !Path.IsPathFullyQualified(artifactRoot) ||
            !ValidRecipient(shepherdPhone) || !ValidRecipient(butlerPhone)) throw Rejected();
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);

        var plan = new[]
        {
            new SetupTenant(shepherd.Organization, "GoodShepherd2", "c001", "測試甲教會", shepherd.Channel, "--admin"),
            new SetupTenant(shepherd.Organization, "GoodShepherd2", "c002", "測試乙教會", shepherd.Channel, null),
            new SetupTenant(butler.Organization, "GoodButler", "b001", "測試甲建設", butler.Channel, "--member"),
            new SetupTenant(butler.Organization, "GoodButler", "b002", "測試乙建設", butler.Channel, "--member")
        };

        // 若同輪早已開始，不必再查遠端。清冊是唯一回復依據，無法確認不存在時不當作空目錄。
        RequireUnusedFile(Path.Combine(evidenceRoot, run.ToString("N") + ".baseline-before.json"));
        RequireUnusedFile(Path.Combine(evidenceRoot, M1TenantCleanupBinding.Name(evidenceRoot, run)));
        foreach (var setup in plan)
            RequireUnusedFile(Path.Combine(artifactRoot, "test-tenants", setup.Code + ".json"));

        foreach (var setup in plan)
        {
            ct.ThrowIfCancellationRequested();
            await requireUnused(setup.Organization, setup.Code, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        _ = M1CleanupBaseline.SaveBefore(evidenceRoot, run, shepherd, butler);

        var completed = new TestTenantManifest[plan.Length];
        var tenants = new HashSet<(string Organization, Guid Tenant)>();
        var contacts = new HashSet<(string Organization, Guid Contact)>();
        for (var index = 0; index < plan.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var setup = plan[index];
            var args = BuildCommand(setup, setup.Product == "GoodShepherd2" ? shepherdPhone : butlerPhone);
            try
            {
                await execute(args, ct).ConfigureAwait(false);
            }
            finally
            {
                // F12 在呼叫內同步取得成員值；等命令排空才清除這個陣列中的身分參照。
                if (setup.RoleOption is not null) args[^1] = "";
            }

            var manifest = TestTenantManifest.Load(artifactRoot, setup.Organization, setup.Code);
            var members = manifest.Records.Where(row => row.EntityLogicalName == "contact").Take(2).ToArray();
            if (manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed || manifest.Product != setup.Product ||
                !tenants.Add((setup.Organization, manifest.TenantId)) ||
                members.Length != (setup.RoleOption is null ? 0 : 1) ||
                (members.Length == 1 && !contacts.Add((setup.Organization, members[0].Id))))
                throw Rejected();

            // F12 已返回成功後再使用獨立、有限的唯讀期限。晚到取消不應促成同一租戶重建。
            using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await verifyAllocation(manifest, setup.Channel, readDeadline.Token).ConfigureAwait(false);
            readDeadline.Token.ThrowIfCancellationRequested();
            completed[index] = manifest;
        }
        ct.ThrowIfCancellationRequested();
        M1TenantCleanupBinding.Save(evidenceRoot, run, shepherd, butler, completed);
        return completed;
    }

    /// <summary>
    /// 使用與建立同一台架、SQL 身分與 F12 組態，在任何清理寫入前重新驗證兩個產品的原始／有效登入及資料庫，再執行固定清理命令。呼叫端借出仍開啟的 M1 三資源租約、先移除 M1 專屬發送與審核紀錄，
    /// 並已用伺服器驗清楚傳入的 LINE client 及 F12 憑據是同一核定測試 Channel。SDK 每次租用都重新驗明組織。
    /// 完成 F12 原子清理與精確查無之後獨立讀回兩組織及兩 Channel，所有非預期錯誤均不發布成功證據。
    /// </summary>
    internal static async Task CleanupF12Async(string evidenceRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler, OrganizationCatalog catalog, IOrganizationConnector connector, IConfiguration settings,
        ExceptionDiagnostics diagnostics, ILineMessagingClient shepherdLine, ILineMessagingClient butlerLine,
        F5PushLiveLockLease window, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(shepherdLine);
        ArgumentNullException.ThrowIfNull(butlerLine);
        ArgumentNullException.ThrowIfNull(window);
        ct.ThrowIfCancellationRequested();
        window.RequireActiveM1();
        M1CleanupBaseline.VerifyAfter(evidenceRoot, run, shepherd, butler);
        var shepherdTarget = catalog.GetTest(shepherd.Organization);
        var butlerTarget = catalog.GetTest(butler.Organization);
        var verified = new VerifiedSetupConnector(connector, shepherdTarget, shepherd.OrganizationId,
            butlerTarget, butler.OrganizationId, ct);
        var artifactRoot = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts");
        await M1GoodButlerSqlPreflight.VerifyPairAsync(settings, shepherd.OrganizationId, butler.OrganizationId, probe: null, ct)
            .ConfigureAwait(false);
        await CleanupAsync(evidenceRoot, artifactRoot, run, shepherd, butler, Clean, ReadAfter, ct).ConfigureAwait(false);

        async Task Clean(string[] args, CancellationToken token)
        {
            var result = await TestTenantCli.RunAsync(args, catalog, verified, TextWriter.Null, settings,
                failure => diagnostics.Report(failure, "Live3P.M1.TenantCleanup", notify: false),
                artifactRoot: null, diagnostics, token).ConfigureAwait(false);
            if (result != 0) throw Rejected();
        }

        async Task<(M1CleanupBaseline Shepherd, M1CleanupBaseline Butler)> ReadAfter(CancellationToken token)
        {
            var readers = new VerifiedSetupConnector(connector, shepherdTarget, shepherd.OrganizationId,
                butlerTarget, butler.OrganizationId, token);
            var shepherdAfter = await M1CleanupBaseline.ReadAsync(shepherdTarget, shepherd.OrganizationId, shepherd.Channel,
                readers, shepherdLine, token).ConfigureAwait(false);
            var butlerAfter = await M1CleanupBaseline.ReadAsync(butlerTarget, butler.OrganizationId, butler.Channel,
                readers, butlerLine, token).ConfigureAwait(false);
            return (shepherdAfter, butlerAfter);
        }
    }

    /// <summary>
    /// 先核對原四份清冊及基線，逐一等待 F12 退出並證明清冊已移除。任何失敗後保留批次意圖，禁止自動重入。
    /// 讀回改用有界獨立期限，最終收據只有正式租戶鍵及兩組織純計數。
    /// </summary>
    internal static async Task CleanupAsync(string evidenceRoot, string artifactRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler, Func<string[], CancellationToken, Task> clean,
        Func<CancellationToken, Task<(M1CleanupBaseline Shepherd, M1CleanupBaseline Butler)>> readAfter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clean);
        ArgumentNullException.ThrowIfNull(readAfter);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(evidenceRoot) || run == Guid.Empty) throw Rejected();
        var key = run.ToString("N");
        var intent = key + ".f12-cleanup-intent.json";
        var after = key + ".f12-cleanup-after.json";
        RequireUnusedFile(Path.Combine(evidenceRoot, intent));
        RequireUnusedFile(Path.Combine(evidenceRoot, after));
        M1CleanupBaseline.VerifyAfter(evidenceRoot, run, shepherd, butler);
        var originals = M1TenantCleanupBinding.Verify(evidenceRoot, artifactRoot, run, shepherd, butler);
        var tenants = originals.Select(original => new CleanupTenant(original.Organization, original.Code, original.TenantId)).ToArray();
        _ = SchemaFiles.WriteNew(evidenceRoot, intent, new CleanupIntent(run, tenants));
        foreach (var original in originals.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            var manifest = TestTenantManifest.Load(artifactRoot, original.Organization, original.Code);
            if (manifest.CreationOutcome != original.CreationOutcome || manifest.Product != original.Product ||
                !manifest.Records.SequenceEqual(original.Records)) throw Rejected();
            string[] args = ["test-tenant", "cleanup", "--org", original.Organization, "--code", original.Code];
            await clean(args, ct).ConfigureAwait(false);
            try { RequireUnusedFile(Path.Combine(artifactRoot, "test-tenants", original.Code + ".json")); }
            catch (IOException) { throw Rejected(); }
        }

        using var readDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var restored = await readAfter(readDeadline.Token).ConfigureAwait(false);
        readDeadline.Token.ThrowIfCancellationRequested();
        M1CleanupBaseline.VerifyAfter(evidenceRoot, run, restored.Shepherd, restored.Butler);
        _ = SchemaFiles.WriteNew(evidenceRoot, after, new CleanupComplete(run, tenants, restored.Shepherd, restored.Butler));
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>由已驗證的 F12 清冊定錨清理範圍，無手機、憑據或資料列內容。</summary>
    private sealed record CleanupTenant(string Organization, string Code, Guid Tenant);

    /// <summary>首寫前發行的批次意圖，失敗後可回查 F12 的原始清冊與遠端結果。</summary>
    private sealed record CleanupIntent(Guid Run, CleanupTenant[] Tenants);

    /// <summary>四個清冊結案後，保全雙組織各自讀回的證據。</summary>
    private sealed record CleanupComplete(Guid Run, CleanupTenant[] Tenants, M1CleanupBaseline Shepherd, M1CleanupBaseline Butler);

    /// <summary>固定子命令及選項。好牧人兩案鎖 T01，兩個好管家案件都鎖住本輪已認證的 Channel。</summary>
    private static string[] BuildCommand(SetupTenant setup, string phone)
    {
        string[] command = ["test-tenant", "create", "--org", setup.Organization,
            "--product", setup.Product, "--code", setup.Code, "--name", setup.DisplayName, "--expect-channel", setup.Channel];
        return setup.RoleOption is null ? command : [.. command, setup.RoleOption, phone];
    }

    /// <summary>驗證本輪使用的正式 LINE 使用者識別形狀，只留在記憶體，不作其他產品的後備值。</summary>
    private static bool ValidRecipient(string? value) =>
        value is { Length: 33 } && value[0] == 'U' && value.Skip(1).All(char.IsAsciiHexDigitLower);

    /// <summary>拒絕舊清冊、重入和連結。只將可確定的兩種查無例外當成未建立。</summary>
    private static void RequireUnusedFile(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("M1 setup already has evidence for an active or interrupted run.");
    }

    /// <summary>固定且不含手機資料的安全錯誤，完整原始失敗留給持鎖的外層診斷。</summary>
    private static InvalidDataException Rejected() => new("M1 tenant setup scope or allocation is unconfirmed.");

    /// <summary>單一核定的配置項，只保存公開代碼、產品及角色模式，沒有 LINE 身分。</summary>
    private sealed record SetupTenant(string Organization, string Product, string Code, string DisplayName, string Channel, string? RoleOption);

    /// <summary>短命的組合接縫，只持兩個已核定目標及原 connector，從未持有網路資源。</summary>
    private sealed class VerifiedSetupConnector(IOrganizationConnector source, OrganizationDefinition shepherd, Guid shepherdId,
        OrganizationDefinition butler, Guid butlerId, CancellationToken ct) : IOrganizationConnector
    {
        /// <summary>供正式 F12 命令連到本輪固定組織，成功的短命租約由 F12 關閉。</summary>
        public OrganizationLease Connect(string organization) => Open(organization, ct);

        /// <summary>唯讀預檢或讀回各自使用新租約，身分不符或故障即關閉，不將連線交給 F12。</summary>
        internal OrganizationLease Open(string organization, CancellationToken token)
        {
            var (target, expected) = organization switch
            {
                "goodshepherd20" => (shepherd, shepherdId),
                "construction" => (butler, butlerId),
                _ => throw Rejected()
            };
            token.ThrowIfCancellationRequested();
            var owner = source.Connect(organization);
            try
            {
                var service = new ReadOnlyOrganizationService(owner.Service);
                ProductionGuard.VerifyServer(service, target, token);
                var response = service.Execute(new WhoAmIRequest());
                token.ThrowIfCancellationRequested();
                if (response is not WhoAmIResponse identity ||
                    identity.OrganizationId != expected || identity.UserId == Guid.Empty)
                    throw Rejected();
                return owner;
            }
            catch (Exception primary)
            {
                try { owner.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                throw;
            }
        }
    }
}
