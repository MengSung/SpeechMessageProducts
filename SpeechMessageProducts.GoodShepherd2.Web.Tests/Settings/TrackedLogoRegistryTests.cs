/*
檔案整體說明
目的與定位：用隔離 LocalDB 驗證 C-036 的正式 SQL 登記契約。所有教會、作業與內容摘要均為合成。
主要功能與流程：兩個登記器競爭同一作業，重啟後讀回原尾碼及已準備摘要。不同教會不會讀到原作業，
不同內容不能覆蓋同作業的已備摘要。先注入平台登記已提交、發布者卻收到逾時的情境，確認登記仍存在
且未發布檔案，再沿用原尾碼發布。以新的 SQL 與檔案 owner 讀回，驗證同作業恢復不再讀上傳資料，
且只產生一份素材。清理專用資料庫及磁碟目錄前須歸還所有資源。
盤點測試注入同時間的舊作業、近期作業、未備妥列及其他教會資料，驗證批次上限、分頁及取消。
互斥測試在第一個回呼暫停時從另一條 SQL 連線競爭同教會，並確認其他教會仍可執行。
提交回應遺失案例要求平台先保存未明狀態。同作業以新 owner 讀回時不可重送，權威確認後才恢復。
回收退役案例在真實 LocalDB 驗證權威核對後的原子狀態，注入錯誤教會、過期候選及未明提交，並驗證重啟可續跑。
發布測試用不同 owner 的實際檔案把手競爭同教會，模擬 SQL 鎖不再阻擋另一方時由檔案鎖繼續保護。
完整回收以專用本機根、真實 F7 與 LocalDB 驗證權威來源故障、讀者占用、待回收續跑及批次上限。
單作業回收另外驗證同教會其他過期作業與其他教會均不受影響，重跑不再次刪除。
發布者以合成 F4 注入排程逾時，檢查原登記保留、公開檔尚未出現，重送沿用同教會同作業的鍵。
使用邊界與維護：唯一測試 owner 建立並刪除自己的 GUID 資料庫，每次以不入池的本機 SQL 連線，
工作排空後才刪除測試資料庫。未使用平台或 D365 測試站。
*/
using Microsoft.Data.SqlClient;
using Moq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>用兩個獨立 SQL 連線驗證持久作業識別、內容鎖定及教會分區。</summary>
public sealed class TrackedLogoRegistryTests
{
    private const string Master = """
        Server=(localdb)\MSSQLLocalDB;Database=master;Integrated Security=true;Encrypt=true;Pooling=false;Connect Timeout=5;ConnectRetryCount=0;Enlist=false
        """;

    /// <summary>回收只移除無引用的舊檔，讀者占用或權威結果未明時保留素材及原作業。</summary>
    [Fact]
    public async Task ReclaimBatch_ProtectsReferencesAndResumesAfterFileBusy()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var root = Path.Combine(parent, database);
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var org = Guid.NewGuid();
            var job = new SpeechMessage.Scheduling.JobScope(scope.Product, org, scope.TenantId);
            var current = Guid.NewGuid();
            var expired = Guid.NewGuid();
            var foreign = Guid.NewGuid();
            var options = new AssetOptions(root, new Uri("https://assets.example/assets/"));
            var registry = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            await using var store = new FileSystemPublicAssetStore(options);
            using var png = new Image<Rgba32>(16, 16, new Rgba32(15, 35, 50));
            using var source = new MemoryStream();
            await png.SaveAsPngAsync(source);
            var active = await PublishAsync(scope, current);
            var old = await PublishAsync(scope, expired, commit: false);
            var untouched = await PublishAsync(other, foreign);
            await ExecuteAsync(target, $"""
                UPDATE dbo.Gs2TrackedLogo SET RegisteredUtc = '2026-01-01', PreparedUtc = '2026-01-01'
                WHERE OperationId IN ('{expired:D}', '{foreign:D}');
                UPDATE dbo.Gs2TrackedLogo SET RegisteredUtc = '2026-01-02', PreparedUtc = '2026-01-02'
                WHERE OperationId = '{current:D}';
                """);
            var reclaimer = new TrackedLogoReclaimer(registry, new TrackedLogoFileGate(options), options, TimeProvider.System,
                new TrackedLogoReclaimOptions { BatchSize = 1 });
            bool unknown = true;
            ChurchLogoRevision? ReadCurrent(SpeechMessage.Scheduling.JobScope actual, CancellationToken _)
            {
                Assert.Equal(job, actual);
                if (unknown) throw new TimeoutException("合成權威逾時");
                return ChurchLogoRevision.FromPublished(scope.TenantId, active.Asset, current);
            }

            var path = Path.Combine(root, scope.Product, scope.TenantId.ToString("N"),
                Path.GetFileName(old.Asset.Url.AbsolutePath));
            await Assert.ThrowsAsync<TimeoutException>(() => reclaimer.RunBatchAsync(job, null, ReadCurrent, default));
            Assert.True(File.Exists(path));
            Assert.Equal(TrackedLogoCommitState.NotAttempted, (await registry.FindAsync(scope, expired, default))?.CommitState);
            unknown = false;
            using (var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAsync<IOException>(() => reclaimer.RunBatchAsync(job, null, ReadCurrent, default));
                Assert.Equal(TrackedLogoCommitState.ReclaimPending, (await registry.FindAsync(scope, expired, default))?.CommitState);
            }
            Assert.True(File.Exists(path));

            var batch = await reclaimer.RunBatchAsync(job, null, ReadCurrent, default);
            Assert.Equal(1, batch.Reclaimed);
            Assert.Equal(expired, batch.NextCursor?.OperationId);
            Assert.False(File.Exists(path));
            Assert.Equal(TrackedLogoCommitState.Reclaimed, (await registry.FindAsync(scope, expired, default))?.CommitState);
            var second = await reclaimer.RunBatchAsync(job, batch.NextCursor, ReadCurrent, default);
            Assert.Equal(0, second.Reclaimed);
            Assert.NotNull(await store.ReadTrackedTenantLogoAsync(scope, active.Suffix, active.Asset.Sha256, default));
            Assert.NotNull(await store.ReadTrackedTenantLogoAsync(other, untouched.Suffix, untouched.Asset.Sha256, default));
            Assert.Equal(2, Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Length);

            async Task<(PublicAsset Asset, string Suffix)> PublishAsync(AssetScope owner, Guid operation, bool commit = true)
            {
                var saved = await registry.ReserveAsync(owner, operation, default);
                source.Position = 0;
                var asset = await store.PutTrackedTenantLogoAsync(owner, source, saved.Suffix,
                    (value, ct) => registry.RecordPreparedAsync(owner, operation, saved.Suffix, value.Sha256, ct), default);
                if (commit)
                {
                    await registry.BeginCommitAsync(owner, operation, saved.Suffix, asset.Sha256, default);
                    await registry.ConfirmCommitAsync(owner, operation, saved.Suffix, asset.Sha256, default);
                }
                return (asset, saved.Suffix);
            }
        }
        finally
        {
            try { await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]"); }
            finally
            {
                if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), parent, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>單次排程只能回收指定原作業。相同教會的另一筆舊檔和外部教會資料仍留在原範圍。</summary>
    [Fact]
    public async Task ReclaimOperation_OnlyRetiresTheExactDueOperation()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var root = Path.Combine(parent, database);
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var job = new SpeechMessage.Scheduling.JobScope(scope.Product, Guid.NewGuid(), scope.TenantId);
            var older = Guid.NewGuid();
            var selected = Guid.NewGuid();
            var foreign = Guid.NewGuid();
            var options = new AssetOptions(root, new Uri("https://assets.example/assets/"));
            var registry = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            await using var store = new FileSystemPublicAssetStore(options);
            using var png = new Image<Rgba32>(16, 16, new Rgba32(15, 35, 50));
            using var source = new MemoryStream();
            await png.SaveAsPngAsync(source);
            var assets = new Dictionary<Guid, PublicAsset>();
            foreach (var operation in new[] { older, selected, foreign })
            {
                var owner = operation == foreign ? other : scope;
                var saved = await registry.ReserveAsync(owner, operation, default);
                source.Position = 0;
                assets.Add(operation, await store.PutTrackedTenantLogoAsync(owner, source, saved.Suffix,
                    (value, ct) => registry.RecordPreparedAsync(owner, operation, saved.Suffix, value.Sha256, ct), default));
            }
            await ExecuteAsync(target, $"""
                UPDATE dbo.Gs2TrackedLogo SET RegisteredUtc = '2026-01-01', PreparedUtc = '2026-01-01'
                WHERE OperationId IN ('{older:D}', '{foreign:D}');
                """);
            var reclaimer = new TrackedLogoReclaimer(registry, new TrackedLogoFileGate(options), options, TimeProvider.System,
                new TrackedLogoReclaimOptions());
            var reads = 0;
            ChurchLogoRevision? ReadCurrent(SpeechMessage.Scheduling.JobScope actual, CancellationToken _)
            {
                Assert.Equal(job, actual);
                reads++;
                return null;
            }
            Assert.False(await reclaimer.RunOperationAsync(job, selected, ReadCurrent, default));
            Assert.False(await reclaimer.RunOperationAsync(job, foreign, ReadCurrent, default));
            Assert.Equal(0, reads);
            await ExecuteAsync(target, $"""
                UPDATE dbo.Gs2TrackedLogo SET RegisteredUtc = '2026-01-02', PreparedUtc = '2026-01-02'
                WHERE OperationId = '{selected:D}';
                """);

            Assert.True(await reclaimer.RunOperationAsync(job, selected, ReadCurrent, default));
            Assert.False(await reclaimer.RunOperationAsync(job, selected, ReadCurrent, default));
            Assert.Equal(1, reads);
            Assert.Equal(TrackedLogoCommitState.Reclaimed, (await registry.FindAsync(scope, selected, default))?.CommitState);
            Assert.Equal(TrackedLogoCommitState.NotAttempted, (await registry.FindAsync(scope, older, default))?.CommitState);
            Assert.Equal(TrackedLogoCommitState.NotAttempted, (await registry.FindAsync(other, foreign, default))?.CommitState);
            var remaining = Directory.GetFiles(root, "*.png", SearchOption.AllDirectories);
            Assert.Equal(2, remaining.Length);
            Assert.DoesNotContain(remaining, file => Path.GetFileName(file) == Path.GetFileName(assets[selected].Url.AbsolutePath));
        }
        finally
        {
            try { await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]"); }
            finally
            {
                if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), parent, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>同教會只執行一個回呼，不同教會獨立，且失敗及取消後能重新取得 SQL 交易鎖。</summary>
    [Fact]
    public async Task ReclaimAndPublish_UseOneScopedGateUntilWorkDrains()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int>? holding = null;
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var publisher = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var reclaim = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            holding = publisher.RunExclusiveAsync(scope, async ct =>
            {
                entered.SetResult();
                // 模擬已進入無法中途取消的外部操作，owner 應等它排空。
                await release.Task;
                ct.ThrowIfCancellationRequested();
                return 1;
            }, caller.Token);
            await entered.Task.WaitAsync(deadline.Token);
            Assert.Equal(2, await reclaim.RunExclusiveAsync(other, _ => Task.FromResult(2), deadline.Token));

            caller.Cancel();
            await Assert.ThrowsAsync<TimeoutException>(() => reclaim.RunExclusiveAsync<int>(scope,
                _ => throw new Xunit.Sdk.XunitException("持鎖時不可進入同教會回呼。"), deadline.Token));
            Assert.False(holding.IsCompleted);
            release.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => holding);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                reclaim.RunExclusiveAsync<int>(scope, _ => throw new InvalidDataException("合成中止"), deadline.Token));
            Assert.Equal(3, await publisher.RunExclusiveAsync(scope, _ => Task.FromResult(3), deadline.Token));
        }
        finally
        {
            release.TrySetResult();
            try
            {
                if (holding is not null)
                    await ((Task)holding).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            finally
            {
                await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]");
            }
        }
    }

    /// <summary>以真實 SQL 驗證同時間資料可繼續分頁，且尚未備妥及外部範圍永遠不進候選。</summary>
    [Fact]
    public async Task ReclaimInventory_OnlyReturnsDuePreparedRowsWithinChurch()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var registry = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var recent = Guid.NewGuid();
            var unprepared = Guid.NewGuid();
            var foreign = Guid.NewGuid();
            var digest = new string('a', 64);
            foreach (var operation in new[] { first, second, recent, unprepared, foreign })
            {
                var owner = operation == foreign ? other : scope;
                var saved = await registry.ReserveAsync(owner, operation, default);
                if (operation != unprepared)
                    await registry.RecordPreparedAsync(owner, operation, saved.Suffix, digest, default);
            }
            await ExecuteAsync(target, $"""
                UPDATE dbo.Gs2TrackedLogo SET RegisteredUtc = '2026-01-01', PreparedUtc = '2026-01-01'
                WHERE OperationId IN ('{first:D}', '{second:D}', '{foreign:D}');
                """);

            var cutoff = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
            var pageOne = Assert.Single(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 1, null, default));
            var pageTwo = Assert.Single(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 1, pageOne.Cursor, default));
            Assert.NotEqual(pageOne.Cursor.OperationId, pageTwo.Cursor.OperationId);
            Assert.All(new[] { pageOne, pageTwo }, candidate =>
            {
                Assert.Contains(candidate.Cursor.OperationId, new[] { first, second });
                Assert.Equal(cutoff.AddDays(-1), candidate.Cursor.PreparedAtUtc);
                Assert.Equal(digest, candidate.Sha256);
                Assert.Equal(16, candidate.Suffix.Length);
            });
            Assert.Empty(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 1, pageTwo.Cursor, default));
            Assert.Equal(foreign, Assert.Single(await registry.ReadReclaimCandidatesAsync(other, cutoff, 1, null, default)).Cursor.OperationId);
            Assert.NotNull(await registry.FindAsync(scope, unprepared, default));
            Assert.NotNull(await registry.FindAsync(scope, recent, default));
            Assert.NotNull(await registry.FindAsync(scope, pageOne.Cursor.OperationId, default));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                registry.ReadReclaimCandidatesAsync(scope, cutoff, int.MaxValue, null, default));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                registry.ReadReclaimCandidatesAsync(scope with { Product = "GoodButler" }, cutoff, 1, null, default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ReadReclaimCandidatesAsync(scope, cutoff, 1, null, new CancellationToken(true)));
        }
        finally
        {
            await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]");
        }
    }

    /// <summary>C-051 已提交的素材即使已離開現行設定，也不能被舊盤點結果或新盤點退役。</summary>
    [Fact]
    public async Task Reclaim_AlwaysRetainsPreviouslyCommittedLogo()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var registry = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var operation = Guid.NewGuid();
            var digest = new string('a', 64);
            var registration = await registry.ReserveAsync(scope, operation, default);
            await registry.RecordPreparedAsync(scope, operation, registration.Suffix, digest, default);
            var cutoff = DateTimeOffset.UtcNow.AddDays(1);
            var stale = Assert.Single(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default));
            await registry.BeginCommitAsync(scope, operation, registration.Suffix, digest, default);
            await registry.ConfirmCommitAsync(scope, operation, registration.Suffix, digest, default);

            Assert.False(await registry.TryBeginReclaimAsync(scope, stale, cutoff, default));
            Assert.Empty(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default));
            Assert.Equal(TrackedLogoCommitState.Confirmed, (await registry.FindAsync(scope, operation, default))?.CommitState);
        }
        finally
        {
            await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]");
        }
    }

    /// <summary>退役前重新比對原素材、準備時間及提交狀態，退役後同作業無法重發。</summary>
    [Fact]
    public async Task ReclaimState_ResumesWithoutOpeningRetiredOperation()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var registry = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var restarted = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var operation = Guid.NewGuid();
            var unknown = Guid.NewGuid();
            var digest = new string('a', 64);
            var registered = await registry.ReserveAsync(scope, operation, default);
            var second = await registry.ReserveAsync(scope, unknown, default);
            await registry.RecordPreparedAsync(scope, operation, registered.Suffix, digest, default);
            await registry.RecordPreparedAsync(scope, unknown, second.Suffix, digest, default);
            var cutoff = DateTimeOffset.UtcNow.AddDays(1);
            var rows = await registry.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default);
            var candidate = Assert.Single(rows, row => row.Cursor.OperationId == operation);
            var stale = Assert.Single(rows, row => row.Cursor.OperationId == unknown);
            await registry.BeginCommitAsync(scope, unknown, second.Suffix, digest, default);

            Assert.False(await registry.TryBeginReclaimAsync(other, candidate, cutoff, default));
            Assert.False(await registry.TryBeginReclaimAsync(scope, stale, cutoff, default));
            Assert.False(await registry.TryBeginReclaimAsync(scope, candidate with { Sha256 = new string('b', 64) }, cutoff, default));
            Assert.False(await registry.TryBeginReclaimAsync(scope, candidate, candidate.Cursor.PreparedAtUtc.AddTicks(-1), default));
            Assert.False(await registry.TryCompleteReclaimAsync(scope, candidate, default));
            Assert.True(await registry.TryBeginReclaimAsync(scope, candidate, cutoff, default));
            Assert.Equal(TrackedLogoCommitState.ReclaimPending, (await restarted.FindAsync(scope, operation, default))?.CommitState);
            Assert.Equal(candidate, Assert.Single(await restarted.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.ReserveAsync(scope, operation, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                restarted.RecordPreparedAsync(scope, operation, registered.Suffix, digest, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                restarted.BeginCommitAsync(scope, operation, registered.Suffix, digest, default));

            Assert.True(await restarted.TryBeginReclaimAsync(scope, candidate, cutoff, default));
            Assert.False(await restarted.TryCompleteReclaimAsync(other, candidate, default));
            Assert.True(await restarted.TryCompleteReclaimAsync(scope, candidate, default));
            Assert.True(await registry.TryCompleteReclaimAsync(scope, candidate, default));
            Assert.False(await registry.TryBeginReclaimAsync(scope, candidate, cutoff, default));
            Assert.Empty(await registry.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default));
            Assert.Equal(TrackedLogoCommitState.Reclaimed, (await registry.FindAsync(scope, operation, default))?.CommitState);
            await Assert.ThrowsAsync<InvalidOperationException>(() => registry.ReserveAsync(scope, operation, default));
        }
        finally
        {
            await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]");
        }
    }

    /// <summary>同一作業的重啟、競爭與內容衝突只留下原有素材描述，其他教會查不到該作業。</summary>
    [Fact]
    public async Task Register_RestartAndConcurrentRecoveryStayInScope()
    {
        var database = "Gs2Logo_" + Guid.NewGuid().ToString("N");
        var target = new SqlConnectionStringBuilder(Master) { InitialCatalog = database }.ConnectionString;
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var root = Path.Combine(tempRoot, database);
        try
        {
            await ExecuteAsync(Master, $"CREATE DATABASE [{database}]");
            await ExecuteAsync(target, SqlTrackedLogoRegistry.SchemaSql);
            var scope = new AssetScope("GoodShepherd2", Guid.NewGuid());
            var other = scope with { TenantId = Guid.NewGuid() };
            var operation = Guid.NewGuid();
            var digest = new string('a', 64);
            var first = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var restarted = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            var reservations = await Task.WhenAll(first.ReserveAsync(scope, operation, default),
                restarted.ReserveAsync(scope, operation, default));
            Assert.Equal(reservations[0], reservations[1]);
            Assert.Null(reservations[0].Sha256);
            Assert.Null(await restarted.FindAsync(other, operation, default));
            Assert.Equal(16, reservations[0].Suffix.Length);
            await first.RecordPreparedAsync(scope, operation, reservations[0].Suffix, digest, default);
            await restarted.RecordPreparedAsync(scope, operation, reservations[0].Suffix, digest, default);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                restarted.RecordPreparedAsync(scope, operation, reservations[0].Suffix, new string('b', 64), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                restarted.RecordPreparedAsync(other, operation, reservations[0].Suffix, digest, default));
            var recovered = await restarted.ReserveAsync(scope, operation, default);
            Assert.Equal(reservations[0].Suffix, recovered.Suffix);
            Assert.Equal(digest, recovered.Sha256);

            var publishedOperation = Guid.NewGuid();
            var options = new AssetOptions(root, new Uri("https://assets.example/assets/"));
            var fileGate = new TrackedLogoFileGate(options);
            var otherInstance = new TrackedLogoFileGate(options);
            var church = new AuthorizedChurch(scope.TenantId);
            using var png = new Image<Rgba32>(16, 16, new Rgba32(15, 35, 50));
            using var upload = new MemoryStream();
            await png.SaveAsPngAsync(upload);
            upload.Position = 0;
            PublicAsset published;
            await using (var originalStore = new FileSystemPublicAssetStore(options))
            {
                var pending = await first.ReserveAsync(scope, publishedOperation, default);
                PublicAsset? pendingAsset = null;
                await Assert.ThrowsAsync<TimeoutException>(() => originalStore.PutTrackedTenantLogoAsync(
                    scope, upload, pending.Suffix, async (candidate, ct) =>
                    {
                        pendingAsset = candidate;
                        await first.RecordPreparedAsync(scope, publishedOperation, pending.Suffix, candidate.Sha256, ct);
                        throw new TimeoutException("平台已提交，但發布端沒有收到確認。");
                    }, default));

                Assert.NotNull(pendingAsset);
                var readBack = await restarted.FindAsync(scope, publishedOperation, default);
                Assert.Equal(pending.Suffix, readBack?.Suffix);
                Assert.Equal(pendingAsset.Sha256, readBack?.Sha256);
                Assert.Null(await originalStore.ReadTrackedTenantLogoAsync(scope, pending.Suffix, pendingAsset.Sha256, default));
                Assert.False(Directory.Exists(root));

                var organization = Guid.NewGuid();
                var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
                var deployment = new SchedulingOptions(scope.Product, organization, target);
                var scheduledKey = new JobKey(scope.Product, TrackedLogoReclaimJob.HandlerName,
                    $"{scope.TenantId:N}-{publishedOperation:N}");
                var scheduledScope = new JobScope(scope.Product, organization, scope.TenantId);
                var scheduledPayload = $"\"{publishedOperation:N}\"";
                var earliest = TimeProvider.System.GetUtcNow().AddHours(24);
                var calls = 0;
                scheduler.Setup(value => value.ScheduleAsync(scheduledKey, It.IsAny<DateTimeOffset>(),
                    scheduledScope, scheduledPayload, It.IsAny<CancellationToken>()))
                    .Returns((JobKey _, DateTimeOffset due, JobScope _, string _, CancellationToken _) =>
                    {
                        Assert.InRange(due, earliest, earliest.AddMinutes(1));
                        Assert.False(Directory.Exists(root) &&
                            Directory.EnumerateFiles(root, "*.png", SearchOption.AllDirectories).Any());
                        return ++calls == 1
                            ? Task.FromException(new TimeoutException("合成排程逾時。"))
                            : Task.CompletedTask;
                    });
                var trackedPublisher = new LogoChangeHandler(originalStore, fileGate,
                    new TrackedLogoReclaimSchedule(scheduler.Object, deployment, TimeProvider.System, new()));
                upload.Position = 0;
                await Assert.ThrowsAsync<TimeoutException>(() => trackedPublisher.PublishTrackedAsync<PublicAsset>(
                    church, publishedOperation, upload, first,
                    (_, _) => throw new Xunit.Sdk.XunitException("排程未確認時不可送設定提交。"),
                    (_, _) => throw new Xunit.Sdk.XunitException("排程未確認時不可走查證。"), default));
                Assert.Equal(TrackedLogoCommitState.NotAttempted, (await first.FindAsync(scope, publishedOperation, default))?.CommitState);
                Assert.Null(await originalStore.ReadTrackedTenantLogoAsync(scope, pending.Suffix, pendingAsset.Sha256, default));
                upload.Position = 0;
                published = await trackedPublisher.PublishTrackedAsync(church, publishedOperation,
                    upload, first, async (asset, ct) =>
                    {
                        await Assert.ThrowsAsync<TimeoutException>(() => restarted.RunExclusiveAsync<PublicAsset>(scope,
                            _ => throw new Xunit.Sdk.XunitException("提交結束前須保持互斥。"), ct));
                        Assert.Throws<IOException>(() => otherInstance.Acquire(scope, ct));
                        using var otherChurch = otherInstance.Acquire(other, ct);
                        return asset;
                    }, (_, _) => throw new Xunit.Sdk.XunitException("首次提交不應走查證。"), default);
                Assert.Equal(pendingAsset, published);
                scheduler.Verify(value => value.ScheduleAsync(scheduledKey, It.IsAny<DateTimeOffset>(),
                    scheduledScope, scheduledPayload, It.IsAny<CancellationToken>()), Times.Exactly(2));
            }
            await using var restartedStore = new FileSystemPublicAssetStore(options);
            using var emptyRetry = new MemoryStream();
            var restartedHandler = new LogoChangeHandler(restartedStore, otherInstance);
            var recoveredAsset = await restartedHandler.PublishTrackedAsync<PublicAsset>(church,
                publishedOperation, emptyRetry, restarted, (_, _) => throw new Xunit.Sdk.XunitException("已確認提交不可重送。"),
                (asset, _) => Task.FromResult<PublicAsset?>(asset), default);
            Assert.Equal(published, recoveredAsset);
            var confirmed = Assert.IsType<TrackedLogoRegistration>(await restarted.FindAsync(scope, publishedOperation, default));
            Assert.Equal(published.Sha256, confirmed.Sha256);
            Assert.Equal(TrackedLogoCommitState.Confirmed, confirmed.CommitState);
            Assert.Single(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories));

            var unknownOperation = Guid.NewGuid();
            PublicAsset? accepted = null;
            upload.Position = 0;
            await Assert.ThrowsAsync<TimeoutException>(() => restartedHandler.PublishTrackedAsync<PublicAsset>(
                church, unknownOperation, upload, restarted, async (asset, ct) =>
                {
                    var state = await first.FindAsync(scope, unknownOperation, ct);
                    Assert.Equal(TrackedLogoCommitState.Unconfirmed, state?.CommitState);
                    accepted = asset;
                    throw new TimeoutException("合成的設定交易已接受但回應遺失。");
                }, (_, _) => throw new Xunit.Sdk.XunitException("首次提交不應走查證。"), default));

            var newOwner = new SqlTrackedLogoRegistry(() => new SqlConnection(target));
            Assert.NotNull(accepted);
            var unknown = Assert.IsType<TrackedLogoRegistration>(await newOwner.FindAsync(scope, unknownOperation, default));
            Assert.Equal(TrackedLogoCommitState.Unconfirmed, unknown.CommitState);
            Assert.Null(await newOwner.FindAsync(other, unknownOperation, default));
            var cutoff = DateTimeOffset.UtcNow.AddDays(1);
            var preserved = await newOwner.ReadReclaimCandidatesAsync(scope, cutoff, 5, null, default);
            Assert.DoesNotContain(preserved, candidate => candidate.Cursor.OperationId == unknownOperation);
            var retryHandler = new LogoChangeHandler(restartedStore, otherInstance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => retryHandler.PublishTrackedAsync<PublicAsset>(
                church, unknownOperation, emptyRetry, newOwner, (_, _) => throw new Xunit.Sdk.XunitException("未明提交不可重送。"),
                (_, _) => Task.FromResult<PublicAsset?>(null), default));
            Assert.Equal(unknown, await newOwner.FindAsync(scope, unknownOperation, default));
            Assert.Equal(2, Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Length);

            var checkedAsset = await retryHandler.PublishTrackedAsync<PublicAsset>(church, unknownOperation,
                emptyRetry, newOwner, (_, _) => throw new Xunit.Sdk.XunitException("查證成功仍不可重送。"),
                (asset, _) => Task.FromResult<PublicAsset?>(Assert.IsType<PublicAsset>(accepted)), default);
            Assert.Equal(accepted, checkedAsset);
            Assert.Equal(TrackedLogoCommitState.Confirmed, (await newOwner.FindAsync(scope, unknownOperation, default))?.CommitState);
            Assert.Equal(2, Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Length);
            Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
            using var released = fileGate.Acquire(scope, default);
        }
        finally
        {
            try { await ExecuteAsync(Master, $"IF DB_ID(N'{database}') IS NOT NULL DROP DATABASE [{database}]"); }
            finally
            {
                if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), tempRoot, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>只執行測試 owner 指定的本機命令，完成後釋放命令與連線。</summary>
    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
