/*
檔案整體說明
目的與定位：M1 四個測試租戶建立、確認及清理的協調入口。
主要功能與流程：正式入口以兩產品各自 F12 設定驗 SQL 登入與資料庫，四碼預檢後在首寫前持久化雙組織基線及固定清理計畫。逐筆交易送出前綁定完整正式列鍵，確認後另寫回證。清理沿用同一意圖；已確認清冊仍存在才呼叫 F12，缺檔逐筆查無，未決清冊保留但不阻斷獨立已確認租戶的清理。未決清冊存在時不發布整輪成功；其餘在雙組織基線讀回一致後才結案。
使用邊界與維護：只接受核定測試組織及 Channels；兩個正式入口驗證呼叫端借入的 M1 三資源租約仍開啟，不接受 F5 的租約。呼叫端先驗環境與兩支產品管道，並在工作完整排空後才釋放租約。手機識別僅借給當次 F12 呼叫，不寫入 M1 收據；故障不盲目重送。清理須從同次機器及手機階段收束後呼叫，呼叫端先清除獨立擁有的推播與審核紀錄，並排空測試操作。部分清理重試只沿用同一回合、同一收據與同一正式 ID，不推導新目標。
資源與驗證：F12 擁有寫入鎖及命令租約，本檔獨立擁有每次唯讀 SDK 租約。雙產品 SQL 預檢依序擁有兩條互不共用的有界唯讀連線，完成釋放後才開 SDK，呼叫端擁有推播及後續清理。此協調器只持少量純值並等待每個已開始任務排空，清理保全原基線、固定範圍、逐租戶 manifest 摘要及清理意圖；任何成功都須排空 F12 並獨立讀回兩組織基線。離線測試驗缺少專屬 SQL 設定阻斷、清冊順序、晚取消、部分建立恢復、清理續跑與基線不符。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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
            var command = TestTenantCli.Parse(args);
            var scoped = new RecordingCreateConnector(verified, command.Organization, transaction =>
            {
                window.RequireActiveM1();
                token.ThrowIfCancellationRequested();
                var manifest = TestTenantManifest.Load(artifactRoot, command.Organization, command.Code);
                RecordBeforeSubmit(transaction, manifest, command.Product, () =>
                    M1TenantCleanupBinding.RecordSubmission(evidenceRoot, run, shepherd, butler, manifest));
            }, token);
            var result = await TestTenantCli.RunAsync(args, catalog, scoped, TextWriter.Null, settings,
                failure => diagnostics.Report(failure, "Live3P.M1.TenantSetup", notify: false),
                artifactRoot: null, diagnostics, token).ConfigureAwait(false);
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
        {
            RequireUnusedFile(Path.Combine(evidenceRoot, M1TenantCleanupBinding.EntryName(evidenceRoot, run, setup.Code)));
            RequireUnusedFile(Path.Combine(evidenceRoot, M1TenantCleanupBinding.SubmissionName(evidenceRoot, run, setup.Code)));
            RequireUnusedFile(Path.Combine(artifactRoot, "test-tenants", setup.Code + ".json"));
        }

        foreach (var setup in plan)
        {
            ct.ThrowIfCancellationRequested();
            await requireUnused(setup.Organization, setup.Code, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        _ = M1CleanupBaseline.SaveBefore(evidenceRoot, run, shepherd, butler);
        M1TenantCleanupBinding.Prepare(evidenceRoot, run, shepherd, butler);

        var completed = new TestTenantManifest[plan.Length];
        var tenants = new HashSet<(string Organization, Guid Tenant)>();
        var contacts = new HashSet<(string Organization, Guid Contact)>();
        for (var index = 0; index < plan.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var setup = plan[index];
            var manifestPath = Path.Combine(artifactRoot, "test-tenants", setup.Code + ".json");
            RequireUnusedFile(manifestPath);
            var args = BuildCommand(setup, setup.Product == "GoodShepherd2" ? shepherdPhone : butlerPhone);
            try
            {
                await execute(args, ct).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                // 只有仍持有本次操作窗口的命令，才能把已排空且確認的 F12 清冊綁到本回合。
                try
                {
                    if (M1TenantCleanupBinding.Exists(manifestPath))
                    {
                        var retained = TestTenantManifest.Load(artifactRoot, setup.Organization, setup.Code);
                        if (retained.CreationOutcome == TestTenantCreationOutcome.Confirmed)
                            M1TenantCleanupBinding.Record(evidenceRoot, run, shepherd, butler, retained);
                    }
                }
                catch (Exception evidenceFailure) { throw new AggregateException(failure, evidenceFailure); }
                throw;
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

            // F12 已保存 confirmed manifest；先把該筆清理身份獨立 flush，再做可取消的配額讀回。
            M1TenantCleanupBinding.Record(evidenceRoot, run, shepherd, butler, manifest);

            // F12 已返回成功後再使用獨立、有限的唯讀期限。晚到取消不應促成同一租戶重建。
            using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await verifyAllocation(manifest, setup.Channel, readDeadline.Token).ConfigureAwait(false);
            readDeadline.Token.ThrowIfCancellationRequested();
            completed[index] = manifest;
        }
        ct.ThrowIfCancellationRequested();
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
        await CleanupAsync(evidenceRoot, artifactRoot, run, shepherd, butler, Clean, RequireAbsent, ReadAfter, ct).ConfigureAwait(false);

        async Task Clean(string[] args, CancellationToken token)
        {
            window.RequireActiveM1();
            var result = await TestTenantCli.RunAsync(args, catalog, verified, TextWriter.Null, settings,
                failure => diagnostics.Report(failure, "Live3P.M1.TenantCleanup", notify: false),
                artifactRoot: null, diagnostics, token).ConfigureAwait(false);
            if (result != 0) throw Rejected();
        }

        Task RequireAbsent(M1TenantCleanupBinding.Entry original, CancellationToken token)
        {
            window.RequireActiveM1();
            using var lease = verified.Open(original.Organization, token);
            var service = new ReadOnlyOrganizationService(lease.Service);
            foreach (var group in original.Keys.GroupBy(key => key.Entity, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var query = new QueryExpression(group.Key) { ColumnSet = new ColumnSet(false), TopCount = 1 };
                query.Criteria.AddCondition(group.Key + "id", ConditionOperator.In, group.Select(key => (object)key.Id).ToArray());
                RequireNoRows(query);
            }
            var byCode = new QueryExpression("account") { ColumnSet = new ColumnSet(false), TopCount = 1 };
            byCode.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, original.Code);
            RequireNoRows(byCode);
            return Task.CompletedTask;

            void RequireNoRows(QueryExpression query)
            {
                token.ThrowIfCancellationRequested();
                var rows = service.RetrieveMultiple(query);
                token.ThrowIfCancellationRequested();
                if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
            }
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
    /// 核對原始基線、固定計畫及已確認清冊子集。續跑時剩餘清冊必須與原正式鍵一致，缺席清冊則須先證明正式鍵查無，
    /// 不把本機缺檔當作遠端成功。最後用有界獨立期限讀回雙組織基線。
    /// </summary>
    internal static async Task CleanupAsync(string evidenceRoot, string artifactRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler, Func<string[], CancellationToken, Task> clean,
        Func<M1TenantCleanupBinding.Entry, CancellationToken, Task> requireAbsent,
        Func<CancellationToken, Task<(M1CleanupBaseline Shepherd, M1CleanupBaseline Butler)>> readAfter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clean);
        ArgumentNullException.ThrowIfNull(requireAbsent);
        ArgumentNullException.ThrowIfNull(readAfter);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(evidenceRoot) || run == Guid.Empty) throw Rejected();
        var key = run.ToString("N");
        var intent = key + ".f12-cleanup-intent.json";
        var after = key + ".f12-cleanup-after.json";
        RequireUnusedFile(Path.Combine(evidenceRoot, after));
        M1CleanupBaseline.VerifyAfter(evidenceRoot, run, shepherd, butler);
        var recovery = M1TenantCleanupBinding.Verify(evidenceRoot, artifactRoot, run, shepherd, butler);
        var originals = recovery.Entries;
        var tenants = originals.Select(original => new CleanupTenant(original.Organization, original.Code, original.TenantId,
            original.KeysSha256)).ToArray();
        WriteOrVerifyCleanupIntent(evidenceRoot, intent, new CleanupIntent(run, tenants));
        foreach (var original in originals.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            if (recovery.UnresolvedCodes.Contains(original.Code)) continue;
            var manifestPath = Path.Combine(Path.GetFullPath(artifactRoot), "test-tenants", original.Code + ".json");
            if (!M1TenantCleanupBinding.Exists(manifestPath))
            {
                using var absenceDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                absenceDeadline.CancelAfter(TimeSpan.FromSeconds(45));
                await requireAbsent(original, absenceDeadline.Token).ConfigureAwait(false);
                absenceDeadline.Token.ThrowIfCancellationRequested();
                continue;
            }
            var manifest = TestTenantManifest.Load(artifactRoot, original.Organization, original.Code);
            if (!M1TenantCleanupBinding.Matches(original, manifest)) throw Rejected();
            string[] args = ["test-tenant", "cleanup", "--org", original.Organization, "--code", original.Code];
            await clean(args, ct).ConfigureAwait(false);
            try { RequireUnusedFile(manifestPath); }
            catch (IOException) { throw Rejected(); }
        }

        if (recovery.UnresolvedCodes.Count != 0)
            throw new InvalidDataException("M1 cleanup retained unresolved F12 manifests; verified tenants were handled separately.");

        using var readDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var restored = await readAfter(readDeadline.Token).ConfigureAwait(false);
        readDeadline.Token.ThrowIfCancellationRequested();
        M1CleanupBaseline.VerifyAfter(evidenceRoot, run, restored.Shepherd, restored.Butler);
        _ = SchemaFiles.WriteNew(evidenceRoot, after, new CleanupComplete(run, tenants, restored.Shepherd, restored.Butler));
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>由已驗證的 F12 清冊定錨清理範圍，摘要綁定完整列鍵且不含手機或憑據。</summary>
    private sealed record CleanupTenant(string Organization, string Code, Guid Tenant, string KeysSha256);

    /// <summary>首寫前發行的批次意圖，失敗後可回查 F12 的原始清冊與遠端結果。</summary>
    private sealed record CleanupIntent(Guid Run, CleanupTenant[] Tenants);

    /// <summary>四個清冊結案後，保全雙組織各自讀回的證據。</summary>
    private sealed record CleanupComplete(Guid Run, CleanupTenant[] Tenants, M1CleanupBaseline Shepherd, M1CleanupBaseline Butler);

    /// <summary>
    /// 首次清理以原子 WriteNew 保存意圖；續跑只接受逐欄完全相同的同回合 JSON，不覆寫或擴大正式租戶集合。
    /// </summary>
    private static void WriteOrVerifyCleanupIntent(string evidenceRoot, string name, CleanupIntent expected)
    {
        var path = Path.Combine(evidenceRoot, name);
        if (!M1TenantCleanupBinding.Exists(path))
        {
            _ = SchemaFiles.WriteNew(evidenceRoot, name, expected);
            return;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var document = JsonDocument.Parse(stream,
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            if (!JsonElement.DeepEquals(document.RootElement, JsonSerializer.SerializeToElement(expected, SchemaFiles.Json)))
                throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw Rejected();
        }
    }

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

    /// <summary>
    /// 比對 F12 首次建立交易的完整正式列鍵與已落檔清冊，兩者集合及筆數必須相同。
    /// 持久化委派一旦失敗，呼叫端不得送出交易；不保留完整要求或使用者欄位。
    /// </summary>
    internal static void RecordBeforeSubmit(ExecuteTransactionRequest transaction, TestTenantManifest manifest,
        string product, Action persist)
    {
        var requests = transaction.Requests;
        if (manifest.Product != product || manifest.CreationOutcome != TestTenantCreationOutcome.Unknown ||
            transaction.ReturnResponses is not true || requests is null || requests.Count != manifest.Records.Count)
            throw Rejected();

        var keys = manifest.Records.ToHashSet();
        foreach (var request in requests)
        {
            if (request is not CreateRequest { Target: { } row } ||
                !keys.Remove(new TestTenantRecordId(row.LogicalName, row.Id))) throw Rejected();
        }
        if (keys.Count != 0) throw Rejected();
        persist();
    }

    /// <summary>F12 建立的單次租用接縫，只接本次核定組織並將首筆交易落檔委派交給租約。</summary>
    private sealed class RecordingCreateConnector(VerifiedSetupConnector source, string expectedOrganization,
        Action<ExecuteTransactionRequest> record, CancellationToken token) : IOrganizationConnector
    {
        /// <summary>SDK 仍由原租約唯一釋放；命令退出後轉接不保存連線或身分。</summary>
        public OrganizationLease Connect(string organization)
        {
            if (organization != expectedOrganization) throw Rejected();
            var owner = source.Open(organization, token);
            try { return new OrganizationLease(new RecordingCreateService(owner.Service, record), owner.Dispose); }
            catch { owner.Dispose(); throw; }
        }
    }

    /// <summary>借用同步 F12 SDK 呼叫，只在第一次交易前寫證據；之後的 F12 原補償邏輯及錯誤保持不變。</summary>
    private sealed class RecordingCreateService(IOrganizationService source, Action<ExecuteTransactionRequest> record) : IOrganizationService
    {
        private bool recorded;

        /// <summary>首交易的正式鍵必須先落檔；若落檔拋錯不會轉發。同步 F12 不會並行共用此租約。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is ExecuteTransactionRequest transaction)
            {
                if (!recorded)
                {
                    record(transaction);
                    recorded = true;
                }
                return source.Execute(transaction);
            }
            // 只有 F12 原租戶建立與補償會使用的讀取訊息可通過，避免新寫入旁路跳過首筆證據。
            return request switch
            {
                WhoAmIRequest or RetrieveCurrentOrganizationRequest or RetrieveAttributeRequest => source.Execute(request),
                _ => throw Rejected()
            };
        }

        /// <summary>原 F12 依正式鍵唯讀核對，不保存回應。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => source.Retrieve(entityName, id, columnSet);

        /// <summary>原 F12 依核定租戶查詢，不擴大查詢。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => source.RetrieveMultiple(query);

        /// <summary>禁止繞過首交易證據直接建立資料。</summary>
        public Guid Create(Entity entity) => throw Rejected();

        /// <summary>建立流程不使用直接更新。</summary>
        public void Update(Entity entity) => throw Rejected();

        /// <summary>原 F12 的補償只經既有交易，不提供額外刪除入口。</summary>
        public void Delete(string entityName, Guid id) => throw Rejected();

        /// <summary>建立流程不直接建立關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw Rejected();

        /// <summary>建立流程不直接解除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw Rejected();
    }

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
