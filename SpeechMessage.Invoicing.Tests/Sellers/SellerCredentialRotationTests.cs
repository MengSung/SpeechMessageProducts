/*
檔案整體說明
目的與定位：驗證電子發票賣方秘密提供者與輪替管理共用權威資料庫及同一交易鎖。
主要功能與流程：合成兩個測試賣方，先持有舊版秘密，再嘗試輪替。釋放後確認緩衝清零，只有新版快照可借用新版材料，其他賣方保持原設定。
使用邊界與維護：沒有 User Secrets 或平台網路。測試擁有 SQL 連線、固定時鐘、秘密來源及借用；finally 先清理借用，LocalDB 夾具驗證工作階段與檔案回到基線。
故障注入為同賣方鎖衝突、過期快照、錯範圍，以及待派舊版工作。決定性證據是讀回 SQL 版次與借用緩衝，而非只檢查回傳碼。
*/
using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>以真實本機 SQL 確認隔離及金鑰輪替的持久化行為。</summary>
public sealed class SellerCredentialRotationTests
{
    /// <summary>舊秘密借用阻止輪替，舊秘密歸零後更新派送版次。舊快照不得再次取得秘密。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task CredentialRotation_OldEpochWork_NotSentWithOldSecret()
    {
        var now = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(token);
        await InvoicingSchema.ApplyAsync(connection, token);
        await SeedAsync(connection, token);

        var sellerA = new SellerScope(Guid.Parse("00000000-0000-4000-8000-000000000001"), "SyntheticA", SellerKind.Platform, null);
        var sellerB = new SellerScope(Guid.Parse("00000000-0000-4000-8000-000000000002"), "SyntheticB", SellerKind.Platform, null);
        var store = new SqlSellerProfileStore(database.ConnectionString);
        var original = Assert.IsType<SellerProfile>(await store.FindByScopeAsync(sellerA, token));
        var other = Assert.IsType<SellerProfile>(await store.FindByScopeAsync(sellerB, token));
        Assert.Null(await store.FindByScopeAsync(sellerA with { Product = sellerB.Product }, token));

        var source = new SyntheticSecretSource();
        var provider = new SellerCredentialProvider(database.ConnectionString, source, new FixedClock(now));
        var rotation = new CredentialRotation(database.ConnectionString, new FixedClock(now));
        byte[] retired;
        using (var lease = Assert.IsAssignableFrom<Abstractions.ISellerCredentialLease>(
            await provider.OpenAsync(original, 3, token)))
        {
            retired = source.Allocations.Single();
            Assert.Equal(new byte[] { 3, 42 }, lease.ApiKey.ToArray());
            Assert.Null(await rotation.RotateAsync(sellerA, 3, "next_a", now.AddDays(1), token));
            Assert.Equal(6L, await rotation.RotateAsync(sellerB, 5, "next_b", now.AddDays(1), token));
        }

        Assert.All(retired, value => Assert.Equal(0, value));
        Assert.Equal(4L, await rotation.RotateAsync(sellerA, 3, "next_a", now.AddDays(1), token));
        Assert.Null(await provider.OpenAsync(original, 3, token));
        Assert.Null(await provider.OpenAsync(other, 5, token));
        Assert.Null(await rotation.RotateAsync(sellerA, 3, "unrelated", now.AddDays(1), token));

        var current = Assert.IsType<SellerProfile>(await store.FindByScopeAsync(sellerA, token));
        Assert.Equal(4L, current.CredentialEpoch);
        Assert.Equal("next_a", current.CredentialReference);
        Assert.Null(await provider.OpenAsync(current with { CredentialReference = "next_b" }, 4, token));
        using var currentLease = Assert.IsAssignableFrom<Abstractions.ISellerCredentialLease>(
            await provider.OpenAsync(current, 4, token));
        Assert.Equal(new byte[] { 4, 42 }, currentLease.ApiKey.ToArray());
        Assert.Equal(2, source.Allocations.Count);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CredentialEpoch, QueryRequired, AttemptCount, LeaseOwner, LeaseUntilUtc, NextAttemptAtUtc
            FROM einv.Outbox
            WHERE SellerId = '00000000-0000-4000-8000-000000000001';
            """;
        await using var reader = await command.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        Assert.Equal(4L, reader.GetInt64(0));
        Assert.True(reader.GetBoolean(1));
        Assert.Equal(1, reader.GetInt32(2));
        Assert.True(reader.IsDBNull(3));
        Assert.True(reader.IsDBNull(4));
        Assert.Equal(now.AddDays(2), reader.GetFieldValue<DateTimeOffset>(5));
        Assert.False(await reader.ReadAsync(token));
    }

    /// <summary>建立合成賣方和一項先前已開始、目前租約過期且須查詢的原作業。</summary>
    private static async Task SeedAsync(SqlConnection connection, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @a uniqueidentifier = '00000000-0000-4000-8000-000000000001';
            DECLARE @b uniqueidentifier = '00000000-0000-4000-8000-000000000002';
            DECLARE @invoice uniqueidentifier = '00000000-0000-4000-8000-000000000010';
            DECLARE @operation uniqueidentifier = '00000000-0000-4000-8000-000000000011';
            INSERT einv.SellerProfile (SellerId, Product, SellerKind, TaxId, DisplayName, ChannelName,
                IssueMode, Environment, CredentialRef, CredentialEpoch, TransmissionEnabled)
            VALUES (@a, 'SyntheticA', 0, '00000000', N'合成甲', 'Fake', 0, 0, N'old_a', 3, 1),
                (@b, 'SyntheticB', 0, '00000000', N'合成乙', 'Fake', 0, 0, N'old_b', 5, 1);
            INSERT einv.Invoice (InvoiceId, SellerId, SourceKind, SourceId, ChannelOrderNo, State, TotalAmount, CreatedAtUtc)
            VALUES (@invoice, @a, N'Synthetic', N'one', 'SyntheticOrder', 5, 100, '2026-12-01T00:00:00+00:00');
            INSERT einv.InvoiceOperation (OperationId, SellerId, InvoiceId, Kind, KindSeq, IdempotencyKey, CreatedAtUtc)
            VALUES (@operation, @a, @invoice, 0, 1, 'SyntheticOp', '2026-12-01T00:00:00+00:00');
            INSERT einv.Outbox (OperationId, SellerId, CredentialEpoch, NextAttemptAtUtc, LeaseOwner,
                LeaseUntilUtc, AttemptCount, QueryRequired)
            VALUES (@operation, @a, 3, '2026-12-04T00:00:00+00:00', @a, '2026-12-01T01:00:00+00:00', 1, 1);
            """;
        await command.ExecuteNonQueryAsync(token);
    }

    /// <summary>固定本案例的租約與金鑰期限基準，沒有建立計時器。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>提供合成 UTC，讓過期及待派資料不依宿主現在時間。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>用版次生成合成用位元組。保留測試參照以確認提供者清零，測試完成後即不可達。</summary>
    private sealed class SyntheticSecretSource : ISellerSecretSource
    {
        /// <summary>只收集本案例兩個合成緩衝，禁止實際 User Secrets 材料。</summary>
        internal ConcurrentQueue<byte[]> Allocations { get; } = new();

        /// <summary>收到已驗證的合成權威鍵後建立可清除的測試材料。</summary>
        public (string AppId, byte[] ApiKey)? Read(SellerScope scope, long epoch, string reference)
        {
            Assert.Equal("SyntheticA", scope.Product);
            Assert.Equal(epoch == 3 ? "old_a" : "next_a", reference);
            byte[] material = [(byte)epoch, 42];
            Allocations.Enqueue(material);
            return ("synthetic", material);
        }
    }
}
