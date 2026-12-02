/*
檔案整體說明
目的與定位：驗證 E6 買受人偏好服務在平台查詢、HMAC 隔離鍵與 SQL 持久化之間的核心契約。
主要功能與流程：以合成賣方、固定假 HMAC 金鑰、假平台與短生命週期 LocalDB 測試庫，注入明確不存在、未知、輸入錯誤、網路故障及呼叫端取消；另核對兩賣方鍵值隔離、平台等待期間零 SQL 工作階段、輸出遮罩與 SQL 資源排空。
使用邊界與維護：測試只用合成資料，不呼叫財政部平台或正式資料庫。假平台以同步閘門控制 HTTP 呼叫期間，LocalDbFixture 是測試庫唯一清理 owner；服務每次建立獨立 SQL 連線並於操作結束釋放。失敗注入後以寫入數、狀態、取消傳播、連線數及金絲雀字串斷言保護隔離與生命週期契約。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests.E6;

/// <summary>保護買受人偏好在平台判定與持久化之間的隔離、失敗分類及資源生命週期。</summary>
public sealed class BuyerPreferenceServiceTests
{
    private static readonly Guid SellerA = new("66000000-0000-0000-0000-000000000001");
    private static readonly Guid SellerB = new("66000000-0000-0000-0000-000000000002");
    private const string BuyerReference = "server-derived-buyer-reference";
    private const string Canary = "CAN4827";

    /// <summary>只有官方明確不存在才拒絕，且拒絕必須發生在任何 SQL 持久化之前。</summary>
    [Fact]
    public async Task BuyerPreference_PlatformSaysNotExist_Rejected()
    {
        var store = new RecordingStore();
        var platform = new FakePlatform { Result = new(PlatformVerification.DoesNotExist) };
        var service = CreateService(store, platform);

        await Assert.ThrowsAsync<BuyerPreferenceRejectedException>(() => service.SaveAsync(
            Profile(SellerA), BuyerReference, Draft(), CancellationToken.None));

        Assert.Equal(0, store.WriteCount);
        Assert.Equal(1, platform.CallCount);
    }

    /// <summary>未知、格式不符及網路錯誤都要保存 Pending，而不是把查詢不確定誤判成拒絕。</summary>
    [Theory]
    [InlineData(PlatformVerification.Unknown)]
    [InlineData(PlatformVerification.InvalidInput)]
    public async Task SaveUncertainPlatformResultPersistsPending(PlatformVerification result)
    {
        var store = new RecordingStore();
        var service = CreateService(store, new FakePlatform { Result = new(result) });

        var saved = await service.SaveAsync(Profile(SellerA), BuyerReference, Draft(), CancellationToken.None);

        Assert.Equal(1, store.WriteCount);
        Assert.Equal(BuyerPreferenceVerificationState.Pending, saved.VerificationState);
        Assert.Equal(BuyerPreferenceVerificationState.Pending, store.Last?.VerificationState);
    }

    /// <summary>傳輸例外屬結果未知；保留原始例外供共用診斷 owner 安全投影並寫入 Pending。</summary>
    [Fact]
    public async Task BuyerPreference_PlatformUnavailable_SavedAsPending()
    {
        var store = new RecordingStore();
        var stderr = new StringWriter();
        var previous = Console.Error;
        Console.SetError(stderr);
        try
        {
            var service = CreateService(store, new FakePlatform { Failure = new HttpRequestException(Canary) });
            var saved = await service.SaveAsync(Profile(SellerA), BuyerReference, Draft(Canary), CancellationToken.None);

            Assert.Equal(BuyerPreferenceVerificationState.Pending, saved.VerificationState);
            Assert.Equal(1, store.WriteCount);
            Assert.DoesNotContain(Canary, stderr.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Canary, saved.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Canary, Draft(Canary).ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    /// <summary>送件前使用實際候選重驗，不重用保存時結果，也不再次寫入偏好。</summary>
    [Fact]
    public async Task VerifyBeforeSend_RequeriesWithoutOverwritingPreference()
    {
        var store = new RecordingStore();
        var platform = new FakePlatform { Result = new(PlatformVerification.Unknown) };
        var service = CreateService(store, platform);
        var profile = Profile(SellerA);
        var saved = await service.SaveAsync(profile, BuyerReference, Draft(), CancellationToken.None);
        Assert.Equal(BuyerPreferenceVerificationState.Pending, saved.VerificationState);

        var freshPlatform = new FakePlatform { Result = new(PlatformVerification.Exists) };
        var newOperation = CreateService(store, freshPlatform);
        Assert.Equal(BuyerPreferenceVerificationState.Verified,
            await newOperation.VerifyBeforeSendAsync(profile, Draft(), CancellationToken.None));
        Assert.Equal(1, freshPlatform.CallCount);
        Assert.Equal(1, store.WriteCount);
    }

    /// <summary>由呼叫端取消的平台查詢必須直接傳播，不能被當成平台故障或建立待確認資料。</summary>
    [Fact]
    public async Task SaveCallerCancellationPropagatesWithoutWriting()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new RecordingStore();
        var platform = new FakePlatform { OnLookup = _ => cancellation.Cancel() };
        var service = CreateService(store, platform);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SaveAsync(
            Profile(SellerA), BuyerReference, Draft(), cancellation.Token));
        Assert.Equal(0, store.WriteCount);
    }

    /// <summary>相同 reference 在不同賣方下產生不同鍵；reference 不可成為賣方授權替代品。</summary>
    [Fact]
    public async Task SaveSellerBoundaryProducesDistinctBuyerKeys()
    {
        var store = new RecordingStore();
        var service = CreateService(store, new FakePlatform());

        var a = await service.SaveAsync(Profile(SellerA), BuyerReference, Draft(), CancellationToken.None);
        var b = await service.SaveAsync(Profile(SellerB), BuyerReference, Draft(), CancellationToken.None);

        Assert.NotEqual(a.BuyerKey, b.BuyerKey);
        Assert.Equal(SellerA, store.Writes[0].SellerId);
        Assert.Equal(SellerB, store.Writes[1].SellerId);
        Assert.NotNull(await service.FindAsync(Profile(SellerA), BuyerReference, CancellationToken.None));
        Assert.NotNull(await service.FindAsync(Profile(SellerB), BuyerReference, CancellationToken.None));
        Assert.Null(await service.FindAsync(Profile(SellerA), "a-different-server-reference", CancellationToken.None));
    }

    /// <summary>平台呼叫被閘門暫停時，SQL 測試庫不得有服務連線；完成平台查詢後才可短暫開庫寫入。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task SavePlatformCallDoesNotHoldOrOpenSqlConnection()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await InvoicingSchema.ApplyAsync(connection);
        }
        await SeedSellerAsync(fixture, SellerA);
        var platform = new FakePlatform { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var service = new BuyerPreferenceService(new SqlBuyerPreferenceStore(fixture.ConnectionString),
            new FixedKeyProvider(), platform, TimeProvider.System);

        var pending = service.SaveAsync(Profile(SellerA), BuyerReference, Draft(), CancellationToken.None);
        await platform.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await CountUserSessionsAsync(fixture.ConnectionString));
        platform.Gate.SetResult();
        var saved = await pending;

        Assert.Equal(BuyerPreferenceVerificationState.Verified, saved.VerificationState);
        Assert.Equal(0, await CountUserSessionsAsync(fixture.ConnectionString));
        Assert.Equal(1, await CountPreferencesAsync(fixture.ConnectionString));
    }

    /// <summary>SqlBuyerPreferenceStore 每次操作後必須關閉唯一連線，LocalDB fixture 排空時回到零 session。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task SqlStoreSaveAndReadDisposeAllConnections()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await InvoicingSchema.ApplyAsync(connection);
        }
        await SeedSellerAsync(fixture, SellerA);
        var platform = new FakePlatform();
        var service = new BuyerPreferenceService(new SqlBuyerPreferenceStore(fixture.ConnectionString),
            new FixedKeyProvider(), platform, TimeProvider.System);

        _ = await service.SaveAsync(Profile(SellerA), BuyerReference, Draft(), CancellationToken.None);
        var found = await service.FindAsync(Profile(SellerA), BuyerReference, CancellationToken.None);
        Assert.NotNull(found);
        Assert.DoesNotContain("/SYNTHETIC", found.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await CountUserSessionsAsync(fixture.ConnectionString));
        Assert.Equal(1, await CountPreferencesAsync(fixture.ConnectionString));
    }

    /// <summary>建構新服務時缺少足長 HMAC 金鑰必須失敗關閉，不得降級為裸雜湊或預設值。</summary>
    [Fact]
    public async Task SaveMissingOrShortHmacKeyFailsClosedBeforePlatformOrStorage()
    {
        var store = new RecordingStore();
        var platform = new FakePlatform();
        var service = new BuyerPreferenceService(store, new FixedKeyProvider([]), platform, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
            Profile(SellerA), BuyerReference, Draft(), CancellationToken.None));
        Assert.Equal(0, platform.CallCount);
        Assert.Equal(0, store.WriteCount);
    }

    /// <summary>產生不含個資之測試賣方設定。</summary>
    private static SellerProfile Profile(Guid seller) => new(
        new SellerScope(seller, "Synthetic", SellerKind.Platform, null), "00000000", "合成賣方", "Fake",
        IssueMode.Managed, InvoicingEnvironment.Test, 1, false);

    /// <summary>建立測試偏好；秘密金絲雀只由明確呼叫的案例提供。</summary>
    private static BuyerPreferenceDraft Draft(string? canary = null) => new(
        CarrierChoice.MobileBarcode, canary ?? "/SYNTHETIC", canary, canary ?? "buyer@example.test");

    /// <summary>以固定測試金鑰組成服務；金鑰及持久層均由測試專屬 owner 管理。</summary>
    private static BuyerPreferenceService CreateService(RecordingStore store, FakePlatform platform) =>
        new(store, new FixedKeyProvider(), platform, TimeProvider.System);

    /// <summary>只在測試庫內建賣方父列，且以參數化命令避免測試字串改變 SQL。</summary>
    private static async Task SeedSellerAsync(LocalDbFixture fixture, Guid seller)
    {
        const string sql = "INSERT einv.SellerProfile (SellerId, Product, SellerKind, TaxId, DisplayName, ChannelName, IssueMode, Environment) VALUES (@seller, 'TEST', 0, '00000000', N'合成賣方', 'Fake', 0, 0)";
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>使用全新短連線讀取本測試資料庫目前的使用者工作階段數。</summary>
    private static async Task<int> CountUserSessionsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE database_id = DB_ID() AND is_user_process = 1 AND session_id <> @@SPID", connection);
        return (int)(await command.ExecuteScalarAsync() ?? -1);
    }

    /// <summary>確認偏好實際寫入同一合成資料庫。</summary>
    private static async Task<int> CountPreferencesAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM einv.BuyerPreference", connection);
        return (int)(await command.ExecuteScalarAsync() ?? -1);
    }

    /// <summary>記錄測試用的呼叫資料，不保存外部資源；斷言 service 寫入筆數及完整賣方隔離鍵。</summary>
    private sealed class RecordingStore : IBuyerPreferenceStore
    {
        /// <summary>每個測試的候選寫入記錄。</summary>
        public List<BuyerPreference> Writes { get; } = [];

        /// <summary>累計實際呼叫持久化介面的次數。</summary>
        public int WriteCount => Writes.Count;

        /// <summary>最後一次的安全不可變偏好。</summary>
        public BuyerPreference? Last => Writes.LastOrDefault();

        /// <summary>記錄合成資料並立即完成；沒有跨測試共享或 SQL 資源。</summary>
        public Task SaveAsync(Guid sellerId, BuyerPreference preference, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writes.Add(preference with { SellerId = sellerId });
            return Task.CompletedTask;
        }

        /// <summary>僅依合成賣方與精確 HMAC bytes 尋找本測試目前保存的不可變快照。</summary>
        public Task<BuyerPreference?> FindAsync(Guid sellerId, ReadOnlyMemory<byte> buyerKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var match = Writes.LastOrDefault(item => item.SellerId == sellerId &&
                item.BuyerKey.AsSpan().SequenceEqual(buyerKey.Span));
            return Task.FromResult(match);
        }
    }

    /// <summary>僅供測試借用至少 32 bytes 的 HMAC key buffer；由 provider 擁有其生命週期。</summary>
    private sealed class FixedKeyProvider(byte[]? key = null) : IBuyerPreferenceKeyProvider
    {
        private readonly byte[] key = key ?? Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

        /// <summary>回傳本測試專用金鑰；生產 provider 必須回傳秘密管理器提供的 key。</summary>
        public ReadOnlyMemory<byte> GetKey() => key;
    }

    /// <summary>假平台可設定分類、故障與等待閘門，所有資源均由測試同步釋放。</summary>
    private sealed class FakePlatform : IPlatformQueryClient
    {
        /// <summary>每種查詢共用的合成結果。</summary>
        public PlatformQueryResult Result { get; set; } = new(PlatformVerification.Exists);

        /// <summary>非同步故障注入的精確例外。</summary>
        public Exception? Failure { get; set; }

        /// <summary>在檢查期間暫停，以驗證服務沒有提前開啟 SQL 連線。</summary>
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>通知測試已進入假平台，而非單靠延遲推測呼叫狀態。</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>目前案例注入的平台呼叫數。</summary>
        public int CallCount { get; private set; }

        /// <summary>可在呼叫瞬間取消外層 token 以驗證取消傳播。</summary>
        public Action<CancellationToken>? OnLookup { get; set; }

        /// <summary>用手機條碼查詢路徑觸發本次可控的假平台結果。</summary>
        public Task<PlatformQueryResult> LookupMobileBarcodeAsync(SellerProfile profile, string barcode,
            CancellationToken cancellationToken) => LookupAsync(cancellationToken);

        /// <summary>其他平台契約在此服務測試中不會被呼叫。</summary>
        public Task<PlatformQueryResult> LookupDonationCodeAsync(SellerProfile profile, string donationCode,
            CancellationToken cancellationToken) => LookupAsync(cancellationToken);

        /// <summary>統編查詢路徑共用同一結果注入。</summary>
        public Task<PlatformQueryResult> LookupTaxIdAsync(SellerProfile profile, string taxId,
            CancellationToken cancellationToken) => LookupAsync(cancellationToken);

        /// <summary>收件方式查詢不屬買受人偏好驗證流程。</summary>
        public Task<PlatformQueryResult> LookupReceiveRouteAsync(SellerProfile profile, string taxId,
            CancellationToken cancellationToken) => LookupAsync(cancellationToken);

        /// <summary>注入取消、同步閘門或網路故障後回傳安全分類值。</summary>
        private async Task<PlatformQueryResult> LookupAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            OnLookup?.Invoke(cancellationToken);
            Entered.TrySetResult();
            cancellationToken.ThrowIfCancellationRequested();
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }
            if (Failure is not null)
            {
                throw Failure;
            }
            return Result;
        }
    }
}
