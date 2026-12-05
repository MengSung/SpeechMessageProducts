/*
檔案整體說明
目的與定位：為 G1-4 的 C-053 批次解除保存原作業宣告及 LINE 回執，沿用 C-012 平台資料庫及同 Channel 交易鎖。
主要功能與流程：從明確開始清理的原活動帳或已預留換版的前版取得資格，核對完整宮格數，依排序後的正式 ID
計算指紋。一筆原作業只有首個完成提交的呼叫可發起批次。若外部呼叫或回執寫入結果未明，只能讀回原紀錄。
回執可依原作業、原指紋和原值重存，沒有取得回執時不發出第二次批次。
使用邊界與維護：產品及組織由既有容量帳驗證，Channel、教會、原作業與宮格集須經上游權威驗證。
只保存範圍、指紋及供應商回執，隨容量帳保留以便追查。沒有憑證、使用者資料、快取或背景工作。
每次只開一組連線、命令及交易，命令上限五秒，等待交易及結果後逆序釋放。SQL 鎖不跨 LINE I/O。
取消或提交未確認時不得假定已取得發起權。LocalDB 驗證競爭、重送及跨範圍拒絕。
*/
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

internal sealed partial class SqlMenuCapacityStore
{
    private const string UnlinkSchemaSql = """
        CREATE TABLE dbo.Gs2MenuCapacityUnlink
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            OperationId uniqueidentifier NOT NULL,
            TargetHash binary(32) NOT NULL,
            RequestId varchar(128) COLLATE Latin1_General_100_BIN2 NULL,
            PRIMARY KEY (OrganizationId, ChannelId, TenantId, OperationId),
            FOREIGN KEY (OrganizationId, ChannelId)
                REFERENCES dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId)
        );
        """;

    private const string UnlinkBindingSql = ReadChannelSql + """

        IF @reserved IS NULL OR @reserved <> @targetCount OR
           (@cleanupStarted = 0 AND (@swapTenant IS NULL OR @swapTenant <> @tenant OR @swapPrevious <> @operation))
        BEGIN
            SELECT -1;
            RETURN;
        END;

        DECLARE @storedHash binary(32), @storedRequest varchar(128);
        SELECT @storedHash = TargetHash, @storedRequest = RequestId FROM dbo.Gs2MenuCapacityUnlink
        WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
          AND OperationId = @operation;
        IF @storedHash IS NOT NULL AND @storedHash <> @targetHash
        BEGIN
            SELECT -1;
            RETURN;
        END;
        """;

    private const string ClaimUnlinkSql = UnlinkBindingSql + """

        IF @storedHash IS NULL
        BEGIN
            INSERT dbo.Gs2MenuCapacityUnlink
                (OrganizationId, ChannelId, TenantId, OperationId, TargetHash)
            VALUES (@organization, @channel, @tenant, @operation, @targetHash);
            SELECT CAST('' AS varchar(128));
            RETURN;
        END;
        SELECT @storedRequest;
        """;

    private const string RecordUnlinkReceiptSql = UnlinkBindingSql + """

        IF @storedHash IS NULL OR
           (@storedRequest IS NOT NULL AND @storedRequest COLLATE Latin1_General_100_BIN2 <> @requestId)
        BEGIN
            SELECT -1;
            RETURN;
        END;

        UPDATE dbo.Gs2MenuCapacityUnlink SET RequestId = @requestId
        WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
          AND OperationId = @operation AND RequestId IS NULL;
        SELECT @requestId;
        """;

    /// <summary>核對原作業及完整目標後登記發起權，或讀回原發起權留下的 LINE 回執。</summary>
    /// <returns>只有第一次已提交的宣告能發起批次。未取得回執且不可發起時，呼叫者須保留宮格及容量。</returns>
    internal async Task<(bool Submit, string? RequestId)> GetOrClaimUnlinkAsync(JobScope scope, Guid channelId,
        Guid operationId, IReadOnlyCollection<string> targets, CancellationToken ct)
    {
        var requestId = await ExecuteUnlinkAsync(scope, channelId, operationId, targets, null, ClaimUnlinkSql, ct)
            .ConfigureAwait(false);
        return requestId == string.Empty ? (true, null) : (false, requestId);
    }

    /// <summary>將 LINE 回執接到已提交的相同宮格集。取消或異值碰撞時，不能從結果推測批次成功。</summary>
    internal async Task RecordUnlinkReceiptAsync(JobScope scope, Guid channelId, Guid operationId,
        IReadOnlyCollection<string> targets, string requestId, CancellationToken ct)
    {
        if (!IsValidUnlinkReceipt(requestId))
            throw new ArgumentException("The LINE unlink receipt is invalid.", nameof(requestId));

        _ = await ExecuteUnlinkAsync(scope, channelId, operationId, targets, requestId, RecordUnlinkReceiptSql, ct)
            .ConfigureAwait(false);
    }

    /// <summary>以固定 SQL 及既有 Channel 帳鎖保護宣告與回執。所有連線資源於外部傳輸前完成釋放。</summary>
    private async Task<string?> ExecuteUnlinkAsync(JobScope scope, Guid channelId, Guid operationId,
        IReadOnlyCollection<string> targets, string? requestId, string sql, CancellationToken ct)
    {
        var tenantId = RequireTenant(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(targets);
        ct.ThrowIfCancellationRequested();
        ValidateQuantity(targets.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            if (!MenuBuildSession.IsProviderId(target) || !ids.Add(target) || ids.Count > MaximumChurchMenus)
                throw new ArgumentException("The menu unlink targets are invalid.", nameof(targets));
        }
        if (ids.Count != targets.Count)
            throw new ArgumentException("The menu unlink targets changed during validation.", nameof(targets));

        // 正式 ID 僅含 ASCII 字母、數字及連字號，換行作為邊界不會混淆不同的有序集合。
        var targetHash = SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', ids.Order(StringComparer.Ordinal))));
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        command.CommandText = sql;
        command.Parameters.Add("@organization", SqlDbType.UniqueIdentifier).Value = organizationId;
        command.Parameters.Add("@channel", SqlDbType.UniqueIdentifier).Value = channelId;
        command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = tenantId;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@targetCount", SqlDbType.Int).Value = ids.Count;
        command.Parameters.Add("@targetHash", SqlDbType.Binary, 32).Value = targetHash;
        command.Parameters.Add("@requestId", SqlDbType.VarChar, 128).Value = (object?)requestId ?? DBNull.Value;

        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (result is not DBNull && result is not string { Length: 0 } && !IsValidUnlinkReceipt(result as string))
            throw new InvalidOperationException("The menu unlink ledger is unavailable or conflicts with the operation.");

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return result as string;
    }

    /// <summary>僅接受 LINE 回執契約允許的 ASCII 格式，避免錯誤值進入資料庫或進度查詢。</summary>
    private static bool IsValidUnlinkReceipt(string? requestId) =>
        requestId is { Length: > 0 and <= 128 } && requestId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
