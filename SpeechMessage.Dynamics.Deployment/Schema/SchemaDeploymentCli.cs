/*
 * 檔案整體說明
 *
 * 目的與定位：本檔承接DeploymentCli明確--schema與export-metadata命令，提供不依賴Plugin DLL的P1結構操作路由。
 * CR-A-011場地新建查閱保留其原件接續入口；通用變更單稽核接續僅限goodshepherd20，要求原單plan與before證明欄位由同單新建，Published Audit=false，逐欄讀回型別與欄位身份後只補IsAuditEnabled=true，完成後另產fresh plan接續剩餘新增鍵。
 * 主要功能：嚴格解析plan/apply/verify/export-metadata與 goodshepherd20 專用 inspect-weekly-attendance-link 唯讀命令，以及受限smoke／complete-created-audit；唯一--org/--schema/--plan/--before組合，只有共同ProductionGuard核定的組織可進connector，正式寫入須旗標與名稱確認。
 * 輸入與流程：schema限定本repo d365/schema，plan限定該組織artifacts；先核對路徑祖先link/junction、讀strict JSON，再由既有connector取得一次lease。
 * FS 三個新產品的 plan／apply／verify 不接受單檔覆寫，改從 layers.json 組合完整平台與產品層；
 * goodshepherdback 的明確 --schema 契約保持原樣。分層載入及未知目標拒絕都發生在連線之前。
 * goodshepherd20 的 --phase 9-second 驗 CR-A-004 至 CR-A-006。CR-A-008 使用獨立 --phase 9-trial-stage，沿原租約與作用範圍重驗。
 * goodshepherd20 可用 --phase 10-key-columns 選取先行六欄，或用 --phase 10 選取完整產品批次；R2-C-024 有單欄 goodshepherd20 scope。套用須以相同模式重驗 plan。
 * goodshepherd20 的 --phase 11 與 --phase 11-readonly 可執行固定只新增方案的 plan／verify。
 * --phase 11-dateonly-sampling 用原核定 plan 與 before 離線列出兩筆診斷取樣。apply 另驗精確計畫雜湊、
 * 02 §5.1 環境鎖、組織鎖、已發布 phase 10 與 UI／metadata 雙來源。只取樣，執行及續作證據保留於機器共享目錄。
 * --phase 11-calendar-sampling 只取原建行事曆表及一個八值欄。11-calendar-continuation 要求兩次正式收據、
 * 同輪完整讀回及受控 366 筆剩餘計畫，兩種動作皆須持有專用時間窗。
 * --phase change-order-add-only 使用變更單 schema 自帶白名單，只新增明列的實體／欄位／查閱關聯／鍵；apply 從 C:\ProgramData\SpeechMessage\lanes\gs2 借用該 schema 工作包環境鎖，並取得既有組織寫鎖。
 * 此路由不接受任意 schema 路徑，也不把專用清冊權限擴大到一般 phase 11。
 * plan --before 僅供變更單離線預檢，沿用組織目錄與嚴格解析，成功後輸出另名計畫；不建立 SDK lease 或取得寫入鎖。
 * --phase change-order-batch 限固定 ID 的 goodshepherd20，接受一至三十二份 --schema。plan 給 --before 時標記為離線，
 * verify 給原 --plan、--before 及 --published 只在本機重播。未給 --before 的 plan 使用單次唯讀租約保存原始快照。
 * verify 只給原 --plan 及 --plan-sha256 時，重建同目錄原件後唯讀核對已發布狀態，絕不接續 apply。
 * complete-created-audit 另須 --published 歷史回執，沿用同一寫鎖與原單雜湊。只補本輪新建欄位的稽核旗標，不修改欄型或其他metadata。
 * apply 須帶原線上計畫與核定 --plan-sha256；用計畫同目錄的固定 before 重算所有清冊後，才借 G1-0b 合批
 * 環境鎖及組織寫鎖，再以一個 SDK 租約作業。合批環境鎖放在機器的 GS2 協作目錄；其他階段維持原鎖路徑。
 * 引擎保存逐項讀回及故障，仍有待建索引或缺失一律回非零。
 * --phase 11-dateonly-recovery-5bbd7278 專供已回執事件，餘下唯一日期欄須驗八份原件、鮮讀、UI 及兩把寫鎖。
 * 固定 G3-0 事件的唯讀命令只重播十六份已鎖定的本機證據，另寫 371 筆尚缺操作與六個待驗檢視。
 * 歷史命令只讀本機。當輪續驗另以同一 SDK 租約核對新鮮雙來源與五表 UI，不取得鎖或原收據寫入權。
 * 兩個唯讀命令均保留原建欄結果未完成，各自輸出規劃收據。固定續作要求核准檔案雜湊、兩把鎖、
 * 同組織原件及同租約當輪組織／UI 一致。首寫標記持久化後，如有中斷則需先讀回，避免重送。
 * 八表參照匯出只讀固定測試組織的兩個完整 SDK 來源，等值後才另存原件及 SHA 收據。此證據提供審閱及離線重播。
 * G3 新元件完整 wire 參照補齊前，--phase 11 apply 在連線和取得寫入鎖之前拒絕。
 * G4 的 --phase 12-platform 限三個核定測試組織，--phase 12-lifecycle 限 goodshepherd20。
 * 一般平台套用在讀取計畫或取鎖前拒絕。首次七表須選 12-platform-first、核對計畫雜湊及兩把寫鎖。
 * 完整先行證據、只新增重算及機器共用標記完成才可送出，曾送過要先核對現場。生命週期另有兩值入口。
 * CR-A-015 的 12-lifecycle-persistence 目前僅允許 goodshepherd20 離線 parser／plan/verify 候選，apply 連線前拒絕。
 * "--phase 13-readonly" 限核定測試複本的唯讀計畫與驗證。13-survey-first 另驗三表固定計畫、兩鎖與送出標記。
 * 13-survey-resume 固定原首批證據及 41 項剩餘計畫，使用獨立的兩鎖窗口與不可覆寫續作標記。
 * apply沿用既有OrganizationWriteLock，持有期間重新盤點／驗plan／保存before／新增；唯讀匯出寫到d365/snapshots/組織的唯一操作目錄。
 * 合批SDK fault保存原Request與有限遮罩內容；後段本機驗收例外以LocalValidation標記，避免誤報成SDK request。
 * smoke與新Lookup稽核補正同持寫鎖；前者先確認已發布結構與Active key、建立及清理自身合成列，後者須原始plan/before且不允許通用metadata更新。
 * 輸出：plan同時提供JSON與可閱讀Markdown；verify有差異為1、key未Active為3、拒絕為2、caller取消為130，只有完整一致才為0。
 * 生命週期與保密：每指令使用本地候選及單一lease，using先歸還服務再釋放寫鎖；沒有共用request、credential、結果cache或無界背景工作。
 * 真正故障傳原Exception給Program注入的共用report，摘要不回顯訊息、參數或機密；正常caller取消不告警，內部timeout仍是失敗。
 * SDK fault 在原例外上報後沿用共同有界診斷，只輸出最多四層 Int32 十六進位錯誤碼；
 * 不讀取 Message、Reason、TraceText 或 ErrorDetails，補充輸出故障不改變原 exit 1。
 * 重要限制：連線成功／plan產生不等於實機寫入授權；沒有隔離、備份與可驗證復原證據前不可自動apply。
 * 維護驗證：SchemaCliTests用真路由／引擎及合成SDK驗完整生命週期、租約歸還、路徑拒絕、取消、真共用ExceptionDiagnostics與敏感本文不落檔。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>明確--schema的結構命令路由；共用P0connector、單次lease與組織寫鎖，不依賴Plugin DLL，不讀request或機密。</summary>
internal static class SchemaDeploymentCli
{
    private const string ChangeOrderBatchPhase = "change-order-batch";
    private const string ChangeOrderBatchPlanFile = "schema-change-order-batch-plan.json";
    private const string ChangeOrderBatchBeforeFile = "schema-change-order-batch-before.json";
    private const string G3SamplingPhase = "11-dateonly-sampling";
    private const string G3CalendarContinuationPhase = "11-calendar-continuation";

    /// <summary>固定八表的獨立參照匯出命令，僅接受 goodshepherd20 測試組織。</summary>
    internal const string G3WireReferencesCommand = "export-g3-wire-references";

    /// <summary>只讀固定測試組織與既定 G3-0 建欄事件，沒有其他回合、apply 或 SDK 入口。</summary>
    internal const string G3ObservedRemainingCommand = "plan-g3-observed-remaining-5bbd7278";

    /// <summary>固定回合及固定組織，當輪 SDK 只讀與保存的本機證據必須逐位元等值。</summary>
    internal const string G3CurrentObservedRemainingCommand = "verify-g3-observed-remaining-5bbd7278";

    /// <summary>唯一可套用固定 G3 取樣後剩餘清單的命令，不開放一般 phase 11 apply。</summary>
    internal const string G3ApplyObservedRemainingCommand = "apply-g3-observed-remaining-5bbd7278";
    /// <summary>執行一個結構指令；全部輸入／白名單／路徑先驗，寫入命令取得同組織鎖，lease在終端report前已歸還。</summary>
    /// <param name="args">Host命令列，不回顯未知內容。</param><param name="connector">既有合法User Secrets connector。</param>
    /// <param name="target">共同入口已授權的canonical組織。</param><param name="catalog">本命令核定的不可變白名單。</param>
    /// <param name="output">Host擁有的安全摘要writer。</param><param name="report">真Exception共用入口，不可捕捉request。</param>
    /// <param name="artifactRoot">Host固定根，只有離線測試注入替代。</param><param name="writeLockTimeout">同組織寫鎖等待上限。</param>
    /// <param name="cancellationToken">命令owner取消。</param><returns>0成功、1差異／故障、2拒絕、3key建置未完成、130caller取消。</returns>
    internal static int Run(string[] args, OrganizationDefinition target, OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output, Action<Exception> report,
        string? artifactRoot, TimeSpan? writeLockTimeout, CancellationToken cancellationToken)
    {
        if (!Parse(args, target.Name, out var command, out var schemaPaths, out var planPath, out var beforePath,
                out var publishedPath, out var phase, out var approvedHash)
            || phase is not null && target.Kind != "test")
        {
            output.WriteLine("Schema command arguments are invalid or not allowlisted.");
            return 2;
        }
        if (command == "apply" && phase == G3ProductPhase.Option)
        {
            output.WriteLine("G3 phase 11 apply requires verified server wire references for all new component types.");
            return 2;
        }
        if (command == "apply" && phase == G4ProductPhase.PlatformScope)
        {
            output.WriteLine("G4 phase 12 apply requires verified published prerequisites and server wire references.");
            return 2;
        }
        if (command == "apply" && phase == G4ProductPhase.LifecyclePersistenceScope)
        {
            output.WriteLine("CR-A-015 lifecycle persistence remains a read-only candidate until its D365 contract is approved.");
            return 2;
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = DeploymentCli.FindRepositoryRoot();
            var artifacts = Path.GetFullPath(artifactRoot ?? Path.Combine(root, "artifacts", "d365"));
            var organizationArtifacts = Path.Combine(artifacts, target.Name);
            var schemaRoot = Path.Combine(root, "d365", "schema");
            for (var index = 0; index < schemaPaths.Count; index++)
            {
                if (!DeploymentCli.IsContainedPath(schemaRoot, schemaPaths[index], out var path))
                {
                    output.WriteLine("Schema or plan path is outside its authorized directory.");
                    return 2;
                }
                EnsureNoLinks(path);
                schemaPaths[index] = path;
            }
            if (planPath is not null && !DeploymentCli.IsContainedPath(organizationArtifacts, planPath, out planPath)
                || beforePath is not null && !DeploymentCli.IsContainedPath(organizationArtifacts, beforePath, out beforePath)
                || publishedPath is not null && !DeploymentCli.IsContainedPath(organizationArtifacts, publishedPath, out publishedPath))
            {
                output.WriteLine("Schema or plan path is outside its authorized directory.");
                return 2;
            }
            if (publishedPath is not null) EnsureNoLinks(publishedPath);
            if (planPath is not null) EnsureNoLinks(planPath);
            if (beforePath is not null) EnsureNoLinks(beforePath);
            EnsureNoLinks(organizationArtifacts);
            if (phase == ChangeOrderBatchPhase)
                return RunChangeOrderBatch(command, organizationArtifacts, schemaPaths, beforePath, planPath, publishedPath,
                    approvedHash, target, catalog, connector, output, report, writeLockTimeout, cancellationToken);

            var schemaPath = schemaPaths.SingleOrDefault();
            if (phase is G4ProductPhase.PlatformFirstOption or G5ProductPhase.FirstOption)
                return RunFirstAdditions(root, organizationArtifacts, planPath!, args[Array.IndexOf(args, "--plan-sha256") + 1],
                    target, catalog, connector, output, writeLockTimeout, survey: phase == G5ProductPhase.FirstOption, cancellationToken);

            if (phase == G5SurveyRecovery.Option)
                return RunSurveyRecovery(root, organizationArtifacts, beforePath!, planPath!, target, catalog, connector,
                    output, writeLockTimeout, cancellationToken);

            if (phase == G3CalendarContinuationPhase)
                return RunG3CalendarContinuation(command, root, organizationArtifacts, planPath, args, target, catalog, connector,
                    output, writeLockTimeout, cancellationToken);

            if (phase == G3CalendarSamplingExecution.Phase)
                return RunG3CalendarSample(command, root, organizationArtifacts, target, catalog, connector, output, writeLockTimeout, cancellationToken);

            if (phase == G3SamplingRecovery.Phase)
                return RunG3Recovery(command, root, organizationArtifacts, target, catalog, connector, output,
                    writeLockTimeout, cancellationToken);
            if (phase == G3SamplingPhase)
            {
                // Parse 已拒絕重複旗標、無值及將旗標當值；只有這個取樣路由需要使用核定雜湊。
                var hashOption = Array.IndexOf(args, "--plan-sha256");
                return RunG3Sample(command, root, organizationArtifacts, planPath!, beforePath!,
                    hashOption < 0 ? null : args[hashOption + 1], target, catalog, connector, output,
                    writeLockTimeout, cancellationToken);
            }

            var definition = phase switch
            {
                G1SecondBatch.Option => SchemaFiles.LoadG1SecondBatch(root),
                G1SecondBatch.TrialStageOption => G1SecondBatch.ExtendTrialStage(SchemaFiles.LoadG1SecondBatch(root)),
                G1BindingInvitePhase.Option => G1BindingInvitePhase.Extend(G1SecondBatch.ExtendTrialStage(SchemaFiles.LoadG1SecondBatch(root))),
                G2KeyColumnPhase.Option => G2KeyColumnPhase.Create(),
                F12ReservationSchema.Option => F12ReservationSchema.Definition(),
                G2ProductPhase.Option => SchemaFiles.LoadG2ProductPhase(root),
                G3ProductPhase.Option or G3ProductPhase.ReadOnlyOption => SchemaFiles.LoadG3ProductPhase(root),
                G3VenueBookingChangeOrder.Scope => SchemaFiles.LoadCrA011VenueBooking(root),
                G3LeaveChangeOrder.Scope => SchemaFiles.LoadCrA012LeaveTransaction(root),
                CrA013CourseChangeOrder.Scope => SchemaFiles.LoadCrA013CourseAuthority(root),
                SchemaAddOnlyScope.Option => SchemaFiles.LoadChangeOrder(schemaPath!),
                R2C024WeeklyPathChangeOrder.Scope => SchemaFiles.LoadR2C024WeeklyPath(root),
                R2C024WeeklyPersistenceChangeOrder.Scope => SchemaFiles.LoadR2C024WeeklyPersistence(root),
                G4ProductPhase.PlatformScope => SchemaFiles.LoadG4PlatformPhase(root, target.Name),
                G4ProductPhase.LifecycleScope => SchemaFiles.LoadG4LifecyclePhase(root, target.Name),
                G4ProductPhase.LifecyclePersistenceScope => SchemaFiles.LoadG4LifecyclePersistencePhase(root, target.Name),
                G5ProductPhase.ReadOnlyOption => SchemaFiles.LoadG5ProductPhase(root),
                _ => schemaPath is not null ? SchemaFiles.Load(schemaPath)
                    : command is "plan" or "apply" or "verify" ? SchemaFiles.LoadForOrganization(root, target.Name) : null
            };
            var expectedScope = phase switch
            {
                G3ProductPhase.ReadOnlyOption => G3ProductPhase.Option,
                G5ProductPhase.ReadOnlyOption => G5ProductPhase.Option,
                _ => phase
            };
            if (definition?.PhaseScope != expectedScope)
            {
                output.WriteLine("A scoped schema requires the matching explicit phase option.");
                return 2;
            }
            if (phase == SchemaAddOnlyScope.Option && (target.Kind != "test" || definition!.Organization != target.Name ||
                !definition.OrganizationId.HasValue || definition.OrganizationId.Value == Guid.Empty))
            {
                output.WriteLine("Change-order scope does not match the selected test organization.");
                return 2;
            }
            var approved = planPath is null ? null : SchemaFiles.ReadPlan(planPath);
            var before = beforePath is null ? null : SchemaFiles.ReadBeforeSnapshot(beforePath);
            var venueCompletion = command == "complete-created-audit" && phase == SchemaAddOnlyScope.Option &&
                definition!.ChangeOrderId == "CR-A-011";
            var changeOrderAuditCompletion = command == "complete-created-audit" && phase == SchemaAddOnlyScope.Option &&
                definition!.ChangeOrderId != "CR-A-011";
            if (venueCompletion)
                SchemaDeploymentEngine.RequireVenueCreation(definition!, approved!, before!, catalog);
            if (command == "plan" && phase == SchemaAddOnlyScope.Option && before is not null)
                return RunChangeOrderPreflight(organizationArtifacts, definition!, before, catalog, output, cancellationToken);
            if (command == "apply" && phase == CrA013CourseChangeOrder.Scope)
                CrA013CourseChangeOrder.RequireOnlyAdditions(approved!, definition!);
            if (command == "apply" && phase == SchemaAddOnlyScope.Option)
            {
                if (approved!.CreatedUtc == DateTimeOffset.UnixEpoch)
                {
                    output.WriteLine("Offline preflight artifacts cannot be used for apply.");
                    return 2;
                }
                SchemaAddOnlyScope.RequireOnlyAdditions(approved, definition!);
            }
            if (command == "apply" && phase == R2C024WeeklyPathChangeOrder.Scope)
                R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(approved!, definition!);
            if (command == "apply" && phase == R2C024WeeklyPersistenceChangeOrder.Scope)
                R2C024WeeklyPersistenceChangeOrder.RequireOnlyAdditions(approved!, definition!);
            string? acceptanceText = null;
            if (command == "smoke")
            {
                var fixture = Path.Combine(Path.GetDirectoryName(schemaPath!)!, "p1-12-acceptance.fixture.json");
                EnsureNoLinks(fixture);
                acceptanceText = SchemaFiles.ReadAcceptanceText(fixture);
            }
            var environmentLockDirectory = GetChangeOrderBatchEnvironmentLockDirectory(
                DeploymentCli.GetSharedOrganizationLockDirectory());
            var environmentRemaining = TimeSpan.Zero;
            var environmentLock = venueCompletion || changeOrderAuditCompletion || command == "apply" && phase == SchemaAddOnlyScope.Option
                ? G3SamplingSdk.BorrowChangeOrderEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                    definition!.WorkPackage!, out environmentRemaining)
                : command == "apply" && phase == G3VenueBookingChangeOrder.Scope
                ? G3SamplingSdk.BorrowEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                    out environmentRemaining, purpose: "CrA011VenueBooking")
                : command == "apply" && phase == G3LeaveChangeOrder.Scope
                    ? G3SamplingSdk.BorrowEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                        out environmentRemaining, purpose: "CrA012Leave")
                    : command == "apply" && phase == CrA013CourseChangeOrder.Scope
                        ? G3SamplingSdk.BorrowEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                            out environmentRemaining, purpose: "CrA013Course")
                        : command == "apply" && phase == R2C024WeeklyPathChangeOrder.Scope
                            ? G3SamplingSdk.BorrowEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                                out environmentRemaining, purpose: "R2C024WeeklyPath")
                            : command == "apply" && phase == R2C024WeeklyPersistenceChangeOrder.Scope
                                ? G3SamplingSdk.BorrowEnvironmentLock(environmentLockDirectory, DateTimeOffset.UtcNow,
                                    out environmentRemaining, purpose: "R2C024WeeklyPersistence")
                : null;
            using var environmentLockOwner = environmentLock;
            using var environmentDeadline = environmentLock is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (environmentDeadline is not null)
            {
                environmentDeadline.CancelAfter(environmentRemaining);
                cancellationToken = environmentDeadline.Token;
            }
            using var writeLock = command is "apply" or "smoke" or "complete-created-audit"
                ? OrganizationWriteLock.Acquire(
                    organizationArtifacts,
                    writeLockTimeout ?? TimeSpan.FromMinutes(5),
                    DeploymentCli.GetSharedOrganizationLockDirectory(),
                    cancellationToken) : null;
            using var lease = connector.Connect(target.Name);
            ProductionGuard.VerifyServer(lease.Service, target, cancellationToken);
            var destination = command == "export-metadata"
                ? Path.Combine(root, "d365", "snapshots", target.Name) : organizationArtifacts;
            EnsureNoLinks(destination);
            var operationRoot = DeploymentCli.CreateOperationDirectory(destination);
            Action<Microsoft.Xrm.Sdk.OrganizationRequest, Exception>? failedRequestObserver = venueCompletion || changeOrderAuditCompletion || command == "apply"
                ? (request, exception) => SchemaApplyFailureEvidence.Write(operationRoot, request, exception, TimeProvider.System.GetUtcNow())
                : null;
            var engine = new SchemaDeploymentEngine(lease.Service, operationRoot, TimeProvider.System, target, catalog,
                failedRequestObserver);
            if (command == "export-metadata")
            {
                _ = engine.Export(cancellationToken);
                output.WriteLine("Complete metadata-only snapshot created.");
                return 0;
            }
            if (command == "inspect-weekly-attendance-link")
            {
                var relationship = SchemaMetadata.ReadWeeklyReportAttendanceRelationship(lease.Service, target, cancellationToken);
                _ = SchemaFiles.WriteNew(operationRoot, "weekly-attendance-relationship.json", relationship);
                output.WriteLine("Published weekly attendance relationship readback created.");
                return 0;
            }
            if (command == "plan")
            {
                var plan = engine.Plan(definition!, cancellationToken);
                if (phase == SchemaAddOnlyScope.Option)
                    SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition!, requireOperations: false);
                if (phase == CrA013CourseChangeOrder.Scope)
                    CrA013CourseChangeOrder.RequireOnlyAdditions(plan, definition!);
                if (phase == R2C024WeeklyPathChangeOrder.Scope)
                    R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(plan, definition!, requireOperations: false);
                if (phase == R2C024WeeklyPersistenceChangeOrder.Scope)
                    R2C024WeeklyPersistenceChangeOrder.RequireOnlyAdditions(plan, definition!, requireOperations: false);
                _ = SchemaFiles.WriteNew(operationRoot, "schema-plan.json", plan);
                _ = SchemaFiles.WritePlanMarkdown(operationRoot, plan);
                output.WriteLine("Schema plan created; additions=" + plan.Operations.Count.ToString(CultureInfo.InvariantCulture));
                return 0;
            }
            if (venueCompletion)
            {
                engine.CompleteVenueLookupAudit(definition!, approved!, before!, cancellationToken);
                output.WriteLine("Venue lookup auditing verified. Remaining additions require a fresh plan.");
                return 0;
            }
            var result = command switch
            {
                "apply" when phase == G4ProductPhase.LifecycleScope =>
                    engine.ApplyLifecycle(approved!, definition!, cancellationToken),
                "apply" => engine.Apply(approved!, definition!, cancellationToken),
                "complete-created-audit" => engine.CompleteCreatedAudits(approved!, before!, definition!, cancellationToken),
                _ => engine.Verify(definition!, cancellationToken)
            };
            if (changeOrderAuditCompletion)
            {
                SchemaAddOnlyScope.RequireOnlyAdditions(result, definition!, requireOperations: false, allowPendingKeys: true);
                _ = SchemaFiles.WriteNew(operationRoot, "remaining-schema-plan.json", result);
                _ = SchemaFiles.WritePlanMarkdown(operationRoot, result);
                output.WriteLine("Created attribute audit readback passed; remaining approved additions=" +
                    result.Operations.Count.ToString(CultureInfo.InvariantCulture));
                return 0;
            }
            if (result.Operations.Count != 0 || result.Ui?.Changes > 0)
            {
                output.WriteLine("Schema differs from the definition; no implicit changes were made.");
                return 1;
            }
            if (result.PendingKeys.Count != 0)
            {
                output.WriteLine("Alternate keys are not Active; verification is incomplete.");
                return 3;
            }
            if (command == "smoke")
            {
                SchemaAcceptanceProbe.Run(lease.Service, operationRoot, acceptanceText!, cancellationToken);
                output.WriteLine("Schema acceptance passed; duplicate alternate key rejected and all probe rows removed.");
                return 0;
            }
            output.WriteLine("Schema metadata matches the definition and all alternate keys are Active.");
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Schema command cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, report, output);
        }
    }

    /// <summary>
    /// 先核對所有來源清冊的測試組織身分。離線 plan／verify 只讀核定目錄，前者標記 UnixEpoch，
    /// 後者先重建原計畫再以一份已發布快照核對每項。線上 plan／verify／apply 交單次 SDK 路由；verify 與 apply 在連線前
    /// 另以計畫的原始 before 重算。暫存資料隸屬本次呼叫，檔案由 SchemaFiles 同步關閉。
    /// </summary>
    private static int RunChangeOrderBatch(string command, string organizationArtifacts, List<string> schemaPaths,
        string? beforePath, string? planPath, string? publishedPath, string? approvedHash, OrganizationDefinition target,
        OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output, Action<Exception> report,
        TimeSpan? writeLockTimeout, CancellationToken cancellationToken)
    {
        var definitions = new List<SchemaDefinition>(schemaPaths.Count);
        foreach (var path in schemaPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var definition = SchemaFiles.LoadChangeOrder(path);
            if (definition.Organization != target.Name || definition.OrganizationId != SchemaChangeOrderBatch.TestOrganizationId)
            {
                output.WriteLine("Batch change-order scope does not match the authorized test organization.");
                return 2;
            }
            SchemaDeploymentEngine.ValidateMergePolicy(definition, target.Name);
            definitions.Add(definition);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (beforePath is null)
            return RunLiveChangeOrderBatch(command, organizationArtifacts, definitions, planPath, approvedHash, publishedPath, target, catalog,
                connector, output, report, writeLockTimeout, cancellationToken);

        var before = SchemaFiles.ReadBeforeSnapshot(beforePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (planPath is null)
        {
            var plan = SchemaChangeOrderBatch.Create(definitions, before, DateTimeOffset.UnixEpoch, catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var directory = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
            _ = SchemaFiles.WritePlanMarkdown(directory, plan);
            var path = SchemaFiles.WriteNew(directory, ChangeOrderBatchPlanFile, plan);
            output.WriteLine(FormattableString.Invariant($"Offline batch plan; sources={definitions.Count}; operations={plan.Operations.Count}."));
            output.WriteLine(path);
            return 0;
        }

        var original = SchemaFiles.ReadPlan(planPath);
        var published = SchemaFiles.ReadBeforeSnapshot(publishedPath!);
        cancellationToken.ThrowIfCancellationRequested();
        var result = SchemaChangeOrderBatch.CreateReadback(original, definitions, before, published, DateTimeOffset.UtcNow, catalog);
        cancellationToken.ThrowIfCancellationRequested();
        var operationRoot = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        _ = SchemaFiles.WriteChangeOrderBatchReadbackMarkdown(operationRoot, result);
        var receipt = SchemaFiles.WriteNew(operationRoot, "schema-change-order-batch-readback.json", result);
        return ReportChangeOrderBatchReadback(result, "Offline batch replay", receipt, output);
    }

    /// <summary>
    /// 在借鎖與 SDK 前，以 CLI 提供的雜湊、相鄰原始快照及全部清冊驗證核定計畫。線上 plan 與 verify 只借一次唯讀租約。
    /// apply 依環境鎖、組織寫鎖、SDK 的順序取得資源，按相反順序確定釋放；同步 SDK 返回後才移交證據。
    /// 環境鎖剩餘時限只約束本次呼叫，寫前現況重規劃與逐項回執由同一引擎及租約負責。
    /// </summary>
    private static int RunLiveChangeOrderBatch(string command, string organizationArtifacts, List<SchemaDefinition> definitions,
        string? planPath, string? approvedHash, string? historicalPath, OrganizationDefinition target, OrganizationCatalog catalog,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, TimeSpan? writeLockTimeout,
        CancellationToken cancellationToken)
    {
        SchemaPlan? approved = null;
        SchemaSnapshot? originalBefore = null;
        if (planPath is not null)
        {
            approved = SchemaFiles.ReadPlan(planPath);
            if (approved.CreatedUtc == DateTimeOffset.UnixEpoch || approved.Sha256 != approvedHash)
            {
                output.WriteLine("Batch apply requires the original online plan and its reviewed digest.");
                return 2;
            }

            var originalBeforePath = Path.Combine(Path.GetDirectoryName(planPath)!, ChangeOrderBatchBeforeFile);
            EnsureNoLinks(originalBeforePath);
            originalBefore = SchemaFiles.ReadBeforeSnapshot(originalBeforePath);
            try
            {
                SchemaChangeOrderBatch.ValidatePlan(approved, definitions, originalBefore, catalog);
            }
            catch (InvalidDataException)
            {
                output.WriteLine("Batch plan does not match the original snapshot and all source change orders.");
                return 2;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var historical = command == "complete-created-audit" ? SchemaFiles.ReadBeforeSnapshot(historicalPath!) : null;
        var shared = command is "apply" or "complete-created-audit" ? DeploymentCli.GetSharedOrganizationLockDirectory() : null;
        var remaining = TimeSpan.Zero;
        using var environmentLock = shared is null ? null : BorrowChangeOrderBatchEnvironmentLock(
            GetChangeOrderBatchEnvironmentLockDirectory(shared), DateTimeOffset.UtcNow, out remaining);
        using var deadline = environmentLock is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline?.CancelAfter(remaining);
        var token = deadline?.Token ?? cancellationToken;
        using var writeLock = shared is null ? null : OrganizationWriteLock.Acquire(organizationArtifacts,
            writeLockTimeout ?? TimeSpan.FromMinutes(5), shared, token);
        token.ThrowIfCancellationRequested();
        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, token);
        var directory = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        var engine = new SchemaDeploymentEngine(lease.Service, directory, TimeProvider.System, target, catalog,
            (request, exception) => SchemaApplyFailureEvidence.Write(directory, request, exception, TimeProvider.System.GetUtcNow()));

        if (approved is null)
        {
            var plan = engine.PlanChangeOrderBatch(definitions, token);
            _ = SchemaFiles.WritePlanMarkdown(directory, plan);
            var path = SchemaFiles.WriteNew(directory, ChangeOrderBatchPlanFile, plan);
            output.WriteLine(FormattableString.Invariant($"Online batch plan; sources={definitions.Count}; operations={plan.Operations.Count}."));
            output.WriteLine(path);
            return 0;
        }

        if (command == "verify")
        {
            var readback = engine.VerifyChangeOrderBatch(approved, definitions, originalBefore!, token);
            return ReportChangeOrderBatchReadback(readback, "Published batch verification", directory, output);
        }
        if (historical is not null)
        {
            var count = engine.CompleteBatchCreatedAudits(approved, definitions, originalBefore!, historical, token);
            output.WriteLine(FormattableString.Invariant($"Batch created-field audits verified: {count}."));
            output.WriteLine(directory);
            return 0;
        }
        if (command != "apply") throw new InvalidDataException("Invalid batch command.");
        try
        {
            var result = engine.ApplyChangeOrderBatch(approved, definitions, token, report);
            return ReportChangeOrderBatchReadback(result, "Batch apply readback", directory, output);
        }
        catch (InvalidDataException exception)
        {
            // SDK observer 已保存的原件優先。回執寫入失敗需獨立回報，仍由外層處理原始驗收錯誤。
            try
            {
                if (!File.Exists(Path.Combine(directory, "schema-apply-failure.json")))
                    SchemaApplyFailureEvidence.Write(directory,
                        new Microsoft.Xrm.Sdk.OrganizationRequest { RequestName = "LocalValidation" }, exception, TimeProvider.System.GetUtcNow());
            }
            catch (Exception evidenceError)
            {
                _ = ReportFailure(evidenceError, report, output);
            }
            throw;
        }
    }

    /// <summary>由正式組織鎖的機器根定位線 C 可寫的 GS2 協作目錄，僅供 goodshepherd20 合批。</summary>
    /// <remarks>操作證據根及個人工作樹不能選擇互斥位置。此路徑只移動合批環境標記；共同組織寫鎖仍在原機器根。</remarks>
    internal static string GetChangeOrderBatchEnvironmentLockDirectory(string sharedOrganizationLockDirectory) =>
        Path.Combine(Path.GetDirectoryName(sharedOrganizationLockDirectory)!, "lanes", "gs2");

    /// <summary>
    /// 檢查固定線 C 合批環境鎖及 45 分鐘臺北時間窗口，不以來源工作包或目的字串模糊比對。
    /// 讀取標記時唯讀借用，FileShare.Read 在租期內護住原件；驗證失敗由此處關檔，
    /// 成功則將唯一處置責任移交本次合批套用命令。
    /// </summary>
    internal static FileStream BorrowChangeOrderBatchEnvironmentLock(string directory, DateTimeOffset now, out TimeSpan remaining)
    {
        const string prefix = "lane=C wp=G1-0b start=";
        const string suffix = " purpose=ChangeOrderSchema scope=" + ChangeOrderBatchPhase;
        const string timeFormat = "yyyy-MM-dd HH:mm";
        var path = Path.Combine(directory, G3SamplingSdk.EnvironmentLockName);
        EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > 256)
                throw new InvalidDataException("Batch change-order environment lock does not match the authorized scope.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 256, leaveOpen: true);
            var line = reader.ReadLine();
            if (line is null || line.Length != prefix.Length + timeFormat.Length + suffix.Length ||
                !line.StartsWith(prefix, StringComparison.Ordinal) || !line.EndsWith(suffix, StringComparison.Ordinal) ||
                reader.ReadLine() is not null ||
                !DateTime.TryParseExact(line.AsSpan(prefix.Length, timeFormat.Length), timeFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                throw new InvalidDataException("Batch change-order environment lock does not match the authorized scope.");

            var elapsed = now - new DateTimeOffset(local, TimeSpan.FromHours(8));
            remaining = TimeSpan.FromMinutes(45) - elapsed;
            if (elapsed < TimeSpan.Zero || remaining <= TimeSpan.Zero)
                throw new InvalidDataException("Batch change-order environment lock is outside the authorized window.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>逐項回執已保存後才輸出固定摘要；結構衝突、失敗或缺件優先於待建索引，所有項目均已發布才回零。</summary>
    private static int ReportChangeOrderBatchReadback(SchemaChangeOrderBatchReadback result, string operation, string evidencePath,
        TextWriter output)
    {
        var pending = result.Items.Count(item => item.Status == "PendingIndex");
        var incomplete = result.Items.Count(item => item.Status is not ("Published" or "PendingIndex"));
        output.WriteLine(FormattableString.Invariant($"{operation}; operations={result.Items.Count}; missing={incomplete}; pending={pending}."));
        output.WriteLine(evidencePath);
        if (incomplete != 0) return 1;
        return pending == 0 ? 0 : 3;
    }

    /// <summary>
    /// 以一份固定組織快照重算變更單，不取得 SDK 或寫鎖。檢查帳戶／聯絡人 Merge、
    /// 正式組織 ID 與清冊白名單後才保存完整規劃；pending key 保留具名證據及非零退出碼。
    /// 此結果不能證明已發布關聯或伺服器可接受寫入，執行時仍須當輪重新規劃。
    /// </summary>
    private static int RunChangeOrderPreflight(string organizationArtifacts, SchemaDefinition definition,
        SchemaSnapshot snapshot, OrganizationCatalog catalog, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SchemaDeploymentEngine.ValidateMergePolicy(definition, definition.Organization!);
        SchemaPlan plan;
        try
        {
            plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch, catalog);
        }
        catch (InvalidDataException error) when (System.Text.RegularExpressions.Regex.IsMatch(error.Message,
            @"\AExisting schema metadata conflicts with the definition: [a-z0-9_. ]{1,192}\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            // 只輸出規劃器固定前綴及有界邏輯名。其他 fault 仍走共用保密回執，不輸出任意服務端本文。
            output.WriteLine(error.Message);
            throw;
        }
        SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition, requireOperations: false, allowPendingKeys: true);
        cancellationToken.ThrowIfCancellationRequested();
        var operationRoot = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        _ = SchemaFiles.WriteNew(operationRoot, "schema-preflight.json", plan);
        _ = SchemaFiles.WritePlanMarkdown(operationRoot, plan);
        output.WriteLine(FormattableString.Invariant($"Offline change-order preflight; additions={plan.Operations.Count}; pendingKeys={plan.PendingKeys.Count}."));
        return plan.PendingKeys.Count == 0 ? 0 : 3;
    }

    /// <summary>
    /// 只讀機器固定證據根，逐份核對雜湊及原身分後，另存審閱計畫.沒有 Connector、標準輸入或鎖，
    /// 任何不符都留原件並拒絕輸出。合成根只由工具的隔離測試接縫注入。
    /// </summary>
    internal static int RunG3ObservedRemaining(string[] args, OrganizationDefinition target, TextWriter output, Action<Exception> report,
        string sharedLockDirectory, string? artifactRoot, CancellationToken ct) =>
        RunG3Observation(args, G3ObservedRemainingCommand, target, output, report, sharedLockDirectory, artifactRoot,
            "g3-observed-remaining-plan.json", SchemaPlanner.CreateG3ObservedRemaining, ct);

    /// <summary>
    /// 先重播原 16 份原件，才開一個唯讀租約。新鮮資料有漂移就拒絕，過程不取得環境鎖或修改原件。
    /// </summary>
    internal static int RunG3CurrentObservedRemaining(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string sharedLockDirectory, string? artifactRoot, CancellationToken ct) =>
        RunG3Observation(args, G3CurrentObservedRemainingCommand, target, output, report, sharedLockDirectory, artifactRoot,
            "g3-current-observed-remaining-plan.json", (root, directory, now, token) =>
            {
                var evidence = G3SamplingRecovery.ReadColumnObservation(root, directory, token);
                using var lease = connector.Connect(target.Name);
                var current = G3SamplingSdk.ReadCurrentObservation(lease.Service, target, evidence.Approval.Selection.OrganizationId, token);
                var plan = SchemaPlanner.CreateG3CurrentObservedRemaining(root, evidence, current, now, token);
                _ = SchemaDeploymentEngine.PlanG3ContinuationViews(lease.Service, SchemaFiles.LoadG3ProductPhase(root),
                    current.Metadata.Working.Metadata, evidence.Approval.Plan.Ui, token);
                return plan;
            }, ct);

    /// <summary>固定 goodshepherd20 續作路由；先驗同一檔案快照與兩把鎖，再重播原件及當輪讀回才可新增。</summary>
    internal static int RunG3ObservedRemainingApply(string[] args, OrganizationDefinition target, OrganizationCatalog catalog,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, string sharedLockDirectory,
        string? artifactRoot, TimeSpan? writeLockTimeout, CancellationToken ct)
    {
        if (args is not [var command, "--org", "goodshepherd20", "--plan", var planPath,
                "--plan-sha256", var approvedHash] || command != G3ApplyObservedRemainingCommand ||
            approvedHash.Length != 64 || !approvedHash.All(char.IsAsciiHexDigitUpper) ||
            target is not { Name: "goodshepherd20", Kind: "test" })
        {
            output.WriteLine("G3 continuation arguments are invalid or not allowlisted.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var root = DeploymentCli.FindRepositoryRoot();
            var artifacts = Path.GetFullPath(artifactRoot ?? Path.Combine(root, "artifacts", "d365"));
            var organizationArtifacts = Path.Combine(artifacts, target.Name);
            if (!DeploymentCli.IsContainedPath(organizationArtifacts, planPath, out planPath))
            {
                output.WriteLine("G3 continuation plan is outside the authorized organization directory.");
                return 2;
            }
            EnsureNoLinks(planPath);
            EnsureNoLinks(organizationArtifacts);
            var document = SchemaFiles.ReadG3ObservedRemainingPlan(planPath);
            if (!string.Equals(document.Sha256, approvedHash, StringComparison.Ordinal))
            {
                output.WriteLine("G3 continuation plan SHA-256 does not match the approved file.");
                return 2;
            }

            var sharedParent = Path.GetDirectoryName(sharedLockDirectory)
                ?? throw new InvalidDataException("Shared lock directory has no parent.");
            var lockDirectory = Path.Combine(sharedParent, "locks");
            using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
                out var remaining, purpose: "Phase11Continuation");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(remaining);
            using var writeLock = OrganizationWriteLock.Acquire(organizationArtifacts,
                writeLockTimeout ?? TimeSpan.FromMinutes(5), sharedLockDirectory, deadline.Token);
            var journal = Path.Combine(sharedLockDirectory, "g3-phase11-continuation-5bbd7278");
            EnsureNoLinks(journal);
            if (File.Exists(Path.Combine(journal, "in-flight.json")))
                throw new InvalidDataException("A previous G3 continuation has a send marker. Reconcile published metadata before considering any recovery.");
            var evidenceDirectory = Path.Combine(sharedLockDirectory, G3SamplingRecovery.SourceDirectory);
            var evidence = G3SamplingRecovery.ReadColumnObservation(root, evidenceDirectory, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            using var lease = connector.Connect(target.Name);
            ProductionGuard.VerifyServer(lease.Service, target, deadline.Token);

            var operationRoot = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
            var engine = new SchemaDeploymentEngine(lease.Service, operationRoot, TimeProvider.System, target, catalog);
            var result = engine.ApplyG3ObservedRemaining(document.Plan, evidence, root, journal, deadline.Token);
            if (result.Operations.Count != 0 || result.Ui?.Changes > 0)
            {
                output.WriteLine("G3 continuation did not reach a published zero-difference state.");
                return 1;
            }
            if (result.PendingKeys.Count != 0)
            {
                output.WriteLine("G3 continuation completed with alternate keys still pending.");
                return 3;
            }

            output.WriteLine("G3 phase 11 additions and six views were published and verified.");
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("G3 continuation cancelled; do not resubmit the prior plan.");
            return 130;
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, report, output);
        }
    }

    /// <summary>固定組織與證據路徑，透過受限規劃來源寫新審閱原件並傳回安全摘要。</summary>
    private static int RunG3Observation(string[] args, string command, OrganizationDefinition target, TextWriter output,
        Action<Exception> report, string sharedLockDirectory, string? artifactRoot, string fileName,
        Func<string, string, DateTimeOffset, CancellationToken, SchemaPlanner.G3ObservedRemainingPlan> read, CancellationToken ct)
    {
        if (args is not [var suppliedCommand, "--org", "goodshepherd20"] || suppliedCommand != command ||
            target is not { Name: "goodshepherd20", Kind: "test" })
        {
            output.WriteLine("G3 observed remaining plan arguments are invalid or not allowlisted.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var root = DeploymentCli.FindRepositoryRoot();
            var evidence = Path.Combine(sharedLockDirectory, G3SamplingRecovery.SourceDirectory);
            var artifacts = Path.GetFullPath(artifactRoot ?? Path.Combine(root, "artifacts", "d365"));
            var destination = Path.Combine(artifacts, target.Name);
            EnsureNoLinks(destination);
            var plan = read(root, evidence, DateTimeOffset.UtcNow, ct);
            ct.ThrowIfCancellationRequested();
            var operationRoot = DeploymentCli.CreateOperationDirectory(destination);
            var result = SchemaFiles.WriteNew(operationRoot, fileName, plan);
            output.WriteLine((plan.CurrentReadback is null ? "G3 observed remaining plan created offline. Operations: "
                : "G3 current readbacks match the original evidence. Operations: ") +
                plan.MetadataPlan.Operations.Count.ToString(CultureInfo.InvariantCulture) + ". Pending views: " +
                plan.PendingViews.Count.ToString(CultureInfo.InvariantCulture) + ". Original write checkpoint: incomplete.");
            output.WriteLine(result);
            output.WriteLine("Plan SHA-256: " + SchemaFiles.ReadG3ObservedRemainingPlan(result).Sha256);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Schema command cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, report, output);
        }
    }

    /// <summary>
    /// 先驗固定組織與輸出根，借一次唯讀 SDK 租約擷取完整參照。兩來源等值且租約歸還後才另建輸出，
    /// 原件經關閉及 SHA 讀回核對後才保存收據。呼叫者只能看到成功收據路徑或既有安全診斷。
    /// </summary>
    internal static int RunG3WireReferences(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string? artifactRoot, CancellationToken ct)
    {
        if (args is not [G3WireReferencesCommand, "--org", "goodshepherd20"] ||
            target is not { Name: "goodshepherd20", Kind: "test" })
        {
            output.WriteLine("G3 wire reference arguments are invalid or not allowlisted.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var root = DeploymentCli.FindRepositoryRoot();
            var artifacts = Path.GetFullPath(artifactRoot ?? Path.Combine(root, "artifacts", "d365"));
            var destination = Path.Combine(artifacts, target.Name);
            EnsureNoLinks(destination);
            var capture = G3SamplingSdk.ReadReferenceWire(connector, target, ct);
            var values = new SortedDictionary<string, UiMetadataPublicationGuard.Scalar>(StringComparer.Ordinal);
            foreach (var pair in capture.Snapshot.Values)
            {
                ct.ThrowIfCancellationRequested();
                values.Add(pair.Key, pair.Value);
            }

            var evidence = new
            {
                FormatVersion = 1, Organization = target.Name, capture.OrganizationId, capture.ServerVersion,
                capture.Entities, ObservedUtc = DateTimeOffset.UtcNow, PublishedAndUnpublishedEquivalent = true,
                capture.Snapshot.CapturedBytes, Values = values
            };
            var sha256 = G3SamplingExecution.EvidenceHash(evidence);
            ct.ThrowIfCancellationRequested();
            EnsureNoLinks(destination);
            var operationRoot = DeploymentCli.CreateOperationDirectory(destination);
            EnsureNoLinks(operationRoot);
            const string evidenceFile = "g3-wire-references.json";
            var evidencePath = SchemaFiles.WriteNew(operationRoot, evidenceFile, evidence);
            UiMetadataBaselineFile.VerifySha256(evidencePath, sha256, ct);
            var receipt = SchemaFiles.WriteNew(operationRoot, "g3-wire-references.sha256.json", new
            {
                evidence.Organization, evidence.OrganizationId, evidence.ServerVersion, evidence.ObservedUtc,
                evidence.Entities, EvidenceFile = evidenceFile, BaselineSha256 = sha256, NodeCount = values.Count
            });
            output.WriteLine("G3 wire references captured from equal published and working metadata.");
            output.WriteLine(receipt);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Schema command cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, report, output);
        }
    }

    /// <summary>把原例外交給共用通知，終端只輸出安全型別及既有診斷摘要。</summary>
    private static int ReportFailure(Exception exception, Action<Exception> report, TextWriter output)
    {
        try { report(exception); }
        catch { try { Console.Error.WriteLine("Schema diagnostic reporting failed."); } catch { } }
        DeploymentCli.WriteSupplementalFailureDiagnostics(exception, output);
        output.WriteLine("Schema command failed (" + exception.GetType().Name + "). Sensitive details are not shown.");
        return 1;
    }

    /// <summary>
    /// 用原計畫與原組織匯出重算固定兩步；離線只落審閱收據。取樣才借環境鎖，並在命令超時或中止後保留原送出證據。
    /// </summary>
    private static int RunG3Sample(string command, string root, string organizationArtifacts, string planPath, string beforePath,
        string? approvedHash, OrganizationDefinition target, OrganizationCatalog catalog, IOrganizationConnector connector,
        TextWriter output, TimeSpan? lockTimeout, CancellationToken ct)
    {
        var plan = SchemaFiles.ReadPlan(planPath);
        if (plan.Ui is null || approvedHash is not null && approvedHash != plan.Sha256)
        {
            output.WriteLine("G3 sample requires the original complete phase 11 plan and its reviewed digest.");
            return 2;
        }
        var before = SchemaFiles.ReadBeforeSnapshot(beforePath);
        var selection = G3DateOnlySampling.Select(root, plan, before);
        if (command == "plan")
        {
            var operation = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
            _ = SchemaFiles.WriteNew(operation, "g3-sampling-plan.json", new
            {
                selection.OrganizationId, selection.PlanSha256, BeforeFingerprint = plan.Fingerprint,
                selection.Field.Behavior, selection.Field.Format,
                Operations = new[] { selection.CreateEntity, selection.CreateAttribute }
            });
            output.WriteLine("G3 sample plan created offline; operations=2.");
            return 0;
        }

        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow, out var remaining);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var operationId = Guid.NewGuid();
        output.WriteLine("G3 sample operation " + operationId.ToString("D") + "; preserving the shared receipt before each send.");
        var completion = G3SamplingExecution.ExecuteSample(root, organizationArtifacts, shared,
            lockTimeout ?? TimeSpan.FromMinutes(5), operationId, plan,
            () => G3SamplingSdk.Open(connector, target, catalog, root, organizationArtifacts, plan, selection.OrganizationId, deadline.Token),
            deadline.Token);
        output.WriteLine("G3 sample transcript verified; checkpoint SHA-256=" + completion.JournalSha256);
        return 0;
    }

    /// <summary>唯一已核定的取樣續作。plan 重播原件，apply 在原機器鎖內重驗，只使用原回應身分與操作。</summary>
    private static int RunG3Recovery(string command, string root, string organizationArtifacts, OrganizationDefinition target,
        OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output, TimeSpan? lockTimeout, CancellationToken ct)
    {
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        if (command == "plan")
        {
            var approval = G3SamplingRecovery.ReadApproval(root, Path.Combine(shared, G3SamplingRecovery.SourceDirectory), ct);
            var operation = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
            var table = approval.Journal.Table!;
            _ = SchemaFiles.WriteNew(operation, "g3-sampling-recovery-plan.json", new
            {
                approval.Journal.Before.OperationId, approval.Selection.PlanSha256, approval.Selection.OrganizationId,
                ParentEntityId = table.EntityId, PrimaryAttributeId = table.PrimaryId, approval.Selection.Field.Behavior,
                approval.Selection.Field.Format, Operations = new[] { approval.Selection.CreateAttribute }
            });
            output.WriteLine("G3 recovery evidence replayed offline; operations=1.");
            return 0;
        }

        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow, out var remaining);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var checkpoint = G3SamplingExecution.ExecuteRecovery(root, organizationArtifacts, shared,
            lockTimeout ?? TimeSpan.FromMinutes(5), approval => G3SamplingSdk.Open(connector, target, catalog, root,
                organizationArtifacts, approval.Plan, approval.Selection.OrganizationId, deadline.Token, approval.Before.Working.Metadata),
            deadline.Token);
        output.WriteLine("G3 recovery transcript verified; checkpoint SHA-256=" + checkpoint);
        return 0;
    }

    /// <summary>
    /// 持線 C 指定的環境鎖與固定複本執行兩筆行事曆取證。plan 只重算封存證據，不開啟 SDK。
    /// apply 明確固定原計畫 SHA，並在任何 SDK 寫入前由執行器先保存不可覆寫的原件。
    /// </summary>
    private static int RunG3CalendarSample(string command, string root, string organizationArtifacts, OrganizationDefinition target,
        OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output, TimeSpan? lockTimeout, CancellationToken ct)
    {
        if (target is not { Name: "goodshepherd20", Kind: "test" })
        {
            output.WriteLine("G3 calendar sampling requires the fixed test organization.");
            return 2;
        }
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        if (command == "plan")
        {
            var approval = G3CalendarSamplingExecution.ReadApproval(root, shared, ct);
            var selected = G3CalendarSamplingPlan.SelectOperations(approval.Original.MetadataPlan);
            var directory = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
            _ = SchemaFiles.WriteNew(directory, "g3-calendar-sampling-plan.json", new
            {
                approval.Original.MetadataPlan.OrganizationId, approval.Original.MetadataPlan.Sha256,
                approval.Original.SampleOperationId, approval.Original.HasCompletedWriteCheckpoint,
                Operations = new[] { selected.Table, selected.Column }
            });
            output.WriteLine("G3 calendar sample planned offline; operations=2.");
            return 0;
        }

        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
            out var remaining, purpose: "Phase11CalendarSampling");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var result = G3CalendarSamplingExecution.Run(root, organizationArtifacts, shared, lockTimeout ?? TimeSpan.FromMinutes(5),
            catalog, approval => G3SamplingSdk.OpenCalendar(connector, target, catalog, root, organizationArtifacts,
                approval.Original.MetadataPlan, approval.OriginalUi, deadline.Token), deadline.Token);
        var outputDirectory = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        _ = SchemaFiles.WriteNew(outputDirectory, "g3-calendar-sampling-readback.json", result);
        output.WriteLine("G3 calendar observation verified; checkpoint SHA-256=" + result.CheckpointSha256);
        return 0;
    }

    /// <summary>
    /// 限另一個受控窗口重播行事曆雙回執。確認原案數量、正式組織、方案和當輪 plan 後才可續作。
    /// 操作根保留規劃、套用前後證據，任何之前送出未結算的情況由引擎拒絕重送。
    /// </summary>
    private static int RunG3CalendarContinuation(string command, string root, string organizationArtifacts, string? planPath,
        string[] args, OrganizationDefinition target, OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output,
        TimeSpan? lockTimeout, CancellationToken ct)
    {
        var plan = planPath is null ? null : SchemaFiles.ReadPlan(planPath);
        if (plan is not null && (plan.Organization != target.Name || plan.Sha256 != args[Array.IndexOf(args, "--plan-sha256") + 1] ||
            plan.Sha256 != SchemaFiles.HashValue(plan with { Sha256 = "" }) || plan.Operations.Count != 366))
        {
            output.WriteLine("G3 calendar continuation requires its exact approved 366-operation plan.");
            return 2;
        }

        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow, out var remaining,
            purpose: "Phase11Continuation");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var token = deadline.Token;
        using var writeLock = G3SamplingExecution.Acquire(organizationArtifacts, shared, lockTimeout ?? TimeSpan.FromMinutes(5), token);
        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, token);
        var directory = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        var result = new SchemaDeploymentEngine(lease.Service, directory, TimeProvider.System, target, catalog)
            .RunG3CalendarContinuation(root, shared, plan, token);
        if (command == "plan")
        {
            _ = SchemaFiles.WriteNew(directory, "g3-calendar-continuation-plan.json", result);
            output.WriteLine("G3 calendar continuation plan verified; SHA-256=" + result.Sha256);
            return 0;
        }

        _ = SchemaFiles.WriteNew(directory, "g3-calendar-continuation-published.json", result);
        if (result.Operations.Count != 0 || result.Ui is not { Changes: 0 }) return 1;
        if (result.PendingKeys.Count != 0) return 3;
        output.WriteLine("G3 calendar continuation published and verified.");
        return 0;
    }

    /// <summary>
    /// 以本機同一份計畫的語意雜湊及固定組織核對首批。正式讀寫只用兩把鎖內的一個同步租約，
    /// 遇到中斷保留機器目錄的首次意圖供獨立讀回。已結束的 SDK 及鎖不會由回執持有。
    /// </summary>
    private static int RunFirstAdditions(string root, string organizationArtifacts, string planPath, string approvedHash,
        OrganizationDefinition target, OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output,
        TimeSpan? lockTimeout, bool survey, CancellationToken ct)
    {
        var plan = SchemaFiles.ReadPlan(planPath);
        if (plan.Organization != target.Name || plan.Sha256 != approvedHash ||
            plan.Sha256 != SchemaFiles.HashValue(plan with { Sha256 = "" }) || plan.Operations.Count != (survey ? 47 : 127))
        {
            output.WriteLine(survey ? "G5 survey apply requires the exact reviewed 47-operation plan." :
                "G4 platform apply requires the exact reviewed 127-operation plan.");
            return 2;
        }

        var definition = survey ? SchemaFiles.LoadG5ProductPhase(root) : SchemaFiles.LoadG4PlatformPhase(root, target.Name);
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
            out var remaining, purpose: survey ? "Phase13SurveyFirst" : "Phase12PlatformFirst");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var token = deadline.Token;
        using var writeLock = OrganizationWriteLock.Acquire(organizationArtifacts, lockTimeout ?? TimeSpan.FromMinutes(5), shared, token);
        var journal = Path.Combine(shared, survey ? G5SurveyRecovery.FirstJournal : "g4-phase12-platform-first-goodshepherd20");
        EnsureNoLinks(journal);
        if (File.Exists(Path.Combine(journal, "in-flight.json")))
            throw new InvalidDataException("A first-additions send marker already exists. Reconcile published metadata before any recovery.");

        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, token);
        var destination = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        var engine = new SchemaDeploymentEngine(lease.Service, destination, TimeProvider.System, target, catalog);
        var result = survey ? engine.ApplySurvey(plan, definition, token, journal)
            : engine.ApplyPlatform(plan, definition, token, journal);
        if (result.Operations.Count != 0 || result.Ui is not { Changes: 0 }) return 1;
        if (result.PendingKeys.Count != 0) return 3;
        output.WriteLine(survey ? "G5 survey first additions were published and verified." :
            "G4 platform first additions were published and verified.");
        return 0;
    }

    /// <summary>
    /// 續作沿機器鎖保護同一組織和明確用途。讀回、寫入、發布與最終投影只借一個 SDK 租約；
    /// 先處理原件及送出標記，再連線，任一失敗都由 using 反序歸還資源。原送出記錄保留。
    /// </summary>
    private static int RunSurveyRecovery(string root, string organizationArtifacts, string beforePath, string planPath,
        OrganizationDefinition target, OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output,
        TimeSpan? lockTimeout, CancellationToken ct)
    {
        var plan = SchemaFiles.ReadPlan(planPath);
        var definition = SchemaFiles.LoadG5ProductPhase(root);
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var approval = G5SurveyRecovery.ReadApproval(beforePath, plan, shared, definition, catalog, ct);
        var lockDirectory = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
            out var remaining, purpose: "Phase13SurveyResume");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var token = deadline.Token;
        using var writeLock = OrganizationWriteLock.Acquire(organizationArtifacts, lockTimeout ?? TimeSpan.FromMinutes(5), shared, token);
        var journal = Path.Combine(shared, G5SurveyRecovery.ResumeJournal);
        EnsureNoLinks(journal);
        if (File.Exists(Path.Combine(journal, "in-flight.json")))
            throw new InvalidDataException("A survey recovery send marker already exists. Reconcile before another write.");

        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, token);
        var destination = DeploymentCli.CreateOperationDirectory(organizationArtifacts);
        var engine = new SchemaDeploymentEngine(lease.Service, destination, TimeProvider.System, target, catalog);
        var result = engine.ApplySurveyRecovery(plan, definition, approval, journal, token);
        if (result.Operations.Count != 0 || result.Ui is not { Changes: 0 }) return 1;
        if (result.PendingKeys.Count != 0) return 3;
        output.WriteLine("G5 survey recovery additions were published and verified.");
        return 0;
    }

    /// <summary>只接受唯一組織與明確命令／選項組合。僅變更單合批可重複 --schema，其他重複或未知參數均在讀檔前拒絕。</summary>
    private static bool Parse(string[] args, string expectedOrganization, out string command, out List<string> schemas,
        out string? plan, out string? before, out string? published, out string? phase, out string? approvedHash)
    {
        command = args[0]; schemas = []; plan = null; before = null; published = null; phase = null; approvedHash = null;
        if (command is not ("plan" or "apply" or "verify" or "export-metadata" or "inspect-weekly-attendance-link" or "smoke" or "complete-created-audit")) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? organization = null;
        for (var index = 1; index < args.Length; index++)
        {
            var option = args[index];
            if (option is not ("--org" or "--schema" or "--plan" or "--before" or "--published" or "--phase" or "--plan-sha256")
                || (!seen.Add(option) && option != "--schema") || index + 1 >= args.Length
                || string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal)) return false;
            var value = args[++index];
            if (option == "--org") organization = value;
            else if (option == "--schema")
            {
                if (schemas.Count >= SchemaChangeOrderBatch.MaximumSources) return false;
                schemas.Add(value);
            }
            else if (option == "--published") published = value;
            else if (option == "--plan") plan = value;
            else if (option == "--before") before = value;
            else if (option == "--plan-sha256") approvedHash = value;
            else if (value is ChangeOrderBatchPhase or G1SecondBatch.Option or G1SecondBatch.TrialStageOption or G1BindingInvitePhase.Option or
                F12ReservationSchema.Option or
                G2KeyColumnPhase.Option or G2ProductPhase.Option or G3ProductPhase.Option or G3ProductPhase.ReadOnlyOption or
                G4ProductPhase.PlatformScope or G4ProductPhase.PlatformFirstOption or G4ProductPhase.LifecycleScope or G5ProductPhase.ReadOnlyOption or G5ProductPhase.FirstOption or G5SurveyRecovery.Option or
                G4ProductPhase.LifecyclePersistenceScope or G3VenueBookingChangeOrder.Scope or G3LeaveChangeOrder.Scope or CrA013CourseChangeOrder.Scope or SchemaAddOnlyScope.Option or R2C024WeeklyPathChangeOrder.Scope or R2C024WeeklyPersistenceChangeOrder.Scope or
                G3SamplingPhase or G3SamplingRecovery.Phase or G3CalendarSamplingExecution.Phase or G3CalendarContinuationPhase) phase = value;
            else return false;
        }
        if (!string.Equals(organization, expectedOrganization, StringComparison.Ordinal)) return false;
        if (phase == ChangeOrderBatchPhase)
            return expectedOrganization == "goodshepherd20" && schemas.Count > 0 &&
                (command == "plan" && plan is null && published is null && approvedHash is null ||
                 command == "verify" && plan is not null && before is not null && published is not null && approvedHash is null ||
                 (command is "apply" or "verify" && published is null ||
                  command == "complete-created-audit" && published is not null) && plan is not null && before is null &&
                    approvedHash is { Length: 64 } && approvedHash.All(char.IsAsciiHexDigitUpper));
        if (published is not null || schemas.Count > 1) return false;
        var schema = schemas.SingleOrDefault();
        if (phase is G4ProductPhase.PlatformFirstOption or G5ProductPhase.FirstOption)
            return expectedOrganization == "goodshepherd20" && schema is null && before is null && plan is not null &&
                command == "apply" && approvedHash is { Length: 64 } && approvedHash.All(char.IsAsciiHexDigitUpper);
        if (phase == G5SurveyRecovery.Option)
            return expectedOrganization == "goodshepherd20" && schema is null && before is not null && plan is not null &&
                command == "apply" && approvedHash == G5SurveyRecovery.RemainingSha256;
        if (phase == G3CalendarContinuationPhase)
            return expectedOrganization == "goodshepherd20" && schema is null && before is null &&
                (command == "plan" && plan is null && approvedHash is null || command == "apply" && plan is not null &&
                    approvedHash is { Length: 64 } && approvedHash.All(char.IsAsciiHexDigitUpper));
        if (phase == G3CalendarSamplingExecution.Phase)
            return expectedOrganization == "goodshepherd20" && schema is null && plan is null && before is null &&
                (command == "plan" && approvedHash is null || command == "apply" && approvedHash == G3CalendarSamplingExecution.ApprovalSha256);
        if (phase == G3SamplingRecovery.Phase)
            return expectedOrganization == "goodshepherd20" && schema is null && plan is null && before is null &&
                (command == "plan" && approvedHash is null ||
                 command == "apply" && approvedHash == G3SamplingRecovery.PlanSha256);
        if (phase == G3SamplingPhase)
            return expectedOrganization == "goodshepherd20" && schema is null && plan is not null && before is not null &&
                (command == "plan" && approvedHash is null ||
                 command == "apply" && approvedHash is { Length: 64 } && approvedHash.All(char.IsAsciiHexDigitUpper));
        if (approvedHash is not null) return false;
        if (phase == G4ProductPhase.LifecyclePersistenceScope)
            return expectedOrganization == "goodshepherd20" && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        if (phase == G3VenueBookingChangeOrder.Scope)
            return expectedOrganization == "goodshepherd20" && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        if (phase == G3LeaveChangeOrder.Scope)
            return expectedOrganization == "goodshepherd20" && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        if (phase == CrA013CourseChangeOrder.Scope)
            return expectedOrganization == CrA013CourseChangeOrder.Organization && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        if (phase == SchemaAddOnlyScope.Option)
            return (expectedOrganization is "goodshepherd20" or "construction" or "association") && schema is not null &&
                (command == "complete-created-audit" && expectedOrganization == "goodshepherd20" &&
                 plan is not null && before is not null ||
                 command == "plan" && plan is null ||
                 before is null && (command == "verify" && plan is null || command == "apply" && plan is not null));
        if (phase == R2C024WeeklyPathChangeOrder.Scope)
            return expectedOrganization == R2C024WeeklyPathChangeOrder.Organization && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        if (phase == R2C024WeeklyPersistenceChangeOrder.Scope)
            return expectedOrganization == R2C024WeeklyPersistenceChangeOrder.Organization && schema is null && before is null &&
                (command is "plan" or "verify" && plan is null || command == "apply" && plan is not null);
        // 父 Action 和保護路徑就緒前，F12 結構入口僅供固定複本的當次唯讀診斷。
        if (phase == F12ReservationSchema.Option)
            return expectedOrganization == F12ReservationSchema.Organization && schema is null && before is null && plan is null
                && command is "plan" or "verify";
        if (phase is not null)
        {
            var phaseOrganizationAllowed = phase == G4ProductPhase.PlatformScope
                ? G4ProductPhase.IsPlatformOrganization(expectedOrganization)
                : expectedOrganization == G2KeyColumnPhase.Organization;
            return phaseOrganizationAllowed && schema is null && before is null
                && (command is "plan" or "verify" && plan is null ||
                    phase is not (G3ProductPhase.ReadOnlyOption or G5ProductPhase.ReadOnlyOption) && command == "apply" && plan is not null);
        }
        if (command == "inspect-weekly-attendance-link")
            return expectedOrganization == "goodshepherd20" && seen.Count == 1 && schema is null && plan is null && before is null;
        var layered = expectedOrganization is "goodshepherd20" or "construction" or "association";
        if (layered && schema is not null) return false;
        return command switch
        {
            "export-metadata" => seen.Count == 1 && schema is null && plan is null && before is null,
            "plan" or "verify" => (layered ? seen.Count == 1 && schema is null : seen.Count == 2 && schema is not null)
                && plan is null && before is null,
            "smoke" => seen.Count == 2 && schema is not null && plan is null && before is null,
            "apply" => (layered ? seen.Count == 2 && schema is null : seen.Count == 3 && schema is not null)
                && plan is not null && before is null,
            "complete-created-audit" => seen.Count == 4 && schema is not null && plan is not null && before is not null,
            _ => false
        };
    }

    /// <summary>逐層拒絕既有link/junction，不只作字串containment；不存在的命令專屬目錄可由owner之後建立。</summary>
    internal static void EnsureNoLinks(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Schema paths must not traverse links.");
            current = Path.GetDirectoryName(current);
        }
    }
}
