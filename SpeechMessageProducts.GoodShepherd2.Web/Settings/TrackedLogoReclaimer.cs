/*
檔案整體說明
目的與定位：C-036 的單教會素材回收工作。從平台登記讀有限一頁或單次排程的原作業，且只處理此教會自有的追蹤 PNG。
主要功能與流程：先取得平台及檔案鎖，再讀權威 Logo。依 C-051 保留曾發起設定提交的素材及當前作業與網址，
只接受未曾發起的盤點候選，依持久退役標記驗完整雜湊，
只移除固定根的正規檔，確認缺席才完成退役。先前已移除但還沒完成記帳可在下一輪繼續。
使用邊界與維護：同一部署組織及 F7 受保護本機根是前提。呼叫端提供本教會經授權的工作範圍及
固定權威讀取入口。逾時、讀者占用或其他不確定結果原樣報錯，保留素材或待回收狀態。
每批有時間及數量上限。檔案、SQL 鎖與合作取消期限由單次工作擁有，返回前全部排空。
無全域清單或租戶快取。F4 單次排程以本教會與原作業為鍵，只在寬限期過後觸發原作業檢查。
LocalDB 與本機檔案驗證回收及續跑。工作與短期租約完畢才交回 F4，不另開背景程序。
*/
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Assets;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>回收部署設定，Host 啟用時綁定並驗證。預設等待一天，逐批執行。</summary>
internal sealed class TrackedLogoReclaimOptions
{
    /// <summary>從素材準備時間起算，至少經過此寬限期才列入盤點。</summary>
    public TimeSpan GracePeriod { get; init; } = TimeSpan.FromHours(24);

    /// <summary>單一工作最多讀取與處理的登記列數，包含仍被引用者。</summary>
    public int BatchSize { get; init; } = 16;

    /// <summary>單批合作期限，受平台鎖三十秒上限限制。超過時保留可續跑狀態。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>拒絕停用安全期限及超出本批資源上限的設定。</summary>
    internal void Validate()
    {
        if (GracePeriod < TimeSpan.FromHours(1) || GracePeriod > TimeSpan.FromDays(365) ||
            BatchSize is < 1 or > SqlTrackedLogoRegistry.MaximumReclaimBatchSize ||
            Timeout < TimeSpan.FromSeconds(1) || Timeout > TimeSpan.FromSeconds(30))
            throw new InvalidOperationException("Logo 回收組態超出可執行範圍。");
    }
}

/// <summary>已完成一頁及其續跑位置。滿頁時以原鍵續查，工作只回傳同教會作業純值。</summary>
internal readonly record struct TrackedLogoReclaimBatch(int Reclaimed, TrackedLogoCursor? NextCursor);

/// <summary>以短期雙鎖核對單一教會的已過期素材，與追蹤發布共用同一把手及平台鎖。</summary>
/// <param name="registry">受信任平台 SQL，保存素材及退役狀態。</param>
/// <param name="gate">與發布共同注入的 F7 本機檔案鎖。</param>
/// <param name="assets">與發布及檔案鎖相同的受信任 F7 本機設定。</param>
/// <param name="clock">受信任時間來源，由 Host 持有。</param>
/// <param name="options">唯讀部署快照，批次使用前驗證。</param>
internal sealed class TrackedLogoReclaimer(SqlTrackedLogoRegistry registry, TrackedLogoFileGate gate, AssetOptions assets,
    TimeProvider clock, TrackedLogoReclaimOptions options)
{
    private const int MaximumLogoBytes = 300 * 1024;

    /// <summary>按單教會與續頁位置回收一批。只有登記證實未曾提交且兩處當前引用都不指向候選時才可退役。</summary>
    /// <param name="job">伺服器授權的單教會工作，權威讀取會再次核對組織。</param>
    /// <param name="after">同教會上一批的續跑位置，首批為空。</param>
    /// <param name="readCurrent">Host 以固定唯讀服務查證當前有效引用。未明或其他來源未受控時應拋錯。</param>
    /// <param name="ct">借入呼叫取消，回收不留下未等待工作或未關閉檔案。</param>
    /// <returns>已完成回收的筆數及滿批時下一次續查位置。</returns>
    internal Task<TrackedLogoReclaimBatch> RunBatchAsync(JobScope job, TrackedLogoCursor? after,
        Func<JobScope, CancellationToken, ChurchLogoRevision?> readCurrent, CancellationToken ct) =>
        RunAsync(job, null, after, readCurrent, ct);

    /// <summary>回收單次工作指定的原作業。不採用同教會其他過期作業，也不回收尚未滿寬限期的素材。</summary>
    /// <returns>本輪確認原檔已移除並完成退役時為真。重送及不符合回收條件時為假。</returns>
    internal async Task<bool> RunOperationAsync(JobScope job, Guid operationId,
        Func<JobScope, CancellationToken, ChurchLogoRevision?> readCurrent, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        var result = await RunAsync(job, operationId, null, readCurrent, ct).ConfigureAwait(false);
        return result.Reclaimed != 0;
    }

    /// <summary>單作業及批次共用同教會雙鎖、權威查證、退役及排空契約。</summary>
    private async Task<TrackedLogoReclaimBatch> RunAsync(JobScope job, Guid? operationId, TrackedLogoCursor? after,
        Func<JobScope, CancellationToken, ChurchLogoRevision?> readCurrent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(readCurrent);
        if (job.Product != GoodShepherd2Product.Name || job.OrganizationId == Guid.Empty ||
            job.TenantId is not Guid church || church == Guid.Empty)
            throw new ArgumentException("Logo 回收需要正式教會工作範圍。", nameof(job));
        options.Validate();
        var scope = new AssetScope(job.Product, church);
        var cutoff = clock.GetUtcNow().Subtract(options.GracePeriod);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.Timeout);
        try
        {
            return await registry.RunExclusiveAsync(scope, async token =>
            {
                using var held = gate.Acquire(scope, token);
                IReadOnlyList<TrackedLogoReclaimCandidate> candidates;
                if (operationId is { } original)
                {
                    var target = await registry.ReadReclaimOperationAsync(scope, original, cutoff, token).ConfigureAwait(false);
                    candidates = target is null ? [] : [target];
                }
                else
                {
                    candidates = await registry.ReadReclaimCandidatesAsync(scope, cutoff, options.BatchSize, after, token)
                        .ConfigureAwait(false);
                }
                if (candidates.Count == 0)
                    return new TrackedLogoReclaimBatch(0, null);

                token.ThrowIfCancellationRequested();
                var current = readCurrent(job, token);
                var completed = 0;
                foreach (var candidate in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var name = candidate.Sha256[..16] + "-" + candidate.Suffix + ".png";
                    var relative = $"{scope.Product}/{church:N}/{name}";
                    var url = new Uri(assets.PublicBaseUrl, relative).AbsoluteUri;
                    if (current is not null && (current.IsOperation(candidate.Cursor.OperationId) || current.PublicUrl == url))
                        continue;
                    if (!await registry.TryBeginReclaimAsync(scope, candidate, cutoff, token).ConfigureAwait(false))
                        continue;

                    var path = Path.Combine(assets.RootPath, scope.Product, church.ToString("N"), name);
                    await DeleteVerifiedAsync(path, candidate.Sha256, token).ConfigureAwait(false);
                    if (!await registry.TryCompleteReclaimAsync(scope, candidate, token).ConfigureAwait(false))
                        throw new InvalidOperationException("Logo 回收後無法確認退役紀錄。");
                    completed++;
                }
                return new TrackedLogoReclaimBatch(completed,
                    operationId is null && candidates.Count == options.BatchSize ? candidates[^1].Cursor : null);
            }, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("Logo 回收批次逾時。", ex);
        }
    }

    /// <summary>在檔案鎖內驗證完整內容，關閉讀取把手後才移除。檔案缺席可完成中斷的回收。</summary>
    private static async Task DeleteVerifiedAsync(string path, string digest, CancellationToken ct)
    {
        TrackedLogoFileGate.VerifyDirectoryHierarchy(Path.GetDirectoryName(path)!);
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Logo 回收對象須為一般檔案。");
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length is <= 0 or > MaximumLogoBytes ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)) != digest)
                throw new InvalidDataException("Logo 回收對象的內容不符。");
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }

        ct.ThrowIfCancellationRequested();
        File.Delete(path);
        try
        {
            _ = File.GetAttributes(path);
            throw new IOException("Logo 回收後仍可讀到檔案。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}

/// <summary>在原素材公開前確認 F4 已接受延後回收工作。唯一鍵由正式教會及伺服器作業構成。</summary>
internal sealed class TrackedLogoReclaimSchedule(IJobScheduler scheduler, SchedulingOptions deployment,
    TimeProvider clock, TrackedLogoReclaimOptions options)
{
    /// <summary>以有界且可重送的持久排程綁定原作業，失敗交發布者處置，不能未確認就發布。</summary>
    internal Task ScheduleAsync(Guid churchId, Guid operationId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId == Guid.Empty)
            throw new InvalidOperationException("Logo 回收需要固定的好牧人部署。");
        options.Validate();
        return scheduler.ScheduleAsync(
            new JobKey(deployment.Product, TrackedLogoReclaimJob.HandlerName, $"{churchId:N}-{operationId:N}"),
            clock.GetUtcNow().Add(options.GracePeriod),
            new JobScope(deployment.Product, deployment.OrganizationId, churchId),
            JsonSerializer.Serialize(operationId.ToString("N")), ct);
    }
}

/// <summary>F4 僅轉交同部署、正式教會及單一原作業。回收器會重新讀回權威引用及平台狀態。</summary>
internal sealed class TrackedLogoReclaimJob(SchedulingOptions deployment, TrackedLogoReclaimer reclaimer,
    ChurchLogoReferenceAuthority authority) : IScheduledJobHandler
{
    /// <summary>固定 F4 處理器名稱，供組合根與原作業排程共用。</summary>
    internal const string HandlerName = "church-logo-reclaim";

    /// <summary>工作只在能解析固定處理器名稱的部署上執行。</summary>
    public string Name => HandlerName;

    /// <summary>驗證組織及原作業純值，等待回收器完成資料庫、檔案及 D365 短期資源歸還。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.Product != deployment.Product ||
            scope.OrganizationId == Guid.Empty || scope.OrganizationId != deployment.OrganizationId ||
            scope.TenantId is not Guid church || church == Guid.Empty ||
            payloadJson is not { Length: 34 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 32), "N", out var operation) || operation == Guid.Empty)
            throw new InvalidOperationException("無法確認 Logo 回收工作範圍或原作業。");
        await reclaimer.RunOperationAsync(scope, operation, authority.ReadCommitted, ct).ConfigureAwait(false);
    }
}
