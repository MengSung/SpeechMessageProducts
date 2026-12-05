/*
檔案整體說明
目的與定位：好牧人 2.0 G1-4 的 C-012 宮格容量帳，讓不同 Host 對同一個 Channel 與教會共用活動及換版容量。
主要功能與流程：以固定 SQL 資料表記錄 Channel 已用張數及教會的作業明細。交易序列化同一 Channel 的帳務，
用帶 Channel 與教會上限的單一條件式 UPDATE 扣額，且與唯一作業明細一同提交。相同作業於歸還前重試，
使用原有額度。每 Channel 由唯一鍵限制一筆換版暫存，並先保留轉入活動帳所需差額。確認舊版清理後才在
同一交易將新版轉入活動帳；確認新版清理後取消只釋放暫存。已清理作業的識別在同筆交易記錄為終止，
拒絕延遲重送。獨立清理在首次刪除前先持久標記，使清理延期時仍禁止重建並保留容量。
換版與清理依組織、Channel 及教會讀回原作業，晚到的換版重送沿用終止帳保存的前版。
獨立清理保留命令與原作業（含已確認空帳）的對應，舊命令不能改選後來建立的宮格。
依同一組四段鍵讀取活動作業張數，供換版、刪除及單人切換核對 D365 是否回傳完整版本。
單人切換只讀唯一活動作業，已開始清理或正在換版的教會不能選入待掛載版本。
平台保留與換版預算獨立，帳未初始化時拒絕操作。初始化入口先驗固定組織及維運範圍，
只有已對帳的同 Channel 盤點可交給 SQL。
部署首次安裝由已授權維運入口執行，在同一資料庫交易保護容量表、C-053 回執表及版本標記，既有第一版只新增回執表。一般宮格工作只使用已安裝的資料表。
驗收基線以唯讀交易核對同一套作業與張數，偵測未建帳、換版暫存、待清理或總數漂移。
信任邊界與生命週期：固定組織由 Host 提供，F4 操作層仍須從權威來源重驗教會與 Channel。本檔不授權任何
LINE 動作。只接受已比對既有宮格的 Channel 帳，由外層負責完成後續部署與盤點。執行個體只借用工廠，
每次擁有一條連線、一個有界命令及一個交易，await 完成後逆序釋放。失敗或取消回滾，確認結果未知時按原作業
重跑。帳上容量在 LINE 已確認不存在前持續保留，歸還前應先使工作無法再建立宮格。無計時器、Session、
快取、背景清理或記憶體計數。終止帳僅保存組織、Channel、教會與作業 GUID，隨該 Channel 的帳保留，
在仍可能接收舊工作時不得刪除。首次初始化只接受外層已核對的有界盤點，並原子新增完整活動帳。
LocalDB 測試檢查盤點、跨連線競爭、重送、隔離與清理，驗證不涵蓋實機。
*/
using System.Data;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>已核對的活動宮格組盤點明細，供單次 Channel 初始化使用，僅含正式識別與張數。</summary>
/// <param name="TenantId">由權威帳確認的教會識別。</param>
/// <param name="OperationId">與後續換版和清理共用的穩定宮格組作業識別。</param>
/// <param name="Quantity">盤點確認且仍占用容量的活動宮格張數。</param>
internal readonly record struct MenuCapacityInventoryItem(Guid TenantId, Guid OperationId, int Quantity);

/// <summary>依權威工作範圍更新活動及換版帳。借用部署工廠，每次呼叫產生單次持有的新連線。</summary>
internal sealed partial class SqlMenuCapacityStore : IMenuBuildCapacity
{
    private const int MaximumChurchMenus = 12;

    /// <summary>
    /// 平台 SQL 資料庫的容量帳結構，部署端在受控初始化階段建立。Channel 列建立前須核對外部帳，
    /// 不可在一般宮格作業中從空帳推定實際佔用量為零。
    /// </summary>
    private const string SchemaSql = """
        CREATE TABLE dbo.Gs2MenuCapacityChannel
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            Used int NOT NULL CHECK (Used BETWEEN 0 AND 1000),
            PRIMARY KEY (OrganizationId, ChannelId)
        );
        CREATE TABLE dbo.Gs2MenuCapacityReservation
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            OperationId uniqueidentifier NOT NULL,
            Quantity int NOT NULL CHECK (Quantity BETWEEN 1 AND 12),
            CleanupStarted bit NOT NULL DEFAULT (0),
            PRIMARY KEY (OrganizationId, ChannelId, TenantId, OperationId),
            FOREIGN KEY (OrganizationId, ChannelId)
                REFERENCES dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId)
        );
        CREATE TABLE dbo.Gs2MenuCapacitySwap
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            PreviousOperationId uniqueidentifier NOT NULL,
            ReplacementOperationId uniqueidentifier NOT NULL,
            Quantity int NOT NULL CHECK (Quantity BETWEEN 1 AND 12),
            Growth int NOT NULL CHECK (Growth BETWEEN 0 AND 12),
            CHECK (PreviousOperationId <> ReplacementOperationId),
            PRIMARY KEY (OrganizationId, ChannelId),
            FOREIGN KEY (OrganizationId, ChannelId, TenantId, PreviousOperationId)
                REFERENCES dbo.Gs2MenuCapacityReservation (OrganizationId, ChannelId, TenantId, OperationId)
        );
        CREATE TABLE dbo.Gs2MenuCapacityRetiredOperation
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            OperationId uniqueidentifier NOT NULL,
            SuccessorOperationId uniqueidentifier NULL,
            SuccessorQuantity int NULL,
            CHECK ((SuccessorOperationId IS NULL AND SuccessorQuantity IS NULL) OR
                   (SuccessorOperationId IS NOT NULL AND SuccessorQuantity IS NOT NULL AND
                    SuccessorQuantity BETWEEN 1 AND 12 AND SuccessorOperationId <> OperationId)),
            PRIMARY KEY (OrganizationId, ChannelId, TenantId, OperationId),
            FOREIGN KEY (OrganizationId, ChannelId)
                REFERENCES dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId)
        );
        CREATE TABLE dbo.Gs2MenuCapacityCleanupTarget
        (
            OrganizationId uniqueidentifier NOT NULL,
            ChannelId uniqueidentifier NOT NULL,
            TenantId uniqueidentifier NOT NULL,
            CommandId uniqueidentifier NOT NULL,
            OperationId uniqueidentifier NULL,
            PRIMARY KEY (OrganizationId, ChannelId, TenantId, CommandId),
            FOREIGN KEY (OrganizationId, ChannelId)
                REFERENCES dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId)
        );
        """;

    private const string InstallSchemaSql = """
        DECLARE @lockResult int;
        EXEC @lockResult = sys.sp_getapplock @Resource = N'GoodShepherd2.MenuCapacity.Schema',
            @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 3000;
        IF @lockResult < 0
        BEGIN
            SELECT -3;
            RETURN;
        END;

        DECLARE @present int = (
            SELECT COUNT(*) FROM sys.tables
            WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN (
                N'Gs2MenuCapacityChannel', N'Gs2MenuCapacityReservation', N'Gs2MenuCapacitySwap',
                N'Gs2MenuCapacityRetiredOperation', N'Gs2MenuCapacityCleanupTarget')
        );
        DECLARE @version int = (
            SELECT TRY_CONVERT(int, value) FROM sys.extended_properties
            WHERE class = 1 AND major_id = OBJECT_ID(N'dbo.Gs2MenuCapacityChannel', N'U') AND minor_id = 0
                AND name = N'Gs2MenuCapacitySchemaVersion'
        );
        DECLARE @unlinkTable bit = CASE WHEN OBJECT_ID(N'dbo.Gs2MenuCapacityUnlink') IS NULL THEN 0 ELSE 1 END;
        IF @present = 5 AND @version = 2 AND OBJECT_ID(N'dbo.Gs2MenuCapacityUnlink', N'U') IS NOT NULL
        BEGIN
            SELECT 0;
            RETURN;
        END;
        IF @unlinkTable = 1 OR (@present <> 0 AND (@present <> 5 OR ISNULL(@version, 0) <> 1))
        BEGIN
            SELECT -3;
            RETURN;
        END;
        IF @present = 0
        BEGIN
        """ + "\n" + SchemaSql + "\n" + """
        EXEC sys.sp_addextendedproperty @name = N'Gs2MenuCapacitySchemaVersion', @value = 1,
            @level0type = N'SCHEMA', @level0name = N'dbo',
            @level1type = N'TABLE', @level1name = N'Gs2MenuCapacityChannel';
        END;
        """ + "\n" + UnlinkSchemaSql + "\n" + """
        EXEC sys.sp_updateextendedproperty @name = N'Gs2MenuCapacitySchemaVersion', @value = 2,
            @level0type = N'SCHEMA', @level0name = N'dbo',
            @level1type = N'TABLE', @level1name = N'Gs2MenuCapacityChannel';
        SELECT 1;
        """;

    private const string InitializeSql = """
        IF EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityChannel WITH (UPDLOCK, HOLDLOCK)
            WHERE OrganizationId = @organization AND ChannelId = @channel
        )
        BEGIN
            SELECT 0;
            RETURN;
        END;

        INSERT dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId, Used)
        VALUES (@organization, @channel, @total);
        INSERT dbo.Gs2MenuCapacityReservation (OrganizationId, ChannelId, TenantId, OperationId, Quantity)
        SELECT @organization, @channel, Item.value('@tenant[1]', 'uniqueidentifier'),
               Item.value('@operation[1]', 'uniqueidentifier'), Item.value('@quantity[1]', 'int')
        FROM @inventory.nodes('/inventory/entry') AS Entries(Item);
        SELECT CASE WHEN @@ROWCOUNT = @entryCount THEN 1 ELSE -3 END;
        """;

    // 鎖只涵蓋持久帳交易，確保重送、歸還及額度更新遵守同一列的寫入順序。鎖內無遠端 I/O。
    private const string ReadChannelSql = """
        DECLARE @used int = (
            SELECT Used FROM dbo.Gs2MenuCapacityChannel WITH (UPDLOCK, HOLDLOCK)
            WHERE OrganizationId = @organization AND ChannelId = @channel
        );
        IF @used IS NULL
        BEGIN
            SELECT -1;
            RETURN;
        END;

        DECLARE @reserved int, @cleanupStarted bit;
        SELECT @reserved = Quantity, @cleanupStarted = CleanupStarted
        FROM dbo.Gs2MenuCapacityReservation
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND TenantId = @tenant AND OperationId = @operation;

        DECLARE @swapTenant uniqueidentifier, @swapPrevious uniqueidentifier, @swapReplacement uniqueidentifier;
        DECLARE @swapQuantity int, @swapGrowth int = 0;
        SELECT @swapTenant = TenantId, @swapPrevious = PreviousOperationId, @swapReplacement = ReplacementOperationId,
               @swapQuantity = Quantity, @swapGrowth = Growth
        FROM dbo.Gs2MenuCapacitySwap
        WHERE OrganizationId = @organization AND ChannelId = @channel;
        """;

    private const string ReadTenantUsageSql = """

        DECLARE @tenantUsed int = (
            SELECT COALESCE(SUM(Quantity), 0)
            FROM dbo.Gs2MenuCapacityReservation
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
        );
        """;

    private const string RejectRetiredSql = """

        IF EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityRetiredOperation
            WHERE OrganizationId = @organization AND ChannelId = @channel
              AND TenantId = @tenant AND OperationId = @operation
        )
        BEGIN
            SELECT 2;
            RETURN;
        END;
        """;

    private const string RetireOperationSql = """

        INSERT dbo.Gs2MenuCapacityRetiredOperation
            (OrganizationId, ChannelId, TenantId, OperationId, SuccessorOperationId, SuccessorQuantity)
        VALUES (@organization, @channel, @tenant, @retiredOperation, @successor, @successorQuantity);
        SELECT 1;
        """;

    private const string ReserveSql = ReadChannelSql + RejectRetiredSql + """

        IF @reserved IS NOT NULL
        BEGIN
            SELECT CASE WHEN @cleanupStarted = 1 THEN 2
                        WHEN @reserved = @quantity THEN 1 ELSE -2 END;
            RETURN;
        END;

        IF @swapTenant = @tenant AND @swapReplacement = @operation
        BEGIN
            SELECT -2;
            RETURN;
        END;
        """ + ReadTenantUsageSql + """

        UPDATE dbo.Gs2MenuCapacityChannel
        SET Used = Used + @quantity
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND Used + @swapGrowth <= @channelLimit - @quantity
          AND @tenantUsed + CASE WHEN @swapTenant = @tenant THEN @swapGrowth ELSE 0 END <= @churchLimit - @quantity;
        IF @@ROWCOUNT = 0
        BEGIN
            SELECT 0;
            RETURN;
        END;

        INSERT dbo.Gs2MenuCapacityReservation (OrganizationId, ChannelId, TenantId, OperationId, Quantity)
        VALUES (@organization, @channel, @tenant, @operation, @quantity);
        SELECT 1;
        """;

    private const string CleanupEligibilitySql = ReadChannelSql + RejectRetiredSql + """

        IF @swapTenant = @tenant AND (@swapPrevious = @operation OR @swapReplacement = @operation)
        BEGIN
            SELECT 0;
            RETURN;
        END;
        """;

    private const string ReadOperationTargetSql = """
        IF NOT EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityChannel
            WHERE OrganizationId = @organization AND ChannelId = @channel
        )
        BEGIN
            SELECT CAST(NULL AS uniqueidentifier) AS OperationId;
            RETURN;
        END;

        IF @intent IS NOT NULL AND EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityRetiredOperation
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
                AND SuccessorOperationId = @intent
        )
        BEGIN
            SELECT TOP (2) OperationId FROM dbo.Gs2MenuCapacityRetiredOperation
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
                AND SuccessorOperationId = @intent;
            RETURN;
        END;

        IF EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacitySwap
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
        )
        BEGIN
            IF @intent IS NULL OR NOT EXISTS (
                SELECT 1 FROM dbo.Gs2MenuCapacitySwap
                WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
                    AND ReplacementOperationId = @intent
            )
            BEGIN
                SELECT CAST(NULL AS uniqueidentifier) AS OperationId;
                RETURN;
            END;

            SELECT PreviousOperationId FROM dbo.Gs2MenuCapacitySwap
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
                AND ReplacementOperationId = @intent;
            RETURN;
        END;

        SELECT TOP (2) OperationId FROM dbo.Gs2MenuCapacityReservation
        WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
            AND CleanupStarted = 0;
        """;

    private const string BindCleanupTargetSql = """
        SET NOCOUNT ON;
        -- 與額度寫入共用 Channel 鎖順序。先看完成或正在進行的命令，再決定能否選新目標。
        IF NOT EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityChannel WITH (UPDLOCK, HOLDLOCK)
            WHERE OrganizationId = @organization AND ChannelId = @channel
        )
        BEGIN
            SELECT CAST(NULL AS uniqueidentifier) AS OperationId;
            RETURN;
        END;

        IF NOT EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityCleanupTarget
            WHERE OrganizationId = @organization AND ChannelId = @channel
                AND TenantId = @tenant AND CommandId = @intent
        )
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.Gs2MenuCapacitySwap
                WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
            )
            BEGIN
                SELECT CAST(NULL AS uniqueidentifier) AS OperationId;
                RETURN;
            END;

            DECLARE @targets TABLE (OperationId uniqueidentifier NOT NULL);
            INSERT @targets SELECT TOP (2) OperationId FROM dbo.Gs2MenuCapacityReservation
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant;
            IF (SELECT COUNT(*) FROM @targets) > 1
            BEGIN
                SELECT CAST(NULL AS uniqueidentifier) AS OperationId;
                RETURN;
            END;

            INSERT dbo.Gs2MenuCapacityCleanupTarget (OrganizationId, ChannelId, TenantId, CommandId, OperationId)
            VALUES (@organization, @channel, @tenant, @intent, (SELECT OperationId FROM @targets));
        END;

        SELECT OperationId FROM dbo.Gs2MenuCapacityCleanupTarget
        WHERE OrganizationId = @organization AND ChannelId = @channel
            AND TenantId = @tenant AND CommandId = @intent AND OperationId IS NOT NULL;
        """;

    private const string BeginCleanupSql = CleanupEligibilitySql + """

        UPDATE dbo.Gs2MenuCapacityReservation
        SET CleanupStarted = 1
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND TenantId = @tenant AND OperationId = @operation;
        SELECT CASE WHEN @@ROWCOUNT = 1 THEN 1 ELSE -3 END;
        """;

    private const string ReleaseSql = CleanupEligibilitySql + """

        IF @reserved IS NULL
        BEGIN
            SELECT 0;
            RETURN;
        END;

        UPDATE dbo.Gs2MenuCapacityChannel
        SET Used = Used - @reserved
        WHERE OrganizationId = @organization AND ChannelId = @channel AND Used >= @reserved;
        IF @@ROWCOUNT <> 1
        BEGIN
            SELECT -3;
            RETURN;
        END;

        DELETE dbo.Gs2MenuCapacityReservation
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND TenantId = @tenant AND OperationId = @operation;
        IF @@ROWCOUNT <> 1
        BEGIN
            SELECT -3;
            RETURN;
        END;
        DECLARE @retiredOperation uniqueidentifier = @operation;
        DECLARE @successor uniqueidentifier = NULL, @successorQuantity int = NULL;
        """ + RetireOperationSql;

    private const string ReserveSwapSql = ReadChannelSql + RejectRetiredSql + """

        IF EXISTS (
            SELECT 1 FROM dbo.Gs2MenuCapacityRetiredOperation
            WHERE OrganizationId = @organization AND ChannelId = @channel AND TenantId = @tenant
              AND OperationId = @previous AND SuccessorOperationId = @operation
              AND SuccessorQuantity = @quantity
        )
        BEGIN
            SELECT 3;
            RETURN;
        END;
        IF @swapTenant = @tenant AND @swapReplacement = @operation
        BEGIN
            SELECT CASE WHEN @swapPrevious = @previous AND @swapQuantity = @quantity THEN 1 ELSE -2 END;
            RETURN;
        END;
        IF @reserved IS NOT NULL
        BEGIN
            SELECT -2;
            RETURN;
        END;
        IF @swapTenant IS NOT NULL
        BEGIN
            SELECT 0;
            RETURN;
        END;

        DECLARE @previousQuantity int = (
            SELECT Quantity FROM dbo.Gs2MenuCapacityReservation
            WHERE OrganizationId = @organization AND ChannelId = @channel
              AND TenantId = @tenant AND OperationId = @previous AND CleanupStarted = 0
        );
        IF @previousQuantity IS NULL OR @used < @previousQuantity
        BEGIN
            SELECT -3;
            RETURN;
        END;
        """ + ReadTenantUsageSql + """

        -- 暫存上限限制換版期間的實體張數，活動差額預留限制完成換版後的活動張數。
        DECLARE @growth int = CASE WHEN @quantity > @previousQuantity THEN @quantity - @previousQuantity ELSE 0 END;
        INSERT dbo.Gs2MenuCapacitySwap
            (OrganizationId, ChannelId, TenantId, PreviousOperationId, ReplacementOperationId, Quantity, Growth)
        SELECT @organization, @channel, @tenant, @previous, @operation, @quantity, @growth
        WHERE @quantity <= @swapLimit
          AND @used + @growth <= @channelLimit
          AND @tenantUsed + @growth <= @churchLimit;
        SELECT @@ROWCOUNT;
        """;

    private const string ReadOwnedSwapSql = ReadChannelSql + """

        IF @swapTenant IS NULL OR @swapTenant <> @tenant OR @swapPrevious <> @previous OR @swapReplacement <> @operation
        BEGIN
            SELECT 0;
            RETURN;
        END;
        """;

    private const string DeleteOwnedSwapSql = """

        DELETE dbo.Gs2MenuCapacitySwap
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND TenantId = @tenant AND PreviousOperationId = @previous AND ReplacementOperationId = @operation;
        IF @@ROWCOUNT <> 1
        BEGIN
            SELECT -3;
            RETURN;
        END;
        """;

    private const string CompleteSwapSql = ReadOwnedSwapSql + """

        IF @reserved IS NOT NULL
        BEGIN
            SELECT -2;
            RETURN;
        END;
        DECLARE @previousQuantity int = (
            SELECT Quantity FROM dbo.Gs2MenuCapacityReservation
            WHERE OrganizationId = @organization AND ChannelId = @channel
              AND TenantId = @tenant AND OperationId = @previous
        );
        """ + ReadTenantUsageSql + """

        UPDATE dbo.Gs2MenuCapacityChannel
        SET Used = Used - @previousQuantity + @swapQuantity
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND Used >= @previousQuantity
          AND Used - @previousQuantity + @swapQuantity <= @channelLimit
          AND @tenantUsed - @previousQuantity + @swapQuantity <= @churchLimit;
        IF @@ROWCOUNT <> 1
        BEGIN
            SELECT -3;
            RETURN;
        END;
        """ + DeleteOwnedSwapSql + """

        -- 先解除同一交易內的前版外鍵，再將其活動帳轉給新版。任一失敗會復原暫存與原帳。
        UPDATE dbo.Gs2MenuCapacityReservation
        SET OperationId = @operation, Quantity = @swapQuantity
        WHERE OrganizationId = @organization AND ChannelId = @channel
          AND TenantId = @tenant AND OperationId = @previous;
        IF @@ROWCOUNT <> 1
        BEGIN
            SELECT -3;
            RETURN;
        END;
        DECLARE @retiredOperation uniqueidentifier = @previous;
        DECLARE @successor uniqueidentifier = @operation, @successorQuantity int = @swapQuantity;
        """ + RetireOperationSql;

    private const string AbortSwapSql = ReadOwnedSwapSql + DeleteOwnedSwapSql + """

        DECLARE @retiredOperation uniqueidentifier = @operation;
        DECLARE @successor uniqueidentifier = NULL, @successorQuantity int = NULL;
        """ + RetireOperationSql;

    private readonly Guid organizationId;
    private readonly Func<SqlConnection> createConnection;
    private readonly int activeChannelLimit;
    private readonly int churchLimit;
    private readonly int swapLimit;

    /// <summary>固定部署留給共用宮格的上限。初始化時超過此值的現況須先核對與處理。</summary>
    internal int SystemReservedMenus { get; }

    /// <summary>擷取已驗證的 Host 限額快照，從活動容量扣除系統保留與單一換版預算。</summary>
    /// <param name="organizationId">Host 已驗證的固定組織 ID。</param>
    /// <param name="createConnection">生成短命連線的工廠。呼叫者需提供已驗證的獨立平台 SQL 連線與有界連線設定。</param>
    /// <param name="options">此 Host 的部署設定，不使用任何教會提供的數量上限。</param>
    internal SqlMenuCapacityStore(Guid organizationId, Func<SqlConnection> createConnection, MenuSetBudgetOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(organizationId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(createConnection);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsValid() || options.PerChurchLimit > MaximumChurchMenus)
            throw new ArgumentException("The deployed menu capacity is invalid.", nameof(options));

        this.organizationId = organizationId;
        this.createConnection = createConnection;
        SystemReservedMenus = options.SystemReservedMenus;
        activeChannelLimit = options.ChannelBudget - SystemReservedMenus - options.SwapTemporaryMenus;
        churchLimit = options.PerChurchLimit;
        swapLimit = options.SwapTemporaryMenus;
    }

    /// <summary>
    /// 在組織級維運範圍安裝容量帳資料表。呼叫端持有測試平台 SQL 鎖，且連線工廠已由 Host 固定。
    /// SQL 交易鎖只用於序列化部署，會隨提交或回滾釋放。只接受完整第一版並新增 C-053 表，拒絕未知版本或不完整舊帳。
    /// </summary>
    /// <returns>本次完整安裝或升版為 true，既有第二版且資料表齊備為 false。</returns>
    internal async Task<bool> InstallSchemaAsync(JobScope scope, CancellationToken ct)
    {
        VerifyInitializationScope(scope);
        ct.ThrowIfCancellationRequested();
        return await ExecuteAsync(InstallSchemaSql, ct).ConfigureAwait(false) == MenuCapacityDecision.Reserved;
    }

    /// <summary>
    /// 一次性建立單一 Channel 的活動帳。呼叫者須先阻止此 Channel 的寫入，並核對同一部署組織的
    /// LINE 盤點與權威宮格組。空盤點須有零活動宮格的證據。已初始化時回傳 false 且保留原帳。
    /// </summary>
    /// <remarks>拒絕重複穩定識別、空識別及超額，驗證完成才開線。盤點內容只保留至本次 SQL 命令結束。</remarks>
    internal async Task<bool> InitializeChannelAsync(Guid channelId, IReadOnlyList<MenuCapacityInventoryItem> inventory,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(inventory);
        cancellationToken.ThrowIfCancellationRequested();
        var entryCount = inventory.Count;
        if (entryCount > activeChannelLimit)
            throw new ArgumentException("The menu inventory exceeds the Channel budget.", nameof(inventory));

        var total = 0;
        var identities = new HashSet<(Guid Tenant, Guid Operation)>();
        var tenantTotals = new Dictionary<Guid, int>();
        var entries = new XElement("inventory");
        for (var index = 0; index < entryCount; index++)
        {
            var item = inventory[index];
            if (item.TenantId == Guid.Empty || item.OperationId == Guid.Empty ||
                item.Quantity < 1 || item.Quantity > churchLimit ||
                !identities.Add((item.TenantId, item.OperationId)))
                throw new ArgumentException("The menu inventory contains an invalid or duplicate entry.", nameof(inventory));

            var tenantTotal = tenantTotals.GetValueOrDefault(item.TenantId) + item.Quantity;
            total += item.Quantity;
            if (tenantTotal > churchLimit || total > activeChannelLimit)
                throw new ArgumentException("The menu inventory exceeds the church or Channel budget.", nameof(inventory));

            tenantTotals[item.TenantId] = tenantTotal;
            entries.Add(new XElement("entry", new XAttribute("tenant", item.TenantId.ToString("D")),
                new XAttribute("operation", item.OperationId.ToString("D")), new XAttribute("quantity", item.Quantity)));
        }

        return await ExecuteAsync(InitializeSql, cancellationToken,
            new SqlParameter("@organization", SqlDbType.UniqueIdentifier) { Value = organizationId },
            new SqlParameter("@channel", SqlDbType.UniqueIdentifier) { Value = channelId },
            new SqlParameter("@total", SqlDbType.Int) { Value = total },
            new SqlParameter("@entryCount", SqlDbType.Int) { Value = entryCount },
            new SqlParameter("@inventory", SqlDbType.Xml) { Value = entries.ToString(SaveOptions.DisableFormatting) })
            .ConfigureAwait(false) == MenuCapacityDecision.Reserved;
    }

    /// <summary>
    /// 以單次唯讀 SQL 交易對照權威的 Channel 宮格活動帳。呼叫端須持有驗收窗口的寫入隔離，
    /// 本方法只確認容量帳內沒有換版、清理中狀態或未預期的作業，也不刪除保留的終止紀錄。
    /// </summary>
    internal async Task VerifyQuiescentInventoryAsync(JobScope scope, Guid channelId,
        IReadOnlyList<MenuCapacityInventoryItem> inventory, CancellationToken ct)
    {
        VerifyInitializationScope(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(inventory);
        ct.ThrowIfCancellationRequested();
        if (inventory.Count > activeChannelLimit)
            throw InvalidQuiescentInventory();

        var expected = new Dictionary<Guid, MenuCapacityInventoryItem>();
        var total = 0;
        foreach (var item in inventory)
        {
            if (item.TenantId == Guid.Empty || item.OperationId == Guid.Empty ||
                item.Quantity < 1 || item.Quantity > churchLimit || !expected.TryAdd(item.TenantId, item))
                throw InvalidQuiescentInventory();
            total += item.Quantity;
        }
        if (total > activeChannelLimit)
            throw InvalidQuiescentInventory();

        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection
            .BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT TOP (@limit) channel.Used,
                CAST(CASE WHEN swap.ChannelId IS NULL THEN 0 ELSE 1 END AS bit),
                reservation.TenantId, reservation.OperationId, reservation.Quantity, reservation.CleanupStarted
            FROM dbo.Gs2MenuCapacityChannel AS channel
            LEFT JOIN dbo.Gs2MenuCapacitySwap AS swap
                ON swap.OrganizationId = channel.OrganizationId AND swap.ChannelId = channel.ChannelId
            LEFT JOIN dbo.Gs2MenuCapacityReservation AS reservation
                ON reservation.OrganizationId = channel.OrganizationId AND reservation.ChannelId = channel.ChannelId
            WHERE channel.OrganizationId = @organization AND channel.ChannelId = @channel;
            """;
        command.Parameters.Add("@organization", SqlDbType.UniqueIdentifier).Value = organizationId;
        command.Parameters.Add("@channel", SqlDbType.UniqueIdentifier).Value = channelId;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = expected.Count + 1;
        await using (var rows = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await rows.ReadAsync(ct).ConfigureAwait(false))
                throw InvalidQuiescentInventory();
            do
            {
                if (rows.GetInt32(0) != total || rows.GetBoolean(1))
                    throw InvalidQuiescentInventory();
                if (rows.IsDBNull(2))
                {
                    if (total != 0)
                        throw InvalidQuiescentInventory();
                    continue;
                }
                if (rows.GetBoolean(5) || !expected.Remove(rows.GetGuid(2), out var item) ||
                    item.OperationId != rows.GetGuid(3) || item.Quantity != rows.GetInt32(4))
                    throw InvalidQuiescentInventory();
            } while (await rows.ReadAsync(ct).ConfigureAwait(false));
        }
        if (expected.Count != 0)
            throw InvalidQuiescentInventory();
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>固定基線拒絕訊息，診斷不包含異教會或作業識別。</summary>
    private static InvalidOperationException InvalidQuiescentInventory() =>
        new("The menu capacity ledger does not match the quiescent Channel inventory.");

    /// <summary>為尚未建立的活動宮格取得整組額度。回傳 false 時外層不得呼叫 LINE 建立 API。</summary>
    /// <remarks>同一教會、Channel、作業與張數的重試沿用原帳，已終止的作業一律拒絕。作業 ID 由權威工作產生。</remarks>
    internal async Task<bool> TryReserveAsync(JobScope scope, Guid channelId, Guid operationId, int quantity,
        CancellationToken cancellationToken) =>
        await ReserveForBuildAsync(scope, channelId, operationId, quantity, cancellationToken).ConfigureAwait(false) ==
        MenuCapacityDecision.Reserved;

    /// <summary>在已核對的 Channel 閘門內讀回唯一目標。換版的重送依終止帳及暫存帳優先選回原版。</summary>
    /// <param name="scope">伺服器已確認的產品、組織及教會。</param>
    /// <param name="channelId">F4 權威查詢確認的 Channel。</param>
    /// <param name="replacement">換版使用原新作業識別，獨立清理為 null。</param>
    /// <param name="ct">借用工作權杖，讀取結束前確定歸還命令、連線及交易。</param>
    /// <returns>唯一的已確認原作業識別，已確認無目標才回 null。</returns>
    internal Task<Guid?> ReadOperationTargetAsync(JobScope scope, Guid channelId, Guid? replacement,
        CancellationToken ct) => LookupTargetAsync(scope, channelId, replacement, ReadOperationTargetSql, ct);

    /// <summary>提供 F4 已重驗範圍的換版作業查詢，精確延用暫存或已轉正的原作業。</summary>
    public Task<Guid?> ReadSwapTargetAsync(JobScope scope, Guid channelId, Guid replacementOperationId, CancellationToken ct) =>
        ReadOperationTargetAsync(scope, channelId, replacementOperationId, ct);

    /// <summary>在 Channel 閘門內讀取唯一可用的活動作業。換版未轉正或活動帳不唯一時拒絕。</summary>
    public Task<Guid?> ReadSwitchTargetAsync(JobScope scope, Guid channelId, CancellationToken ct) =>
        ReadOperationTargetAsync(scope, channelId, null, ct);

    /// <summary>鎖定獨立清理命令第一次選到的作業，並保留已確認無目標的結果。提交不明時以原命令重讀。</summary>
    /// <param name="scope">F4 已確認的產品、組織及教會。</param>
    /// <param name="channelId">F4 已在閘門內重驗的正式 Channel。</param>
    /// <param name="cleanupCommand">獨立清理命令的原伺服器作業識別。</param>
    /// <param name="ct">借用工作權杖，並等待待執行交易完成或回滾。</param>
    public Task<Guid?> BindCleanupTargetAsync(JobScope scope, Guid channelId, Guid cleanupCommand, CancellationToken ct) =>
        LookupTargetAsync(scope, channelId, cleanupCommand, BindCleanupTargetSql, ct);

    /// <summary>在 F4 已持有 Channel 閘門時取得固定活動作業的張數。使用單次唯讀 SQL 連線，
    /// 只在組織、Channel、教會與作業全部匹配時回傳。無活動列的終止重送不得進入清理。</summary>
    public async Task<int> ReadActiveQuantityAsync(JobScope scope, Guid channelId, Guid operationId, CancellationToken ct)
    {
        var tenant = RequireTenant(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        ct.ThrowIfCancellationRequested();
        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT Quantity FROM dbo.Gs2MenuCapacityReservation
            WHERE OrganizationId = @organization AND ChannelId = @channel
              AND TenantId = @tenant AND OperationId = @operation;
            """;
        command.Parameters.Add("@organization", SqlDbType.UniqueIdentifier).Value = organizationId;
        command.Parameters.Add("@channel", SqlDbType.UniqueIdentifier).Value = channelId;
        command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = tenant;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        var quantity = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (quantity is not int count || count is < 1 or > MaximumChurchMenus)
            throw new InvalidOperationException("The menu capacity ledger has no matching active quantity.");
        return count;
    }

    /// <summary>在單一有界 SQL 交易確認目標，空結果與 SQL 回報的歸屬衝突分開處理。</summary>
    private async Task<Guid?> LookupTargetAsync(JobScope scope, Guid channelId, Guid? intent, string sql,
        CancellationToken ct)
    {
        var tenant = RequireTenant(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        if (intent == Guid.Empty)
            throw new ArgumentOutOfRangeException(nameof(intent));
        ct.ThrowIfCancellationRequested();

        await using var connection = createConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection
            .BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        command.CommandText = sql;
        command.Parameters.Add(new SqlParameter("@organization", SqlDbType.UniqueIdentifier) { Value = organizationId });
        command.Parameters.Add(new SqlParameter("@channel", SqlDbType.UniqueIdentifier) { Value = channelId });
        command.Parameters.Add(new SqlParameter("@tenant", SqlDbType.UniqueIdentifier) { Value = tenant });
        command.Parameters.Add(new SqlParameter("@intent", SqlDbType.UniqueIdentifier) { Value = (object?)intent ?? DBNull.Value });

        Guid? result = null;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0))
                    throw new InvalidOperationException("The menu capacity ledger is unavailable or conflicts with the operation.");
                var id = reader.GetGuid(0);
                if (id == Guid.Empty || id == intent || await reader.ReadAsync(ct).ConfigureAwait(false))
                    throw new InvalidOperationException("The menu capacity operation target is not unique.");
                result = id;
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>原子預留整組活動容量，另報告終止作業，讓工作處理器可正常結束遲到的重播。</summary>
    public Task<MenuCapacityDecision> ReserveForBuildAsync(JobScope scope, Guid channelId, Guid operationId, int quantity,
        CancellationToken cancellationToken)
    {
        ValidateQuantity(quantity);
        return UpdateAsync(scope, channelId, operationId, ReserveSql, cancellationToken, quantity);
    }

    /// <summary>外層已證明整組宮格不存在且禁止作業恢復建立時，才可歸還容量。重複歸還回傳 false。</summary>
    /// <remarks>未知的 LINE 回覆、一般取消與暫時失敗均不得呼叫此方法。已發布的活動宮格仍需佔用容量。</remarks>
    public async Task<bool> ReleaseAfterCleanupAsync(JobScope scope, Guid channelId, Guid operationId,
        CancellationToken cancellationToken) =>
        await UpdateAsync(scope, channelId, operationId, ReleaseSql, cancellationToken).ConfigureAwait(false) ==
        MenuCapacityDecision.Reserved;

    /// <summary>確認活動帳可清理並持久禁止重建。若正在換版，保留原帳並拒絕清理。</summary>
    public Task<MenuCapacityDecision> BeginCleanupAsync(JobScope scope, Guid channelId, Guid operationId,
        CancellationToken cancellationToken) =>
        UpdateAsync(scope, channelId, operationId, BeginCleanupSql, cancellationToken);

    /// <summary>保留此 Channel 的單一換版暫存及轉正所需差額。舊版活動額度須仍屬同一教會。</summary>
    /// <remarks>暫存仍在時精確重試可沿用。外層須先確認工作未終止，並以已查證的舊版及新版作業識別呼叫。</remarks>
    internal async Task<bool> TryReserveSwapAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, int quantity, CancellationToken cancellationToken) =>
        await ReserveForSwapAsync(scope, channelId, previousOperationId, replacementOperationId, quantity,
            cancellationToken).ConfigureAwait(false) == MenuCapacityDecision.Reserved;

    /// <summary>原子預留換版容量，辨識精確重試、已完成轉正及已終止的換版。</summary>
    public Task<MenuCapacityDecision> ReserveForSwapAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, int quantity, CancellationToken cancellationToken)
    {
        ValidateQuantity(quantity);
        return UpdateAsync(scope, channelId, replacementOperationId, ReserveSwapSql, cancellationToken, quantity,
            previousOperationId);
    }

    /// <summary>權威讀回已確認會員切換與舊版清理後，將暫存新版轉入活動帳。沒有相符的暫存時不變更資料。</summary>
    public async Task<bool> CompleteSwapAfterCleanupAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, CancellationToken cancellationToken) =>
        await UpdateAsync(scope, channelId, replacementOperationId, CompleteSwapSql, cancellationToken,
            previousOperationId: previousOperationId).ConfigureAwait(false) == MenuCapacityDecision.Reserved;

    /// <summary>權威讀回確認暫存新版已清除且原換版工作已終止時，才可歸還暫存並保留舊版活動額度。</summary>
    internal async Task<bool> AbortSwapAfterCleanupAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, CancellationToken cancellationToken) =>
        await UpdateAsync(scope, channelId, replacementOperationId, AbortSwapSql, cancellationToken,
            previousOperationId: previousOperationId).ConfigureAwait(false) == MenuCapacityDecision.Reserved;

    /// <summary>拒絕空候選及超過每教會硬上限的候選，較低的部署上限在原子交易內判斷。</summary>
    private static void ValidateQuantity(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quantity, MaximumChurchMenus);
    }

    /// <summary>
    /// 核對當次教會作業範圍，並以參數傳至固定 SQL。連線及交易由 ExecuteAsync 持有。
    /// </summary>
    private Task<MenuCapacityDecision> UpdateAsync(JobScope scope, Guid channelId, Guid operationId, string sql,
        CancellationToken cancellationToken, int? quantity = null, Guid? previousOperationId = null)
    {
        var tenantId = RequireTenant(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        if (previousOperationId is Guid previous)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(previous, Guid.Empty, nameof(previousOperationId));
            ArgumentOutOfRangeException.ThrowIfEqual(previous, operationId, nameof(previousOperationId));
        }
        cancellationToken.ThrowIfCancellationRequested();

        return ExecuteAsync(sql, cancellationToken,
            new SqlParameter("@organization", SqlDbType.UniqueIdentifier) { Value = organizationId },
            new SqlParameter("@channel", SqlDbType.UniqueIdentifier) { Value = channelId },
            new SqlParameter("@tenant", SqlDbType.UniqueIdentifier) { Value = tenantId },
            new SqlParameter("@operation", SqlDbType.UniqueIdentifier) { Value = operationId },
            new SqlParameter("@quantity", SqlDbType.Int) { Value = (object?)quantity ?? DBNull.Value },
            new SqlParameter("@previous", SqlDbType.UniqueIdentifier)
            {
                Value = (object?)previousOperationId ?? DBNull.Value
            },
            new SqlParameter("@channelLimit", SqlDbType.Int) { Value = activeChannelLimit },
            new SqlParameter("@churchLimit", SqlDbType.Int) { Value = churchLimit },
            new SqlParameter("@swapLimit", SqlDbType.Int) { Value = swapLimit });
    }

    /// <summary>在容量初始化開啟任何外部連線前，核對部署產品、組織與無教會的維運範圍。</summary>
    internal void VerifyInitializationScope(JobScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != organizationId || scope.TenantId is not null)
            throw new InvalidOperationException("The menu capacity initialization requires the verified organization deployment.");
    }

    /// <summary>從已驗固定產品及組織的工作取得正式教會識別，查詢或異動前共用此檢查。</summary>
    private Guid RequireTenant(JobScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != organizationId ||
            scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            throw new ArgumentException("The menu capacity operation requires the verified church deployment.", nameof(scope));
        return tenant;
    }

    /// <summary>
    /// 持有單次 SQL 連線與交易。取消或故障在 Dispose 時回滾，一旦 SQL 確認提交即交回結果。
    /// 任何結果未知的重試皆沿用原 Channel 與作業識別，由資料庫確認持久結果。
    /// </summary>
    private async Task<MenuCapacityDecision> ExecuteAsync(string sql, CancellationToken cancellationToken,
        params SqlParameter[] parameters)
    {
        await using var connection = createConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is not int code || code is not (0 or 1 or 2 or 3))
            throw new InvalidOperationException("The menu capacity ledger is unavailable or conflicts with the operation.");

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (MenuCapacityDecision)code;
    }
}
