/*
 * 檔案整體說明
 *
 * 例外診斷沿用單一命令的原始錯誤，匯出暫存回收失敗只補充數字代碼，不輸出路徑或資料。
 * 目的與定位：本檔是部署工具的共同命令入口，讓P0 Plugin註冊與P1結構操作共用既有connector、
 * 組織白名單、固定artifacts邊界、寫鎖及終端例外回報；P2 Channel命令在清單路由前分流。
 *
 * 主要功能與流程：先由catalog／ProductionGuard核定組織、旗標與正式寫入確認，再嚴格解析命令及檔案路徑；
 * 明確的 --schema、--phase、export-metadata 或 inspect-weekly-attendance-link 轉交 SchemaDeploymentCli，奉獻類別轉換交 OfferingMigrationCli。
 * seed-gs2 為 G3-0 固定 goodshepherd20／g301–g399 測試教會入口，借用共同組織鎖與 G3-0 環境鎖後才執行同教會只 Create 交易及鍵讀回。
 * export-gs2-solutions 只在固定測試複本封存兩個未受管理方案原件及同輪 Published 結構。
 * 固定 G3-0 事件的剩餘規劃及八表參照匯出使用唯讀路由。歷史規劃只讀本機，SDK 讀回由各命令獨占一次租約。
 * G4 的平台及好牧人生命週期選項各用明確的唯讀階段參數，組織範圍由結構路由驗證。
 * FS 的三個新產品組織以 plan／apply／verify --org 預設載入核定分層結構，不要求 Plugin DLL；
 * --include-g45 沿用 G3 清冊並追加八對教會步驟。--scope-g45 獨立處理頻道快照與匿名答案。
 * 兩者均需 --gs2-guards，互斥且限 goodshepherd20，套用沿用組織寫鎖、伺服器身分及只新增比對。
 * --venue-slot 僅允許 goodshepherd20 的場地鎖獨立組件規劃、只新增及讀回。
 * 同三個動詞可加唯一 --registration 選取既有 Plugin 流程，或以 --gs2-guards 選 G1 獨立守門組件。另加 --include-g3 僅允許好牧人測試組織規劃、套用或驗證教會守門增量。
 * 守門組件只限三個測試組織，規劃及套用都拒絕修改既有註冊。
 * G2 舊列補鍵只對 goodshepherd20 進行盤點，須有 --apply 才會持寫鎖與送出條件式更新。
 * goodshepherdback 的未帶 --schema 舊註冊命令保留原路由，避免新預設改變 1.5 行為。
 * UI 方案名稱另與固定產品組織配對，錯配在連線及取鎖前拒絕，不能藉合法方案跨產品匯入。
 * inventory 僅盤點精確 goodshepherd20 複本的管理 metadata 與伺服器聚合筆數，供 F0 分類使用；
 * inspect-application-key 只在同一測試複本讀 C-032 的案件關聯並輸出計數。
 * inspect-contact-bindings 核對相同測試複本與正式教會查閱，只輸出 CR-A-007 既有綁定計數。
 * inspect-f8-roles 只在同一複本盤點 C-038 的 F8 角色代碼與狀態計數。
 * inspect-f12-principals 限 goodshepherd20 唯讀盤點啟用主體及安全角色，輸出含身分資料的受限清冊。
 * inspect-f12-clock-authority 限 goodshepherd20 讀取唯一 F12 錨點列與建立／更新者識別，不驗證獨立 writer 權威。
 * grant-f12-minimal-role 僅在明確窗口內建立 F12 最小測試角色、指派固定兩個允許主體，並以 CallerId 驗證拒絕主體；失敗時精確回收本次資源。
 * rollback-f12-failed-role 僅回收已記錄的 2026-12-15 goodshepherd20 失敗嘗試三筆角色複本與唯一執行者關聯，須在獨立通知窗口使用並完成零殘留讀回。
 * plan-gs2-channel-slot-icons 唯讀計畫只涵蓋 C-016 固定測試複本及三個圖檔；apply-gs2-channel-slot-icons 持組織鎖重驗同一計畫，再進入獨立的定向發布。
 * 這兩條結構／資料遷移路徑均不需Plugin DLL，且各自嚴格驗證輸入、寫鎖與一次性SDK租約。
 * 奉獻轉換的--backup只對核准測試組織唯讀查詢必要舊欄，並以ID-only格式建立遷移前復原檔。
 * export-legacy 以有界唯讀查詢匯出安全 metadata 並回報啟用筆數，不需要清單或 DLL；
 * shadow 使用同一寫鎖及租約，只接受固定 Golden/Legacy 或 P7驗收情境路徑；strict reader先驗完整來源，再交影子 partial 核對實機身分、
 * 已部署映像與步驟，完成新程式影子執行、清理及安全報告。修訂 2 起 legacy switch
 * 僅保留解析與歷史程式，公開入口一律拒絕，不在任何組織執行舊程式。
 * 舊plan/apply/verify/export/rollback/smoke則載入固定registration manifest及必要Plugin PE，
 * 單組件委派DeploymentEngine；多組件由 partial 的文件路由完整交給DocumentDeploymentEngine，
 * 使用組織共用備份根及已 flush 的固定名稱索引，保留原P0公開語法與設定佔位安全驗證。
 * F3 完整來源先驗證再按組織選取 DLL：好牧人三組件，好管家／好學會只有平台，
 * 舊模組切換只讀舊兩組件；明確 --registration 的 verify 固定走註冊驗證，不誤入 Shadow 切換。
 * 舊註冊verify有metadata差異回1，只有秘密佔位尚未比對時回3，不因零操作假稱秘密或推播已驗證。
 * P7非診斷清單的verify依catalog.switchState或plan目標比對狀態與secure有無，明確說明不比秘密；
 * plan --switch-to與switch --plan走Switching分部，switch-log回復使用原字串與uncancelled清理。
 * smoke 將本次操作的 output.WriteLine 借給核心，只發布已驗證的唯一 PluginFileVersion 行；
 * 版本缺失或格式歧義回失敗，不輸出原始 trace，也不在靜態欄位保留版本或 writer。
 *
 * 擁有權與隔離：一次命令最多一個OrganizationLease，寫入命令另持本機同組織OS檔案鎖；
 * using先歸還client再釋放寫鎖。所有命令資料與輸出目錄均為本次操作，沒有跨命令SDK、
 * credential、request、Session或可變結果快取；secretReader僅在真正寫入設定瞬間解析。
 * 合成 shadow 測試另有 internal 接縫，只接受外部測試替身及 Temp 子樹，將共享鎖隔離在
 * 案例根的固定子目錄；正式 Run／RunWithInput／RunWithCatalog 永遠使用 ProgramData 共用鎖。
 * 接縫沒有命令列或環境變數開關，不能由產品呼叫端以 artifactRoot 隱式改變互斥邊界。
 *
 * 失敗與限制：正常caller取消回130且不通知；真正例外在lease已歸還後交注入的共用report，
 * seed與Live準備識別包裝會先還原原始內層例外供report分類；LIVE-PREP 固定碼只列有界識別，
 * 準備失敗不代表比較差異；摘要列出例外型別及最多四層SDK數字錯碼，seed fault 額外列出固定 alias、
 * logical entity 與 lookup alias，供定位建立順序；AggregateException 只走訪尋找 seed 脈絡，
 * 一般 aggregate 保持舊輸出。診斷失敗降級為固定訊息，不讀Message、欄位值、TraceText或設定本文。
 * parser／白名單與hash不代表實機寫入授權；VM隔離、備份、復原及本次明確操作範圍須另外證明。
 *
 * 維護驗證：保留DeploymentContractTests原62案與SmokePollingTests；修改路由須另跑SchemaCliTests，
 * 驗新模式不讀Plugin DLL、拒絕非法輸入、lease/drain、敏感輸出、取消、真共用診斷及並行寫鎖。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Shadow;
using SpeechMessage.Dynamics.Deployment.Live;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>
/// 以固定命令表執行一次佈署操作。此 parser 不回顯參數值、不接受密碼或任意輸出路徑；
/// 每個有效命令最多取得一個 OrganizationLease，並在同步或非同步結束時立即釋放。
/// </summary>
internal static partial class DeploymentCli
{
    private static readonly string[] ChurchDefaultsDiagnosticFields =
        { "new_defaultlanguage", "new_enabledlanguages", "new_timezone", "new_countrycode" };

    private const string OrganizationOption = "--org";
    private const string PlanOption = "--plan";
    private const string FromOption = "--from";
    private const string ScenarioOption = "--scenario";
    private const string SolutionOption = "--solution";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>整台電腦共用的 D365 組織鎖目錄；不以 repo 根或使用者輸入決定隔離邊界。</summary>
    internal static string GetSharedOrganizationLockDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "d365-locks");

    /// <summary>
    /// 解析並執行單一命令。輸出目錄固定位於 artifacts/d365，測試可注入獨立暫存根；
    /// connector 與共用錯誤回報皆為注入邊界，離線測試不會建立真實連線。
    /// </summary>
    /// <param name="args">命令列參數；不會記錄或回顯未知參數內容。</param>
    /// <param name="connector">每次 Connect 建立獨立服務的組織 connector。</param>
    /// <param name="output">安全摘要輸出 writer。</param>
    /// <param name="report">接收原始例外的共用診斷回報委派。</param>
    /// <param name="artifactRoot">僅供離線測試隔離輸出的根目錄；產品執行使用 repo 的 artifacts/d365。</param>
    /// <param name="secretReader">只在 apply 寫入設定時讀取 User Secrets 的委派；不保留或輸出秘密值。</param>
    /// <param name="writeLockTimeout">寫入命令等待同組織互斥鎖的上限；預設五分鐘。</param>
    /// <param name="cancellationToken">由命令呼叫端提供的取消訊號；正常取消不送例外告警。</param>
    /// <returns>成功為 0、caller 取消為 130，拒絕或失敗為其他非零值。</returns>
    public static int Run(
        string[] args,
        IOrganizationConnector connector,
        TextWriter output,
        Action<Exception> report,
        string? artifactRoot = null,
        Func<string, string>? secretReader = null,
        TimeSpan? writeLockTimeout = null,
        CancellationToken cancellationToken = default) =>
        RunWithInput(args, connector, output, report, null, artifactRoot, secretReader, writeLockTimeout, cancellationToken);

    /// <summary>注入純值catalog的單一關卡，位於所有分流前；只有正式寫入才開啟一次30秒stdin owner。</summary>
    internal static int RunWithCatalog(string[] args, OrganizationCatalog catalog, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, TextReader? secretInput, string? artifactRoot = null,
        Func<string, string>? secretReader = null, TimeSpan? writeLockTimeout = null, CancellationToken cancellationToken = default)
        => RunWithCatalogCore(args, catalog, connector, output, report, secretInput,
            GetSharedOrganizationLockDirectory(), artifactRoot, secretReader, writeLockTimeout, cancellationToken);

    /// <summary>
    /// 僅供友元測試組件以合成 connector 執行受限命令的隔離接縫，含 G3 唯讀規劃。保留相同授權、
    /// parser、共享鎖及 SDK 歸還流程。正式組件 connector 與 Temp 外根在任何副作用前拒絕。
    /// 這不是寫入授權：正式入口不呼叫此方法，也沒有可選取此方法的 CLI 或環境開關。
    /// </summary>
    /// <param name="args">當案受限命令參數。所有產品白名單、唯讀限制及拒絕規則照常套用。</param>
    /// <param name="connector">測試組件擁有的合成來源，不能使用正式組件 connector。</param>
    /// <param name="output">測試擁有的安全摘要 writer。</param>
    /// <param name="report">在鎖與 SDK 租約釋放後接收原始故障的測試回報。</param>
    /// <param name="artifactRoot">測試唯一擁有的 Temp 子目錄，不能是 Temp 本身或 link。</param>
    /// <param name="secretReader">當案合成值委派，本方法不保存或擁有。</param>
    /// <param name="writeLockTimeout">本案鎖等待上限，不因隔離而略過鎖或放寬逾時。</param>
    /// <param name="cancellationToken">caller 取消，固定參數列末端，正常取消仍回130。</param>
    /// <returns>原命令結束碼；不合法合成邊界回2且不取鎖、不 Connect。</returns>
    internal static int RunSynthetic(string[] args, IOrganizationConnector connector, TextWriter output,
        Action<Exception> report, string artifactRoot, Func<string, string>? secretReader = null,
        TimeSpan? writeLockTimeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactRoot);
        var supportedCommand = args.Length != 0 &&
            (args[0] is "shadow" or "switch" or Legacy.LegacyKeyBackfillCli.CommandName or ChannelSlotIconApplyCommand
                or Schema.SchemaDeploymentCli.G3ObservedRemainingCommand or Schema.SchemaDeploymentCli.G3CurrentObservedRemainingCommand
                or Schema.SchemaDeploymentCli.G3ApplyObservedRemainingCommand or Schema.SchemaDeploymentCli.G3WireReferencesCommand
                or Schema.G4WireReferenceCli.Command ||
             (args[0] is "plan" or "apply" or "verify" or "export" or "rollback" &&
              args.Contains("--gs2-guards", StringComparer.Ordinal)));
        if (!supportedCommand ||
            connector.GetType().Assembly == typeof(DeploymentCli).Assembly ||
            !Path.IsPathFullyQualified(artifactRoot) ||
            !IsContainedPath(Path.GetFullPath(Path.GetTempPath()), artifactRoot, out var fullRoot))
        {
            output.WriteLine("Synthetic shadow scope rejected.");
            return 2;
        }
        return RunWithCatalogCore(args, OrganizationCatalog.LoadDefault(), connector, output, report, null,
            Path.Combine(fullRoot, ".synthetic-shared-locks"), fullRoot, secretReader, writeLockTimeout, cancellationToken);
    }

    /// <summary>
    /// 正式與合成入口共用的唯一授權流程；共享鎖根僅由上層受控程式選取，沒有全域可變 override。
    /// stdin owner 在 finally 關閉，命令的 SDK 及鎖則在 RunAuthorized 返回前依原順序釋放。
    /// </summary>
    /// <param name="args">原命令候選，不回顯秘密或未驗參數。</param>
    /// <param name="catalog">本案權威組織白名單，仍由 ProductionGuard 驗證。</param>
    /// <param name="connector">借入的單案租約來源。</param>
    /// <param name="output">呼叫端擁有的安全輸出。</param>
    /// <param name="report">所有租約歸還後的原始例外回報。</param>
    /// <param name="secretInput">外層借用的 stdin；只有本層新開的 owner 會在 finally 關閉。</param>
    /// <param name="sharedLockDirectory">正式固定 ProgramData，合成限明確 Temp 接縫，不能由 args 覆寫。</param>
    /// <param name="artifactRoot">本案輸出根，本參數本身不改變正式鎖。</param>
    /// <param name="secretReader">原有逐次讀取設定委派，不快取實值。</param>
    /// <param name="writeLockTimeout">同組織有界等待，不取消或豁免互斥。</param>
    /// <param name="cancellationToken">caller 取消，取得及交付前持續遵守。</param>
    /// <returns>原有成功、拒絕、故障與正常取消結束碼。</returns>
    private static int RunWithCatalogCore(string[] args, OrganizationCatalog catalog, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, TextReader? secretInput, string sharedLockDirectory,
        string? artifactRoot = null, Func<string, string>? secretReader = null,
        TimeSpan? writeLockTimeout = null, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args.Length == 1 && args[0] is "--help" or "-h") { WriteUsage(output); return 0; }
        Channels.ChannelSecretInput? ownedInput = null;
        try
        {
            var selected = ProductionGuard.Inspect(args, catalog, cancellationToken);
            if (selected.Organization.Kind == "production" && ProductionGuard.IsWrite(args) && secretInput is null)
                ownedInput = Channels.ChannelSecretInput.Open(cancellationToken);
            var input = secretInput ?? ownedInput;
            var authorization = ProductionGuard.Authorize(args, catalog, input, cancellationToken);
            return RunAuthorized(authorization.Arguments, authorization.Organization, catalog, connector, output, report,
                input, sharedLockDirectory, artifactRoot, secretReader, writeLockTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { output.WriteLine("Command cancelled."); return 130; }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or TimeoutException)
        { output.WriteLine("Organization authorization rejected."); return 2; }
        finally { ownedInput?.Dispose(); }
    }

    /// <summary>
    /// 借入秘密輸入的命令入口。原八參數入口保留唯一 Run 簽章並委派此處；取消訊號保持最後一個參數，
    /// 不為新 Channel 指令改變既有呼叫的參數繫結。reader 的生命週期由程序組合根持有。
    /// </summary>
    /// <param name="args">原始命令列，parser 不回顯其值。</param>
    /// <param name="connector">每命令建立獨占租約的連線來源。</param>
    /// <param name="output">呼叫端擁有的安全摘要 writer。</param>
    /// <param name="report">資源釋放後接收原例外的共用入口。</param>
    /// <param name="secretInput">僅 Channel 寫入借用的標準輸入；不由本入口關閉。</param>
    /// <param name="artifactRoot">測試注入的獨立輸出根；產品使用固定 artifacts。</param>
    /// <param name="secretReader">程序擁有的 User Secrets 讀取委派。</param>
    /// <param name="writeLockTimeout">同組織寫鎖等待上限。</param>
    /// <param name="cancellationToken">呼叫端取消訊號，保持參數列末端。</param>
    /// <returns>成功 0、拒絕 2、故障 1、正常取消 130。</returns>
    internal static int RunWithInput(
        string[] args, IOrganizationConnector connector, TextWriter output, Action<Exception> report,
        TextReader? secretInput, string? artifactRoot = null, Func<string, string>? secretReader = null,
        TimeSpan? writeLockTimeout = null, CancellationToken cancellationToken = default) =>
        RunWithCatalog(args, OrganizationCatalog.LoadDefault(), connector, output, report, secretInput,
            artifactRoot, secretReader, writeLockTimeout, cancellationToken);

    /// <summary>只處理共同關卡已核定的參數，各分流仍嚴格驗自身選項；SDK租約先於寫鎖關閉。</summary>
    private static int RunAuthorized(
        string[] args,
        OrganizationDefinition target,
        OrganizationCatalog catalog,
        IOrganizationConnector connector,
        TextWriter output,
        Action<Exception> report,
        TextReader? secretInput,
        string sharedLockDirectory,
        string? artifactRoot = null,
        Func<string, string>? secretReader = null,
        TimeSpan? writeLockTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(report);

        if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
        {
            WriteUsage(output);
            return 0;
        }

        if (args[0] == Schema.Gs2SolutionBackupCli.Command)
            return Schema.Gs2SolutionBackupCli.Run(args, target, connector, output, report, artifactRoot, cancellationToken);

        if (args[0] == Schema.G4WireReferenceCli.Command)
            return Schema.G4WireReferenceCli.Run(args, target, connector, output, report, artifactRoot, cancellationToken);

        if (args[0] == Schema.SchemaDeploymentCli.G3WireReferencesCommand)
            return Schema.SchemaDeploymentCli.RunG3WireReferences(args, target, connector, output, report, artifactRoot, cancellationToken);

        if (args[0] == Schema.SchemaDeploymentCli.G3ObservedRemainingCommand)
            return Schema.SchemaDeploymentCli.RunG3ObservedRemaining(args, target, output, report, sharedLockDirectory,
                artifactRoot, cancellationToken);

        if (args[0] == Schema.SchemaDeploymentCli.G3CurrentObservedRemainingCommand)
            return Schema.SchemaDeploymentCli.RunG3CurrentObservedRemaining(args, target, connector, output, report,
                sharedLockDirectory, artifactRoot, cancellationToken);

        if (args[0] == Schema.SchemaDeploymentCli.G3ApplyObservedRemainingCommand)
            return Schema.SchemaDeploymentCli.RunG3ObservedRemainingApply(args, target, catalog, connector, output,
                report, sharedLockDirectory, artifactRoot, writeLockTimeout, cancellationToken);

        var guardRegistration = args.Contains("--gs2-guards", StringComparer.Ordinal);
        var guardModes = args.Where(value => value is "--include-g3" or "--venue-slot" or "--include-g45" or "--scope-g45").ToArray();
        if (guardModes.Length != 0 && (!guardRegistration || target.Name != "goodshepherd20" ||
            args[0] is not ("plan" or "apply" or "verify") || guardModes.Length != 1))
        {
            output.WriteLine("Select one goodshepherd20 guard mode for plan, apply or verify.");
            return 2;
        }
        var guardMode = guardModes.SingleOrDefault();
        if (guardRegistration)
        {
            if (!RegistrationManifestLoader.IsAssemblyAllowed(RegistrationManifestLoader.GuardAssemblyName, target.Name)
                || target.Kind != "test" || args[0] is not ("plan" or "apply" or "verify" or "export" or "rollback")
                || args.Count(value => value == "--gs2-guards") != 1
                || args.Any(value => value is "--registration" or "--schema" or "--phase" or "--switch-to" or "--plan-sha256")
                || args[0] == "verify" && args.Contains("--plan", StringComparer.Ordinal))
            {
                output.WriteLine("GS2 guard registration mode arguments are invalid.");
                return 2;
            }

            args = args.Where(value => value != "--gs2-guards" && value != guardMode).ToArray();
        }

        var registrationMode = args.Contains("--registration", StringComparer.Ordinal);
        if (registrationMode)
        {
            if (args[0] is not ("plan" or "apply" or "verify")
                || args.Count(value => value == "--registration") != 1
                || args.Any(value => value is "--schema" or "--phase" or "--switch-to" or "--plan-sha256"))
            {
                output.WriteLine("Registration mode arguments are invalid or conflict with schema mode.");
                return 2;
            }
            args = args.Where(value => value != "--registration").ToArray();
        }

        // 新命令先交專屬 parser；不能把 --schema 等未知參數誤導向其他部署路由。
        if (args[0] is "protect-token" or "assign-channel")
            return Channels.ChannelProvisioningCli.Run(args, target, connector, output, report,
                secretInput, artifactRoot, secretReader, writeLockTimeout, cancellationToken);

        if (args[0] is "live-check" or "observe" or "church-defaults" or "workflow-shape")
            return RunLiveCommands(args, target, catalog, connector, output, report, artifactRoot, secretReader, writeLockTimeout, cancellationToken);

        if (args[0] == "migrate-offering-categories")
            return Offerings.OfferingMigrationCli.Run(args, target, connector, output, report,
                artifactRoot, writeLockTimeout, cancellationToken);

        if (args[0] is Seed.Gs2SeedDeployment.CommandName or Seed.Gs2SeedDeployment.InspectCommandName)
            return Seed.Gs2SeedDeployment.Run(args, target, connector, output, report, sharedLockDirectory,
                artifactRoot, writeLockTimeout, cancellationToken);

        if (args[0] == Legacy.LegacyKeyBackfillCli.CommandName)
            return Legacy.LegacyKeyBackfillCli.Run(args, target, connector, output, report,
                sharedLockDirectory, artifactRoot, writeLockTimeout, cancellationToken);

        if (args[0] == "quiesce")
            return RunQuiesce(args, target, connector, output, report, artifactRoot, writeLockTimeout, cancellationToken);

        if (args[0] == Schema.ApplicationKeyReadiness.Command)
            return RunApplicationKeyInspection(args, target, connector, output, report, cancellationToken);

        if (args[0] == ContactBindingInventoryCommand)
            return RunContactBindingInventory(args, target, connector, output, report, cancellationToken);

        if (args[0] == ChannelSlotIconApplyCommand)
            return RunChannelSlotIconApply(args, target, connector, output, report, artifactRoot,
                sharedLockDirectory, writeLockTimeout, cancellationToken);

        if (args[0] is ChannelSlotIconPlanCommand or ChannelSlotIconVerifyCommand)
            return RunChannelSlotIconPlan(args, target, connector, output, report, artifactRoot, cancellationToken);

        if (args[0] == F8RoleInventoryCommand)
            return RunF8RoleInventory(args, target, connector, output, report, cancellationToken);

        // F12 唯讀盤點命令各自固定複本與資料範圍，拒絕額外旗標及非 goodshepherd20 目標。
        if (args[0] == F12ClockAuthorityInventoryCommand)
            return RunF12ClockAuthorityInventory(args, target, connector, output, report, cancellationToken);

        if (args[0] == F12PrincipalInventoryCommand)
            return RunF12PrincipalInventory(args, target, connector, output, report, cancellationToken);

        if (args[0] == F12MinimalRoleGrantCommand)
            return RunF12MinimalRoleGrant(args, target, connector, output, report, cancellationToken);

        if (args[0] == F12FailedRoleCleanupCommand)
            return RunF12FailedRoleCleanup(args, target, connector, output, report, cancellationToken);

        if (args[0] == "inventory")
            return RunCloneInventory(args, target, connector, output, report, artifactRoot, cancellationToken);

        // P1結構命令不需要Plugin DLL；包含明確schema、metadata匯出與週報關聯唯讀讀回，舊P0語法與安全邊界保留。
        if (args[0] is "export-metadata" or "inspect-weekly-attendance-link" || Array.IndexOf(args, "--schema") >= 0 || Array.IndexOf(args, "--phase") >= 0 ||
            args[0] is "plan" or "apply" or "verify" &&
                target.Name is "goodshepherd20" or "construction" or "association" && !registrationMode && !guardRegistration)
            return Schema.SchemaDeploymentCli.Run(args, target, catalog, connector, output, report, artifactRoot, writeLockTimeout, cancellationToken);

        if (!TryParse(args, out var command))
        {
            output.WriteLine("Arguments are invalid or not supported.");
            return 2;
        }

        if (command.Name == "gs2-fs-publish" && (target.Kind != "test" || target.Name != "goodshepherd20"))
        {
            output.WriteLine("The FS publication target is not allowlisted.");
            return 2;
        }

        if (command.Name is "ui-export" or "ui-import"
            && !IsUiSolutionAllowedForOrganization(target.Name, command.Solution!))
        {
            output.WriteLine("UI solution does not belong to the selected organization.");
            return 2;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Command cancelled.");
            return 130;
        }

        var repositoryRoot = FindRepositoryRoot();
        var effectiveArtifactRoot = Path.GetFullPath(artifactRoot ??
            Path.Combine(repositoryRoot, "artifacts", "d365"));
        var organizationArtifactRoot = Path.GetFullPath(Path.Combine(effectiveArtifactRoot, target.Name));
        try
        {
            IReadOnlyList<Shadow.ShadowFileCase>? shadowCases = null;
            var legacyOnly = command.Name == "switch" && command.Target == "legacy";
            if (command.Name == "shadow" || legacyOnly)
            {
                var scenarioRoot = legacyOnly ? Path.Combine(repositoryRoot,
                    "SpeechMessageProducts.GoodShepherd.Core.Tests", "Golden", "Legacy", command.Module!) : command.ScenarioRoot!;
                if (!IsShadowScenarioRoot(repositoryRoot, command.Module!, scenarioRoot))
                {
                    output.WriteLine("Scenario root must be the fixed module golden directory.");
                    return 2;
                }
                var acceptanceRoot = Path.GetFullPath(Path.Combine(repositoryRoot, Live.LiveText.Get("AcceptanceFolder"), Live.LiveText.Get("ScenarioFolder"), command.Module!));
                shadowCases = string.Equals(Path.GetFullPath(scenarioRoot), acceptanceRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    ? Shadow.ShadowScenarioFiles.LoadLive(repositoryRoot, command.Module!, true)
                    : Shadow.ShadowScenarioFiles.Load(repositoryRoot, command.Module!);
            }
            if (command.InputPath is not null)
            {
                if (!IsContainedPath(organizationArtifactRoot, command.InputPath, out var fullInputPath))
                {
                    output.WriteLine("Plan/export path must be inside this organization's artifacts directory.");
                    return 2;
                }

                command = command with { InputPath = fullInputPath };
            }

            using var writeLock = command.Name is "apply" or "rollback" or "smoke" or "switch" or "shadow" or "ui-import" or "gs2-fs-publish"
                ? OrganizationWriteLock.Acquire(
                    organizationArtifactRoot,
                    writeLockTimeout ?? TimeSpan.FromMinutes(5),
                    sharedLockDirectory,
                    cancellationToken)
                : null;
            cancellationToken.ThrowIfCancellationRequested();
            using var lease = connector.Connect(command.Organization);
            ProductionGuard.VerifyServer(lease.Service, target, cancellationToken);
            if (command.Name == "gs2-fs-publish")
            {
                UiSolutionDeployment.PublishGs2ChannelFormatting(lease.Service, output, cancellationToken);
                return 0;
            }
            if (command.Name == "ui-export")
            {
                UiSolutionDeployment.Export(lease.Service, repositoryRoot, command.Solution!, cancellationToken);
                output.WriteLine("UI solution export completed.");
                return 0;
            }
            if (command.Name == "ui-import")
            {
                UiSolutionDeployment.Import(lease.Service, command.InputPath!, command.Solution!, cancellationToken);
                output.WriteLine("UI solution import and publish completed.");
                return 0;
            }
            if (command.Name == "export-legacy")
                return ExportLegacy(lease.Service, organizationArtifactRoot, output, target.Kind == "production", cancellationToken);
            var operationRoot = CreateOperationDirectory(organizationArtifactRoot);
            if (command.Name == "shadow" || legacyOnly)
                return RunShadow(command, shadowCases!, repositoryRoot, operationRoot,
                    lease.Service, output, secretReader, cancellationToken, legacyOnly);
            if (command.SwitchTargetState is not null || command.PlanSha256 is not null ||
                !registrationMode && !guardRegistration && command.Name == "verify" && (command.InputPath is not null || RegistrationManifestLoader.LoadForOrganization(repositoryRoot, command.Organization).Assemblies.Any(assembly => assembly.Steps.Any(step => step.Module is not ("diagnostics" or "platform")))) ||
                command.Name == "rollback" && Path.GetFileName(command.InputPath) == "switch-log.json")
                return RunSwitchPlan(command, target, catalog, repositoryRoot, organizationArtifactRoot,
                    operationRoot, lease.Service, output, secretReader, cancellationToken);
            if (command.Name == "switch")
            {
                var document = RegistrationManifestLoader.LoadForOrganization(repositoryRoot, command.Organization, legacyOnly: true);
                var switchEngine = new DeploymentEngine(lease.Service, operationRoot, TimeProvider.System,
                    name => ResolveRequiredSecret(command.Organization, name, secretReader), catalog);
                switchEngine.SwitchModule(document, command.Organization, command.Module!, command.Target!,
                    () => LegacyRegistrationExporter.Export(lease.Service, cancellationToken: cancellationToken),
                    cancellationToken: cancellationToken);
                output.WriteLine("Module switch completed.");
                return 0;
            }
            var registration = guardRegistration
                ? new RegistrationDocument
                {
                    Assemblies = [guardMode switch
                    {
                        "--venue-slot" => RegistrationManifestLoader.LoadVenueSlotGuard(command.Organization),
                        "--scope-g45" => RegistrationManifestLoader.LoadG45ScopeGuards(command.Organization),
                        "--include-g45" => RegistrationManifestLoader.LoadG45TenantGuards(repositoryRoot, command.Organization),
                        "--include-g3" => RegistrationManifestLoader.LoadG3TenantGuards(repositoryRoot, command.Organization),
                        _ => RegistrationManifestLoader.LoadTenantGuards(repositoryRoot, command.Organization)
                    }]
                }
                : RegistrationManifestLoader.LoadForOrganization(repositoryRoot, command.Organization);
            if (registration.Assemblies.Count > 1 && command.Name != "smoke")
                return RunDocument(command, registration, repositoryRoot, organizationArtifactRoot,
                    operationRoot, lease.Service, output, secretReader, catalog);
            // smoke 的核心只處理固定診斷情境，不消費清單中的組件，也不讀 DLL。
            var manifest = registration.Assemblies[0];
            var assemblyPath = Path.Combine(repositoryRoot, "artifacts", "plugins", manifest.AssemblyName + ".dll");
            var engine = new DeploymentEngine(lease.Service, operationRoot, TimeProvider.System,
                name => ResolveRequiredSecret(command.Organization, name, secretReader), catalog);

            switch (command.Name)
            {
                case "plan":
                {
                    var image = AssemblyCatalog.Read(assemblyPath, manifest);
                    var plan = engine.Plan(manifest, image, command.Organization);
                    if (guardRegistration) DeploymentEngine.ValidateGuardAddOnly(plan);
                    WritePlan(operationRoot, plan);
                    output.WriteLine("Plan created.");
                    if (plan.SecretPlaceholders.Count != 0)
                    {
                        output.WriteLine("Secret values are not compared. This is not a secret-rotation plan.");
                    }

                    return 0;
                }
                case "apply":
                {
                    var inputPath = command.InputPath!;
                    var plan = ReadPlan(inputPath, organizationArtifactRoot);
                    if (plan.Organization != command.Organization)
                        throw new InvalidDataException("計畫組織與命令不一致。");
                    var image = AssemblyCatalog.Read(assemblyPath, manifest);
                    var export = engine.Apply(plan, manifest, image);
                    output.WriteLine("Plan applied. Current state export: " + Path.GetFileName(export));
                    return 0;
                }
                case "verify":
                {
                    var image = AssemblyCatalog.Read(assemblyPath, manifest);
                    var plan = engine.Plan(manifest, image, command.Organization);
                    return WriteVerificationResult(plan, output);
                }
                case "export":
                {
                    var path = Path.Combine(operationRoot, "export.json");
                    engine.WriteExport(command.Organization, path, manifest.AssemblyName);
                    output.WriteLine("Metadata export created.");
                    return 0;
                }
                case "rollback":
                    engine.Rollback(command.InputPath!, manifest, command.Organization);
                    output.WriteLine("Rollback completed.");
                    return 0;
                case "smoke":
                {
                    var succeeded = engine.SmokeAsync(command.Scenario!, output.WriteLine, cancellationToken)
                        .GetAwaiter().GetResult();
                    output.WriteLine(succeeded ? "Smoke scenario passed." : "Smoke scenario failed.");
                    return succeeded ? 0 : 1;
                }
                default:
                    output.WriteLine("Command is not supported.");
                    return 2;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Command cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try
            {
                report(ExceptionForReporting(exception));
            }
            catch
            {
                WriteFixedError(output);
            }

            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine("Command failed (" + ExceptionForReporting(exception).GetType().Name + "). Sensitive details are not shown.");
            return 1;
        }
    }

    /// <summary>
    /// 完整讀取安全 metadata 後才建立固定位置的唯一匯出檔；不讀 manifest、DLL 或秘密。
    /// 檔案以 CreateNew 防止覆寫，串流由本方法釋放；只有寫檔完整成功才輸出筆數。
    /// 仍有啟用中的舊步驟或流程即回傳非零，絕不從唯讀入口自行停用。
    /// </summary>
    /// <param name="service">本命令 lease 借出的 SDK，生命週期由外層 using 管理。</param>
    /// <param name="organizationRoot">已核定組織的 artifacts 目錄。</param>
    /// <param name="output">呼叫端擁有的摘要 writer，不輸出名稱、XAML 或設定。</param>
    /// <param name="production">正式唯讀盤點列出啟用數但不停止；測試保留舊停止契約。</param>
    /// <param name="cancellationToken">呼叫端取消，在 SDK 查詢及發布前檢查。</param>
    /// <returns>零表示無啟用舊註冊；一表示必須停止回報。</returns>
    private static int ExportLegacy(IOrganizationService service, string organizationRoot, TextWriter output, bool production,
        CancellationToken cancellationToken)
    {
        var snapshot = LegacyRegistrationExporter.Export(service, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(organizationRoot);
        var filename = "legacy-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) +
            "-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".json";
        var path = Path.Combine(organizationRoot, filename);
        var created = false;
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            JsonSerializer.Serialize(stream, snapshot, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            // 不發布部分盤點；本方法只刪除本次命名且已建立的單檔，並保留原始寫入失敗。
            if (created) { try { File.Delete(path); } catch { } }
            throw;
        }
        output.WriteLine("Enabled legacy steps: " + snapshot.EnabledStepCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("Enabled legacy workflows: " + snapshot.EnabledWorkflowCount.ToString(CultureInfo.InvariantCulture));
        var enabled = snapshot.EnabledStepCount != 0 || snapshot.EnabledWorkflowCount != 0;
        output.WriteLine(enabled && !production ? "Enabled legacy registrations found. Stop and report before continuing." : "Legacy metadata export created.");
        return enabled && !production ? 1 : 0;
    }

    /// <summary>
    /// 原例外交給共用回報入口後，僅補充 SDK fault 的數字碼；不讀取任何訊息、Reason、
    /// TraceText、ErrorDetails 或 Data。最多迭代四個節點，循環鏈也會停止，不跨命令保留 fault。
    /// 此補充輸出失敗不覆蓋原例外、不遞迴回報，也不改變命令的失敗結果或既有資源釋放順序。
    /// </summary>
    /// <param name="exception">已交給共用回報入口的原始例外；只辨識 SDK 的強型別 fault。</param>
    /// <param name="output">由呼叫端持有的摘要 writer，本方法不取得其所有權。</param>
    private static void WriteDataverseFaultCodes(Exception exception, TextWriter output)
    {
        var fault = exception is ShadowSeedCreateException seedFailure
            ? seedFailure.InnerException as FaultException<OrganizationServiceFault>
            : exception as FaultException<OrganizationServiceFault>;
        if (fault is null)
        {
            return;
        }

        try
        {
            var current = fault.Detail;
            for (var index = 0; index < 4 && current is not null; index++)
            {
                // 在 Int32 本身格式化，負數保持八位而不因提升成 Int64 產生符號延伸。
                output.WriteLine("Dataverse fault code[" + index.ToString(CultureInfo.InvariantCulture) +
                    "]: 0x" + current.ErrorCode.ToString("X8", CultureInfo.InvariantCulture));
                current = current.InnerFault;
            }
        }
        catch
        {
            // 原始失敗已先上報；補充診斷不可另起告警或中斷既有固定失敗摘要。
        }
    }

    /// <summary>
    /// 只輸出有限 SDK 數字碼、匯出／暫存清理 HRESULT 與 seed 安全識別，
    /// 不展開原始例外本文或本機路徑，輸出錯誤也不取代原命令失敗。
    /// </summary>
    /// <param name="exception">命令失敗的原始或 seed 識別例外。</param>
    /// <param name="output">CLI 命令 owner 持有的摘要 writer。</param>
    internal static void WriteSupplementalFailureDiagnostics(Exception exception, TextWriter output)
    {
        try
        {
            if (exception is FaultException<OrganizationServiceFault>)
            {
                WriteDataverseFaultCodes(exception, output);
                return;
            }

            const int maximumExceptions = 16;
            var pending = new Stack<Exception>();
            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            pending.Push(exception);
            for (var inspected = 0; pending.Count != 0 && inspected < maximumExceptions; inspected++)
            {
                var current = pending.Pop();
                if (!visited.Add(current))
                {
                    continue;
                }

                if (current.Data[DeploymentEngine.ExportTemporaryCleanupFailureKey] is Exception cleanupFailure)
                {
                    output.WriteLine(
                        $"Export failed (HRESULT 0x{current.HResult:X8}). Export temporary cleanup failed (HRESULT 0x{cleanupFailure.HResult:X8}).");
                }

                if (current is LivePreparationFailure preparation)
                {
                    output.WriteLine(preparation.SafeSummary);
                    if (preparation.InnerException is not null) pending.Push(preparation.InnerException);
                    continue;
                }

                if (current is LiveCheckFailure liveCheckFailure)
                {
                    output.WriteLine(liveCheckFailure.SafeSummary);
                    if (liveCheckFailure.InnerException is not null)
                        WriteDataverseFaultCodes(liveCheckFailure.InnerException, output);
                    continue;
                }

                if (current is ChurchDefaultsApplyFailure defaultsFailure)
                {
                    output.WriteLine("Church defaults apply context: entity=account; statecode=" +
                        (defaultsFailure.StateCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown") +
                        "; " + string.Join("; ", ChurchDefaultsDiagnosticFields.Select(field => field + ":IsValidForUpdate=" +
                            (defaultsFailure.UpdateValidity.TryGetValue(field, out var valid)
                                ? valid?.ToString().ToLowerInvariant() ?? "unknown"
                                : "unknown"))));
                    if (defaultsFailure.InnerException is not null) pending.Push(defaultsFailure.InnerException);
                    continue;
                }

                if (current is ShadowSeedCreateException seedFailure)
                {
                    output.WriteLine(seedFailure.SafeSummary);
                    WriteDataverseFaultCodes(seedFailure, output);
                    continue;
                }

                // Aggregate cleanup/runner failures can retain a direct Dataverse fault
                // without a seed wrapper.  Emit only bounded numeric fault codes so the
                // stage remains diagnosable without exposing SDK messages or record data.
                if (current is FaultException<OrganizationServiceFault>)
                {
                    WriteDataverseFaultCodes(current, output);
                    continue;
                }

                if (current is AggregateException aggregate)
                {
                    foreach (var inner in aggregate.InnerExceptions.Take(maximumExceptions).Reverse())
                    {
                        pending.Push(inner);
                    }
                }
                else if (current.InnerException is not null)
                {
                    pending.Push(current.InnerException);
                }
            }
        }
        catch
        {
            try { WriteFixedError(output); } catch { }
        }
    }

    /// <summary>
    /// 避免 seed／Live準備脈絡包裝改變共用 reporter 對原始 SDK 例外的型別分類。AggregateException 維持原物件；
    /// 目前共用 reporter 只記錄最外層型別、HResult 與堆疊符號，不依賴內層例外做分類。
    /// </summary>
    /// <param name="exception">CLI 捕捉的單一例外或 aggregate。</param>
    /// <returns>直接 seed／Live準備包裝的原始例外；其他情況保留原始捕捉物件。</returns>
    internal static Exception ExceptionForReporting(Exception exception)
    {
        // 只拆已知識別包裝，不展開 Aggregate，原故障與清理失敗的共同身分保持不變。
        for (var depth = 0; depth < 16 && exception is ShadowSeedCreateException or LivePreparationFailure or LiveCheckFailure or ChurchDefaultsApplyFailure &&
            exception.InnerException is not null; depth++) exception = exception.InnerException;
        return exception;
    }

    /// <summary>
    /// 將規劃結果轉成 verify 的固定輸出與程序結束碼；純輸出步驟不持有服務、秘密或可變跨命令狀態。
    /// 與 CLI 共用同一實作，離線測試可以直接用記憶體組織的實際計畫檢查輸出契約。
    /// </summary>
    /// <param name="plan">本次命令的不可變計畫，不含秘密實值。</param>
    /// <param name="output">由呼叫端持有並釋放的固定摘要 writer。</param>
    /// <returns>公開設定一致且沒有秘密佔位時為 0；metadata 有差異為 1；秘密未比對而不能完整驗證為 3。</returns>
    internal static int WriteVerificationResult(DeploymentPlan plan, TextWriter output) =>
        WriteVerificationStatus(plan.Operations.Count != 0 ? 1 : plan.SecretPlaceholders.Count != 0 ? 3 : 0, output);

    /// <summary>單組件與完整文件共用固定安全文字，不因組件數改變零／一／三的公開驗證語意。</summary>
    private static int WriteVerificationStatus(int status, TextWriter output)
    {
        if (status == 1)
        {
            output.WriteLine("Deployment state differs from the registration manifest.");
            return 1;
        }

        if (status == 3)
        {
            // 不為了取得綠燈讀取 secrets，也不能把部分驗證冒充完整一致；此為預期未完成，不送例外告警。
            output.WriteLine("Non-secret metadata matches. Secret values were not compared; verification is incomplete (exit 3).");
            output.WriteLine("This is not a secret-rotation plan. Validate test delivery separately; secret changes are not detected or applied by this plan.");
            return 3;
        }

        output.WriteLine("Deployment state matches the registration manifest.");
        return 0;
    }

    /// <summary>解析唯一命令、允許選項與其值；未知參數的實際內容不會進入回應。</summary>
    /// <param name="args">原始命令列參數。</param>
    /// <param name="command">驗證後固定命令資料。</param>
    /// <returns>語法、值及命令互斥條件皆正確時為 true。</returns>
    private static bool TryParse(string[] args, out ParsedCommand command)
    {
        command = default;
        var name = args[0];
        if (name is not ("plan" or "apply" or "verify" or "export" or "export-legacy" or "rollback" or "smoke" or "switch" or "shadow" or "ui-export" or "ui-import" or "gs2-fs-publish"))
        {
            return false;
        }

        string? organization = null;
        string? inputPath = null;
        string? scenario = null;
        string? solution = null;
        string? module = null;
        string? target = null;
        string? scenarioRoot = null;
        string? switchTargetState = null;
        string? planSha256 = null;
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (var index = 1; index < args.Length; index++)
        {
            var option = args[index];
            if (option is not ("--org" or "--plan" or "--from" or "--scenario" or "--solution" or "--module" or "--to" or "--scenario-root" or "--switch-to" or "--plan-sha256") ||
                !seen.Add(option) ||
                index + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[index + 1]) ||
                args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return false;
            }

            var value = args[++index];
            switch (option)
            {
                case OrganizationOption:
                    organization = value;
                    break;
                case PlanOption:
                    inputPath = value;
                    break;
                case FromOption:
                    inputPath = value;
                    break;
                case ScenarioOption:
                    scenario = value;
                    break;
                case SolutionOption:
                    solution = value;
                    break;
                case "--module": module = value; break;
                case "--to": target = value; break;
                case "--scenario-root": scenarioRoot = value; break;
                case "--switch-to": switchTargetState = value; break;
                case "--plan-sha256": planSha256 = value; break;
            }
        }

        if (name is not ("switch" or "shadow") && module is not null ||
            name != "switch" && target is not null ||
            name != "shadow" && scenarioRoot is not null ||
            name is not ("ui-export" or "ui-import") && solution is not null ||
            solution is not null && !UiSolutionArchive.IsAllowedSolutionName(solution)) return false;
        if (switchTargetState is not null && (name != "plan" || switchTargetState is not ("off" or "shadow" or "live")) ||
            planSha256 is not null && (name != "switch" || planSha256.Length != 64 || !planSha256.All(char.IsAsciiHexDigit))) return false;
        var valid = name switch
        {
            "plan" => organization is not null && scenario is null && inputPath is null &&
                (seen.Count == 1 || switchTargetState is not null && HasExactlyTwoOptions(seen, OrganizationOption, "--switch-to")),
            "verify" => organization is not null && scenario is null &&
                (seen.Count == 1 || inputPath is not null && HasExactlyTwoOptions(seen, OrganizationOption, PlanOption)),
            "export" or "export-legacy" or "gs2-fs-publish" => organization is not null && inputPath is null && scenario is null && solution is null && seen.Count == 1,
            "ui-export" => organization is not null && inputPath is null && scenario is null && solution is not null &&
                seen.Count == 2 && seen.Contains(SolutionOption),
            "ui-import" => organization is not null && inputPath is not null && scenario is null && solution is not null &&
                seen.Count == 3 && seen.Contains(FromOption) && seen.Contains(SolutionOption),
            "apply" => organization is not null && HasExactlyTwoOptions(seen, OrganizationOption, PlanOption) && inputPath is not null && scenario is null,
            "rollback" => organization is not null && HasExactlyTwoOptions(seen, OrganizationOption, FromOption) && inputPath is not null && scenario is null,
            "switch" => organization is not null &&
                (module is not null && target is "enabled" or "legacy" or "off" &&
                    seen.Count == 3 && seen.Contains(OrganizationOption) && seen.Contains("--module") && seen.Contains("--to") ||
                 inputPath is not null && planSha256 is not null && seen.Count == 3 && seen.Contains(OrganizationOption) && seen.Contains(PlanOption) && seen.Contains("--plan-sha256")),
            "shadow" => organization is not null && module is not null && scenarioRoot is not null &&
                seen.Count == 3 && seen.Contains(OrganizationOption) && seen.Contains("--module") && seen.Contains("--scenario-root"),
            "smoke" => organization is not null && HasExactlyTwoOptions(seen, OrganizationOption, ScenarioOption) && scenario is not null && inputPath is null,
            _ => false
        };
        if (!valid)
        {
            return false;
        }

        command = new ParsedCommand(name, organization!, inputPath, scenario)
        {
            Solution = solution,
            Module = module,
            Target = target,
            ScenarioRoot = scenarioRoot,
            SwitchTargetState = switchTargetState,
            PlanSha256 = planSha256
        };
        return true;
    }

    /// <summary>
    /// UI 名稱白名單不授予跨產品權限；平台方案只用於三個核定新組織，
    /// 舊方案維持舊組織，其餘產品方案各只允許自己的精確組織名稱。
    /// 純值判斷不連線、不存狀態，未知組織或方案一律拒絕。
    /// </summary>
    private static bool IsUiSolutionAllowedForOrganization(string organization, string solution) =>
        solution switch
        {
            "SpeechMessageUi" => organization == "goodshepherdback",
            "SpeechMessagePlatformUi" => organization is "goodshepherd20" or "construction" or "association",
            "GoodShepherd2Ui" => organization == "goodshepherd20",
            "GoodButlerUi" => organization == "construction",
            "GoodGuildUi" => organization == "association",
            _ => false
        };

    /// <summary>以固定選項常值驗證集合，避免建立每次解析都配置的暫存陣列。</summary>
    /// <param name="seen">本次命令已出現的選項集合。</param>
    /// <param name="first">命令所需的第一個選項。</param>
    /// <param name="second">命令所需的第二個選項。</param>
    /// <returns>集合恰好包含兩個預期選項時為 true。</returns>
    private static bool HasExactlyTwoOptions(System.Collections.Generic.HashSet<string> seen, string first, string second) =>
        seen.Count == 2 && seen.Contains(first) && seen.Contains(second);

    /// <summary>確認輸入 plan/export 完整位於指定組織的 artifacts 子樹；拒絕路徑穿越與現存祖先 link／junction。</summary>
    /// <param name="root">本組織輸出根。</param>
    /// <param name="path">命令列輸入的檔案位置。</param>
    /// <param name="fullPath">正規化後的絕對位置。</param>
    /// <returns>正規化路徑是根目錄內的檔案時為 true。</returns>
    internal static bool IsContainedPath(string root, string path, out string fullPath)
    {
        fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, fullPath);
        var contained = !Path.IsPathRooted(relative) &&
            !string.Equals(relative, ".", StringComparison.Ordinal) &&
            !relative.Equals("..", StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        if (!contained) return false;
        for (var current = fullPath; current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    /// <summary>建立唯一 UTC 操作目錄；同時執行的命令取得不同目錄且不互相覆寫。</summary>
    /// <param name="organizationRoot">白名單組織的 artifacts 根目錄。</param>
    /// <returns>此命令獨占的輸出目錄。</returns>
    internal static string CreateOperationDirectory(string organizationRoot)
    {
        Directory.CreateDirectory(organizationRoot);
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        var path = Path.Combine(organizationRoot, timestamp + "-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>以共用嚴格 JSON 入口讀取單組件計畫；未知／重複欄位及超出預算一律拒絕，不回顯內容。</summary>
    /// <param name="path">已經過 artifacts 根目錄驗證的 JSON 路徑。</param>
    /// <param name="organizationRoot">命令核定的組織根，開檔前再次核對路徑邊界。</param>
    /// <returns>待由引擎重新驗證雜湊與即時組織指紋的 plan。</returns>
    private static DeploymentPlan ReadPlan(string path, string organizationRoot) =>
        ReadDocumentFile<DeploymentPlan>(path, organizationRoot);

    /// <summary>以 UTF-8 無 BOM／CRLF 與固定檔名發布 JSON 及 Markdown；每檔 flush 關閉後才可讀，不覆寫證據。</summary>
    /// <param name="directory">本次 plan 專用輸出目錄。</param>
    /// <param name="plan">只含摘要、hash 與秘密佔位名稱的 plan。</param>
    private static void WritePlan(string directory, DeploymentPlan plan)
    {
        WriteDocumentFile(directory, "plan.json", JsonSerializer.Serialize(plan, JsonOptions));
        WriteDocumentFile(directory, "plan.md", DeploymentEngine.Markdown(plan));
    }

    /// <summary>只在 apply 寫入設定時解析 placeholder；錯誤不包含要求的 secret 名稱或值。</summary>
    /// <param name="organization">經catalog核定且已通過ProductionGuard的canonical組織別名。</param>
    /// <param name="name">清單佔位符名稱。</param>
    /// <param name="secretReader">由目前程序組態提供的 User Secrets 讀取委派。</param>
    /// <returns>存在的 User Secrets 值。</returns>
    private static string ResolveRequiredSecret(
        string organization,
        string name,
        Func<string, string>? secretReader)
    {
        if (secretReader is null)
        {
            throw new InvalidOperationException("部署 User Secrets 缺少必要的安全設定。");
        }

        var value = secretReader(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException("部署 User Secrets 缺少必要的安全設定。")
            : value;
    }

    /// <summary>從目前工作目錄向上找唯一 SpeechMessageProducts.sln 根目錄。</summary>
    /// <returns>方案根目錄的絕對路徑。</returns>
    internal static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SpeechMessageProducts.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("無法找到 SpeechMessageProducts.sln。");
    }

    /// <summary>輸出不帶動態路徑、參數或例外內容的固定錯誤，供回報回呼本身故障時使用。</summary>
    /// <param name="output">命令摘要 writer。</param>
    private static void WriteFixedError(TextWriter output)
    {
        try
        {
            output.WriteLine("Command failed. Diagnostic reporting was unavailable.");
        }
        catch
        {
        }
    }

    /// <summary>只列出命令與參數名稱，不含帳密、路徑或 secrets 值。</summary>
    /// <param name="output">命令摘要 writer。</param>
    private static void WriteUsage(TextWriter output)
    {
        output.WriteLine("Organizations: d365/registration/organizations.json; production requires --production for every command.");
        output.WriteLine("Production writes require the exact canonical organization name on the first stdin line (256 characters, 30 seconds total).");
        output.WriteLine("Production forbids smoke, shadow, switch --module, live-check and ui-export; Channel secret lines follow confirmation.");
        output.WriteLine("Commands: plan --org <name> | apply --org <name> --plan <file> | verify --org <name>");
        output.WriteLine("          New product organizations default to schema layers; add --registration for Plugin plan/apply/verify.");
        output.WriteLine("          Add --gs2-guards for the standalone GS2 guard registration in approved test organizations.");
        output.WriteLine("          With --gs2-guards select one of --include-g3, --venue-slot, --include-g45 or --scope-g45 for goodshepherd20 plan/apply/verify only.");
        output.WriteLine("          quiesce --org <test-name> [--apply] (requires the F0 classification policy for apply)");
        output.WriteLine("          inventory --org goodshepherd20 (metadata and server aggregate counts only)");
        output.WriteLine("          inspect-application-key --org goodshepherd20 (read-only)");
        output.WriteLine("          inspect-contact-bindings --org goodshepherd20 (read-only)");
        output.WriteLine("          inspect-f8-roles --org goodshepherd20 (read-only)");
        output.WriteLine("          inspect-f12-principals --org goodshepherd20 (read-only; protected identity data)");
        output.WriteLine("          inspect-f12-clock-authority --org goodshepherd20 --output <protected-json> (read-only; anchor author readback)");
        output.WriteLine("          grant-f12-minimal-role --org goodshepherd20 --window-open GS2-C-F12-ROLE-GRANT --output <protected-json>");
        output.WriteLine("          rollback-f12-failed-role --org goodshepherd20 --window-open GS2-C-F12-ROLE-ROLLBACK --output <protected-json>");
        output.WriteLine("          plan --org <name> --switch-to off|shadow|live");
        output.WriteLine("          switch --org <name> --plan <switch-plan.json> --plan-sha256 <sha256>");
        output.WriteLine("          verify --org <name> --plan <switch-plan.json> | rollback --org <name> --from <switch-log.json>");
        output.WriteLine("          switch verify checks secure presence only; secret values are never compared or rotated.");
        output.WriteLine("          switch --org goodshepherdback --module <module> --to enabled|off");
        output.WriteLine("          shadow --org goodshepherdback --module <module> --scenario-root <fixed-module-golden-directory>");
        output.WriteLine("          live-check --org <test-name> --module <module> --scenario-root <fixed-golden-directory>");
        output.WriteLine("          observe --org <name> --since <UTC-time-Z>");
        output.WriteLine("          workflow-shape --org <test-name> --activity-type <registered-type> (read-only; sanitized output)");
        output.WriteLine("          church-defaults --org <name> [--apply --plan <file> --plan-sha256 <sha256>]");
        output.WriteLine("          ui-export --org <test-name> --solution <name> | ui-import --org <name> --solution <name> --from <archive>");
        output.WriteLine("          gs2-fs-publish --org goodshepherd20 (C-025 fixed Channel formatting publication)");
        output.WriteLine("          plan-gs2-channel-slot-icons --org goodshepherd20 (C-016 read-only channel slot icon plan)");
        output.WriteLine("          apply-gs2-channel-slot-icons --org goodshepherd20 --plan-sha256 <SHA-256> (C-016 scoped apply)");
        output.WriteLine("          verify-gs2-channel-slot-icons --org goodshepherd20 (C-016 independent readback)");
        output.WriteLine("          export-legacy --org <name> (read-only; test stops on enabled legacy, production reports counts)");
        output.WriteLine("          switch --to legacy is retained for history and refused under revision 2; legacy code is never executed.");
        output.WriteLine("          export --org <name> | rollback --org <name> --from <file>");
        output.WriteLine("          smoke --org <name> --scenario <p0-ping-trace|p0-ping-push>");
        output.WriteLine("          export-gs2-solutions --org goodshepherd20 (read-only unmanaged archives and published metadata)");
        output.WriteLine("          export-metadata --org <name> | plan/verify --org <name> --schema <file>");
        output.WriteLine("          plan/verify --org goodshepherd20 --phase 10-key-columns");
        output.WriteLine("          apply --org goodshepherd20 --phase 10-key-columns --plan <file>");
        output.WriteLine("          plan/verify --org goodshepherd20 --phase 10");
        output.WriteLine("          apply --org goodshepherd20 --phase 10 --plan <file>");
        output.WriteLine("          plan/verify --org goodshepherd20 --phase 11");
        output.WriteLine("          " + Schema.SchemaDeploymentCli.G3ObservedRemainingCommand + " --org goodshepherd20 (offline evidence only)");
        output.WriteLine("          " + Schema.SchemaDeploymentCli.G3CurrentObservedRemainingCommand + " --org goodshepherd20 (read-only SDK comparison)");
        output.WriteLine("          " + Schema.SchemaDeploymentCli.G3WireReferencesCommand + " --org goodshepherd20 (read-only metadata evidence)");
        output.WriteLine("          " + Schema.G4WireReferenceCli.Command + " --org goodshepherd20 (read-only phase 12 metadata evidence)");
        output.WriteLine("          apply --org goodshepherd20 --phase 11 --plan <file>");
        output.WriteLine("          plan/verify --org goodshepherd20|construction|association --phase 12-platform (read-only)");
        output.WriteLine("          plan/verify --org goodshepherd20 --phase 12-lifecycle");
        output.WriteLine("          apply --org goodshepherd20 --phase 12-lifecycle --plan <file> (requires published phase 11)");
        output.WriteLine("          apply --org goodshepherd20 --phase 12-platform-first --plan <file> --plan-sha256 <hash>");
        output.WriteLine("          apply --org goodshepherd20 --phase 13-survey-first --plan <file> --plan-sha256 <hash>");
        output.WriteLine("          apply --org goodshepherd20 --phase 13-survey-resume --before <file> --plan <file> --plan-sha256 <hash>");
        output.WriteLine("          apply --org <name> --schema <file> --plan <file>");
        output.WriteLine("          migrate-offering-categories --org <test-name>");
        output.WriteLine("          migrate-offering-categories --org goodshepherdback --backup");
        output.WriteLine("          migrate-offering-categories --org <test-name> --apply --plan <file> --plan-sha256 <sha256>");
        output.WriteLine("          migrate-offering-categories --org <test-name> --verify");
        output.WriteLine("          seed-gs2 --org goodshepherd20 --tenant-code <g301-g399> (G3-0 test-church seed)");
        output.WriteLine("          inspect-gs2-seed --org goodshepherd20 --tenant-code <g301-g399> (read-only seed verification)");
        output.WriteLine("          backfill-legacy-keys --org goodshepherd20 [--apply]");
        output.WriteLine("          protect-token --org <name> --channel-id <id> (two secret lines from stdin)");
        output.WriteLine("          assign-channel --org <name> --channel-id <id> --account <guid>");
    }

    /// <summary>只包含已驗證的命令名稱與參數；不保留其他命令列文字。</summary>
    private readonly record struct ParsedCommand(string Name, string Organization, string? InputPath, string? Scenario)
    {
        /// <summary>固定白名單中的 UI 方案名稱；不由命令列值擴張可發布範圍。</summary>
        public string? Solution { get; init; }

        /// <summary>切換的核定模組，不作資料存取授權。</summary>
        public string? Module { get; init; }
        /// <summary>切換目標；legacy 僅保留歷史語法，修訂 2 由影子入口一律拒絕執行。</summary>
        public string? Target { get; init; }
        /// <summary>固定模組黃金目錄的候選路徑，不授權外部檔案來源。</summary>
        public string? ScenarioRoot { get; init; }
        /// <summary>組織層級plan目標，只允off/shadow/live，不與舊module參數混用。</summary>
        public string? SwitchTargetState { get; init; }
        /// <summary>使用者核定的完整檔案SHA，執行前與同一讀取buffer核對。</summary>
        public string? PlanSha256 { get; init; }
    }
}
