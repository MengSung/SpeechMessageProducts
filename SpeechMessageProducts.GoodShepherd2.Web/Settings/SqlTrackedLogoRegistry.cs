/*
檔案整體說明
目的與定位：C-036 好牧人公開 Logo 作業的持久登記，只使用平台 SQL。
主要功能與流程：以產品、教會及伺服器作業唯一鍵登記隨機尾碼，提交後才交給 F7。
發布前以同範圍及尾碼條件設定完整摘要，接受同摘要重送，拒絕變更或跨教會使用。
回收盤點只讀同教會已備妥且經過寬限期的候選，以準備時間及唯一作業鍵續頁。單次排程以完整原作業鍵查候選。
設定提交先持久化未明狀態，再允許送出寫入。未明作業排除於盤點，確認後仍須另查現有引用。
回收入口依原素材及準備時間標記待回收。中斷後沿用原紀錄完成，完成後保留退役鍵以拒絕重發。
發布及回收可共用平台交易的單教會應用程式鎖。回呼收到合作取消後須排空，交易才釋放；
SQL 失聯可能提早釋放鎖，未明提交與退役由獨立已提交的狀態保護。外層回收須另核對權威引用及檔案 I/O。
使用邊界與維護：呼叫端先授權產品與教會，工廠來自可信部署。每次呼叫在有界 SQL 命令及
短期連線完成後歸還，失敗不推定提交，原作業可重查。無記憶體帳本、計時器、背景工作、
D365 連線或檔案刪除。互斥回呼有合作期限及單次計時器，結束時由本次操作處置。
結構僅供明確部署命令執行，正常作業不自動建立資料表。
*/
using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using SpeechMessage.Assets;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>已持久登記的固定素材尾碼及準備摘要，未準備時摘要為空。</summary>
internal sealed record TrackedLogoRegistration(string Suffix, string? Sha256, TrackedLogoCommitState CommitState);

/// <summary>平台 SQL 所記錄的設定提交與退役階段。檔案結果仍須由持有資源的操作驗證。</summary>
internal enum TrackedLogoCommitState : byte
{
    /// <summary>尚未發起設定提交，可在核對原素材後建立唯一發起標記。</summary>
    NotAttempted = 0,
    /// <summary>已發起或可能發起，回應未明時保留素材且重送只查證。</summary>
    Unconfirmed = 1,
    /// <summary>設定提交已明確確認。依 C-051 永久排除回收，歷史發送仍可能持有引用。</summary>
    Confirmed = 2,
    /// <summary>未曾發起設定提交的素材已有持久退役標記。同作業禁止重發，回收端須重驗權威來源後再恢復。</summary>
    ReclaimPending = 3,
    /// <summary>回收端已確認完成，保留唯一識別以阻擋舊請求重發。</summary>
    Reclaimed = 4
}

/// <summary>同次盤點沿用的頁界。時間相同時以 SQL 作業鍵順序繼續，避免略過同時間的資料列。</summary>
internal readonly record struct TrackedLogoCursor(DateTimeOffset PreparedAtUtc, Guid OperationId);

/// <summary>單一教會內已過門檻的素材描述。只保存本次權威確認所需的純值，不含公開網址或 SDK 資源。</summary>
internal sealed record TrackedLogoReclaimCandidate(TrackedLogoCursor Cursor, string Suffix, string Sha256);

/// <summary>平台連線工廠每次交付短期連線。C-051 的回收只接受未曾發起設定提交及已從該狀態進入退役的素材。</summary>
/// <param name="createConnection">每次交付由登記器獨占的新平台 SQL 連線。</param>
internal sealed class SqlTrackedLogoRegistry(Func<SqlConnection> createConnection)
{
    /// <summary>盤點一頁可物化的硬上限。部署組態可在此範圍內設定每批實際數量。</summary>
    internal const int MaximumReclaimBatchSize = 256;

    /// <summary>只供受控的平台 SQL 部署建立，鍵及尾碼均由資料庫約束。</summary>
    internal const string SchemaSql = """
        CREATE TABLE dbo.Gs2TrackedLogo
        (
            Product varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            OperationId uniqueidentifier NOT NULL,
            Suffix char(16) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Sha256 char(64) COLLATE Latin1_General_100_BIN2 NULL,
            RegisteredUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
            PreparedUtc datetime2(7) NULL,
            CommitState tinyint NOT NULL DEFAULT 0,
            PRIMARY KEY (Product, TenantId, OperationId),
            UNIQUE (Product, TenantId, Suffix),
            CHECK ((Sha256 IS NULL AND PreparedUtc IS NULL) OR (Sha256 IS NOT NULL AND PreparedUtc IS NOT NULL)),
            CHECK (CommitState = 0 OR (CommitState IN (1, 2, 3, 4) AND PreparedUtc IS NOT NULL))
        );
        CREATE INDEX IX_Gs2TrackedLogo_Reclaim
            ON dbo.Gs2TrackedLogo (Product, TenantId, PreparedUtc, OperationId)
            INCLUDE (Suffix, Sha256, CommitState) WHERE PreparedUtc IS NOT NULL;
        """;

    private const string ReadSql = """
        SELECT Suffix, Sha256, CommitState FROM dbo.Gs2TrackedLogo
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation;
        """;

    private const string ReserveSql = """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;
        IF NOT EXISTS (
            SELECT 1 FROM dbo.Gs2TrackedLogo WITH (UPDLOCK, HOLDLOCK)
            WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
        )
        INSERT dbo.Gs2TrackedLogo (Product, TenantId, OperationId, Suffix)
        VALUES (@product, @tenant, @operation, @suffix);
        COMMIT;
        """ + ReadSql;

    private const string PrepareSql = """
        UPDATE dbo.Gs2TrackedLogo
        SET Sha256 = @sha256, PreparedUtc = COALESCE(PreparedUtc, SYSUTCDATETIME())
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND Suffix = @suffix AND (Sha256 IS NULL OR Sha256 = @sha256) AND CommitState = 0;
        SELECT @@ROWCOUNT;
        """;

    private const string BeginCommitSql = """
        UPDATE dbo.Gs2TrackedLogo SET CommitState = 1
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND Suffix = @suffix AND Sha256 = @sha256 AND CommitState = 0;
        SELECT @@ROWCOUNT;
        """;

    private const string ConfirmCommitSql = """
        UPDATE dbo.Gs2TrackedLogo SET CommitState = 2
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND Suffix = @suffix AND Sha256 = @sha256 AND CommitState IN (1, 2);
        SELECT @@ROWCOUNT;
        """;

    private const string BeginReclaimSql = """
        UPDATE dbo.Gs2TrackedLogo SET CommitState = 3
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND Suffix = @suffix AND Sha256 = @sha256 AND PreparedUtc = @prepared AND PreparedUtc <= @cutoff
          AND CommitState IN (0, 3);
        SELECT @@ROWCOUNT;
        """;

    private const string CompleteReclaimSql = """
        UPDATE dbo.Gs2TrackedLogo SET CommitState = 4
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND Suffix = @suffix AND Sha256 = @sha256 AND PreparedUtc = @prepared AND CommitState IN (3, 4);
        SELECT @@ROWCOUNT;
        """;

    private const string ReadReclaimCandidatesSql = """
        SELECT TOP (@limit) OperationId, PreparedUtc, Suffix, Sha256
        FROM dbo.Gs2TrackedLogo
        WHERE Product = @product AND TenantId = @tenant AND PreparedUtc <= @cutoff
          AND PreparedUtc >= @afterTime AND CommitState IN (0, 3)
          AND (@afterId IS NULL OR PreparedUtc > @afterTime OR OperationId > @afterId)
        ORDER BY PreparedUtc, OperationId;
        """;

    private const string ReadReclaimOperationSql = """
        SELECT OperationId, PreparedUtc, Suffix, Sha256
        FROM dbo.Gs2TrackedLogo
        WHERE Product = @product AND TenantId = @tenant AND OperationId = @operation
          AND PreparedUtc <= @cutoff AND CommitState IN (0, 3);
        """;

    private const string AcquireLockSql = """
        DECLARE @result int;
        EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive',
             @LockOwner = 'Transaction', @LockTimeout = 1000, @DbPrincipal = 'public';
        SELECT @result;
        """;

    /// <summary>以平台 SQL 的產品及教會分區協調發布與回收，確定排空已開始的回呼才歸還持鎖交易。</summary>
    /// <typeparam name="T">回呼於單次作業完成後回傳的結果，不得含此方法擁有的資源。</typeparam>
    /// <param name="scope">由呼叫端授權的固定產品與正式教會，禁止取自未授權的要求。</param>
    /// <param name="work">收到合作取消須停止新 I/O 並等待已開始的操作，不得在回呼內重入同教會鎖。</param>
    /// <param name="ct">上游取消。已開始的外部操作須返回才釋放鎖。</param>
    /// <returns>回呼及持鎖交易皆正常完成後的結果。預期競爭以固定逾時結果回報。</returns>
    internal async Task<T> RunExclusiveAsync<T>(AssetScope scope, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ValidateScope(scope);
        ArgumentNullException.ThrowIfNull(work);
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await using var connection = createConnection();
            await connection.OpenAsync(deadline.Token).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(deadline.Token).ConfigureAwait(false);
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = (SqlTransaction)transaction;
                command.CommandText = AcquireLockSql;
                command.CommandTimeout = 5;
                command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = $"gs2-logo:{scope.TenantId:N}";
                var result = await command.ExecuteScalarAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (result is -1)
                    throw new TimeoutException("教會 Logo 正由另一作業處理。");
                if (result is not (0 or 1))
                    throw new InvalidOperationException("無法取得教會 Logo 的平台鎖。");
            }

            var value = await work(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(deadline.Token).ConfigureAwait(false);
            return value;
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("教會 Logo 作業逾時。", ex);
        }
    }

    /// <summary>原子配置或重讀原作業，等 SQL 提交後才返回尾碼，衝突不重新配置作業。</summary>
    internal async Task<TrackedLogoRegistration> ReserveAsync(AssetScope scope, Guid operationId, CancellationToken ct)
    {
        var saved = await QueryAsync(scope, operationId, ReserveSql, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), ct)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("Logo 作業登記未能讀回。");
        if (saved.CommitState is TrackedLogoCommitState.ReclaimPending or TrackedLogoCommitState.Reclaimed)
            throw new InvalidOperationException("Logo 素材作業已退役。");
        return saved;
    }

    /// <summary>按完整範圍查回已登記作業，不建立資料列或列出別的教會。</summary>
    internal Task<TrackedLogoRegistration?> FindAsync(AssetScope scope, Guid operationId, CancellationToken ct) =>
        QueryAsync(scope, operationId, ReadSql, null, ct);

    /// <summary>以已授權的單教會範圍讀一頁準備完成的舊作業。呼叫端同次盤點須沿用固定截止時間及頁界。</summary>
    /// <param name="scope">可信工作來源提供的好牧人產品及教會。</param>
    /// <param name="cutoffUtc">已扣除組態寬限期的 UTC 截止時間。</param>
    /// <param name="limit">此批可回傳數量，受部署組態及硬上限限制。</param>
    /// <param name="after">同教會上一批最後一筆的排序鍵，首批為空。</param>
    /// <param name="ct">借用執行期限。讀取完成或失敗會先釋放 SQL 資源再離開。</param>
    /// <returns>有界且脫離 SQL 的候選頁，供後續另行查證權威引用。</returns>
    internal async Task<IReadOnlyList<TrackedLogoReclaimCandidate>> ReadReclaimCandidatesAsync(AssetScope scope,
        DateTimeOffset cutoffUtc, int limit, TrackedLogoCursor? after, CancellationToken ct)
    {
        ValidateScope(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumReclaimBatchSize);
        if (cutoffUtc.Offset != TimeSpan.Zero || (after is { } cursor &&
            (cursor.PreparedAtUtc.Offset != TimeSpan.Zero || cursor.PreparedAtUtc > cutoffUtc ||
                cursor.OperationId == Guid.Empty)))
            throw new ArgumentException("Logo 盤點時間或頁界無效。");

        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = CreateScopedCommand(connection, ReadReclaimCandidatesSql, scope);
        command.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        command.Parameters.Add("@cutoff", SqlDbType.DateTime2).Value = cutoffUtc.UtcDateTime;
        command.Parameters.Add("@afterTime", SqlDbType.DateTime2).Value = after?.PreparedAtUtc.UtcDateTime ?? DateTime.MinValue;
        command.Parameters.Add("@afterId", SqlDbType.UniqueIdentifier).Value = (object?)after?.OperationId ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct).ConfigureAwait(false);
        var candidates = new List<TrackedLogoReclaimCandidate>(limit);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            candidates.Add(ReadCandidate(reader));
        ct.ThrowIfCancellationRequested();
        return candidates.AsReadOnly();
    }

    /// <summary>依完整主鍵讀回單一到期候選。已發起提交、尚未到期或其他教會的資料均不回傳。</summary>
    /// <remarks>短期連線與讀取器全由此方法歸還，回傳內容只供持鎖工作重新查證引用。</remarks>
    internal async Task<TrackedLogoReclaimCandidate?> ReadReclaimOperationAsync(AssetScope scope, Guid operationId,
        DateTimeOffset cutoffUtc, CancellationToken ct)
    {
        Validate(scope, operationId);
        if (cutoffUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Logo 盤點時間必須使用 UTC。", nameof(cutoffUtc));
        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, ReadReclaimOperationSql, scope, operationId);
        command.Parameters.Add("@cutoff", SqlDbType.DateTime2).Value = cutoffUtc.UtcDateTime;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadCandidate(reader) : null;
    }

    /// <summary>把已驗證範圍的資料列轉為脫離讀取器的純值，批次與單作業採相同格式守門。</summary>
    private static TrackedLogoReclaimCandidate ReadCandidate(SqlDataReader reader)
    {
        var cursor = new TrackedLogoCursor(new DateTimeOffset(reader.GetDateTime(1), TimeSpan.Zero), reader.GetGuid(0));
        var suffix = reader.GetString(2);
        var digest = reader.GetString(3);
        RequireLowerHex(suffix, 16);
        RequireLowerHex(digest, 64);
        return new TrackedLogoReclaimCandidate(cursor, suffix, digest);
    }

    /// <summary>發布前確定性綁定完整摘要；作業缺失、跨教會、尾碼及摘要不同均拒絕。</summary>
    internal async Task RecordPreparedAsync(AssetScope scope, Guid operationId, string suffix, string sha256, CancellationToken ct)
        => await UpdateAssetAsync(PrepareSql, scope, operationId, suffix, sha256, ct).ConfigureAwait(false);

    /// <summary>只准同一作業與完整素材從尚未發起原子轉為未明。確認落帳前不得發起設定寫入。</summary>
    internal Task BeginCommitAsync(AssetScope scope, Guid operationId, string suffix, string sha256, CancellationToken ct)
        => UpdateAssetAsync(BeginCommitSql, scope, operationId, suffix, sha256, ct);

    /// <summary>設定提交或權威讀回已確認後以原素材轉正，重試只能確認相同作業及內容。</summary>
    internal Task ConfirmCommitAsync(AssetScope scope, Guid operationId, string suffix, string sha256, CancellationToken ct)
        => UpdateAssetAsync(ConfirmCommitSql, scope, operationId, suffix, sha256, ct);

    /// <summary>權威無引用確認後用原候選原子退役。過期候選、不明提交及已完成作業不允許進入。</summary>
    /// <remarks>呼叫端須持同教會鎖，並另協調檔案寫入。只有持久更新確認後才能開始清理。</remarks>
    internal Task<bool> TryBeginReclaimAsync(AssetScope scope, TrackedLogoReclaimCandidate candidate,
        DateTimeOffset cutoffUtc, CancellationToken ct) =>
        TransitionReclaimAsync(BeginReclaimSql, scope, candidate, cutoffUtc, ct);

    /// <summary>已有確認的清理結果才完成退役。重送保持原鍵，不能重建登記或重發素材。</summary>
    internal Task<bool> TryCompleteReclaimAsync(AssetScope scope, TrackedLogoReclaimCandidate candidate, CancellationToken ct) =>
        TransitionReclaimAsync(CompleteReclaimSql, scope, candidate, null, ct);

    /// <summary>以有界 SQL 命令重新比對整個候選。一次性命令及連線由本次操作歸還。</summary>
    private async Task<bool> TransitionReclaimAsync(string sql, AssetScope scope, TrackedLogoReclaimCandidate candidate,
        DateTimeOffset? cutoff, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Validate(scope, candidate.Cursor.OperationId);
        RequireLowerHex(candidate.Suffix, 16);
        RequireLowerHex(candidate.Sha256, 64);
        if (candidate.Cursor.PreparedAtUtc.Offset != TimeSpan.Zero || (cutoff is { } time && time.Offset != TimeSpan.Zero))
            throw new ArgumentException("Logo 退役時間必須使用 UTC。");
        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, sql, scope, candidate.Cursor.OperationId);
        command.Parameters.Add("@suffix", SqlDbType.Char, 16).Value = candidate.Suffix;
        command.Parameters.Add("@sha256", SqlDbType.Char, 64).Value = candidate.Sha256;
        command.Parameters.Add("@prepared", SqlDbType.DateTime2).Value = candidate.Cursor.PreparedAtUtc.UtcDateTime;
        if (cutoff is { } end)
            command.Parameters.Add("@cutoff", SqlDbType.DateTime2).Value = end.UtcDateTime;
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) switch
        {
            1 => true,
            0 => false,
            _ => throw new InvalidOperationException("Logo 退役結果無法確認。")
        };
    }

    /// <summary>以短期 SQL 歸還前確認單一有條件更新。若交易結果不明，呼叫端只能讀回狀態。</summary>
    private async Task UpdateAssetAsync(string sql, AssetScope scope, Guid operationId, string suffix, string sha256,
        CancellationToken ct)
    {
        RequireLowerHex(suffix, 16);
        RequireLowerHex(sha256, 64);
        Validate(scope, operationId);
        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, sql, scope, operationId);
        command.Parameters.Add("@suffix", SqlDbType.Char, 16).Value = suffix;
        command.Parameters.Add("@sha256", SqlDbType.Char, 64).Value = sha256;
        if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not 1)
            throw new InvalidOperationException("Logo 登記、素材或提交狀態不符。");
    }

    /// <summary>以單次連線、命令和讀取器取得鍵約束的唯一資料列，再返回脫離 SQL 的純值。</summary>
    private async Task<TrackedLogoRegistration?> QueryAsync(AssetScope scope, Guid operationId, string sql, string? suffix,
        CancellationToken ct)
    {
        Validate(scope, operationId);
        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, sql, scope, operationId);
        if (suffix is not null) command.Parameters.Add("@suffix", SqlDbType.Char, 16).Value = suffix;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        var savedSuffix = reader.GetString(0);
        var digest = reader.IsDBNull(1) ? null : reader.GetString(1);
        var state = (TrackedLogoCommitState)reader.GetByte(2);
        RequireLowerHex(savedSuffix, 16);
        if (digest is not null) RequireLowerHex(digest, 64);
        if (!Enum.IsDefined(state) || (state != TrackedLogoCommitState.NotAttempted && digest is null))
            throw new InvalidOperationException("Logo 作業提交狀態無法確認。");
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Logo 登記作業識別重複。");
        return new TrackedLogoRegistration(savedSuffix, digest, state);
    }

    /// <summary>只接受上游已核對的好牧人產品、非空教會和伺服器作業識別。</summary>
    private static void Validate(AssetScope scope, Guid operationId)
    {
        ValidateScope(scope);
        if (operationId == Guid.Empty)
            throw new ArgumentException("Logo 登記作業識別無效。", nameof(operationId));
    }

    /// <summary>共用所有查詢的固定產品與正式教會邊界，沒有跨教會盤點模式。</summary>
    private static void ValidateScope(AssetScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.TenantId == Guid.Empty)
            throw new ArgumentException("Logo 登記範圍無效。", nameof(scope));
    }

    /// <summary>建立具固定命令期限及顯式型別的範圍參數，呼叫端是唯一命令 owner。</summary>
    private static SqlCommand CreateCommand(SqlConnection connection, string sql, AssetScope scope, Guid operationId)
    {
        var command = CreateScopedCommand(connection, sql, scope);
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        return command;
    }

    /// <summary>限制全部平台 SQL 存取只使用參數化的產品與教會，並設定有限命令期限。</summary>
    private static SqlCommand CreateScopedCommand(SqlConnection connection, string sql, AssetScope scope)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 5;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = scope.Product;
        command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = scope.TenantId;
        return command;
    }

    /// <summary>限制資料庫描述及尾碼只採固定長度的 ASCII 十六進位字元。</summary>
    private static void RequireLowerHex(string value, int length)
    {
        if (value is null || value.Length != length || value.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("Logo 追蹤摘要或尾碼無效。", nameof(value));
    }
}
