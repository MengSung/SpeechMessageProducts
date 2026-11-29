/*
檔案整體說明
目的與定位：驗證 M1 好管家以實際 F12 清理路徑核對專用 SQL 設定、Strict 公鑰釘選及身分。
主要功能與流程：以 F12 正式設定解析搭配本案合成 SQL 證明，注入缺設定、弱化 TLS、非核定主機、部分身分證明與取消。
使用邊界與維護：測試不開 SQL，所有設定及公鑰檔為合成。每例擁有單一暫存目錄，使用完畢刪除已知檔及空目錄。
驗證方式：未通過 F12 parser 不呼叫探測，合理設定必須保持原 pin、整合身分及有界期限，只有 SQL 三項證明俱全才通過。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護好管家專用 SQL 及真實清理身分的建立前條件。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1GoodButlerSqlPreflightTests
{
    private const string GoodButlerKey = "TestTenants:Products:GoodButler:SchedulingConnectionString";
    private const string GoodShepherdKey = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";

    /// <summary>同一平台的好牧人設定不能成為好管家清理前置；沒有預設連線 fallback。</summary>
    [Fact]
    public async Task OnlyAnotherProductsSettings_RejectsBeforeOpeningSql()
    {
        using var settings = NewSettings(GoodShepherdKey, "synthetic platform configuration");
        await Assert.ThrowsAsync<InvalidDataException>(() => M1GoodButlerSqlPreflight.VerifyAsync(
            settings, Guid.NewGuid(), UnexpectedProbe, CancellationToken.None));
    }

    /// <summary>跨 DB、非核定主機或 TLS 降級交 F12 原 parser 拒絕，不呼叫任何 probe。</summary>
    [Theory]
    [InlineData("non-platform")]
    [InlineData("wrong-host")]
    [InlineData("mandatory")]
    public async Task InvalidCleanupConfiguration_FailsBeforeNetwork(string mode)
    {
        using var pin = new SyntheticPin();
        var builder = pin.Connection();
        switch (mode)
        {
            case "non-platform":
                builder.InitialCatalog = "synthetic_other";
                break;
            case "wrong-host":
                builder.DataSource = "synthetic.invalid";
                break;
            case "mandatory":
                builder.Encrypt = SqlConnectionEncryptOption.Mandatory;
                break;
        }
        using var settings = NewSettings(GoodButlerKey, builder.ConnectionString);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => M1GoodButlerSqlPreflight.VerifyAsync(
            settings, Guid.NewGuid(), UnexpectedProbe, CancellationToken.None));
    }

    /// <summary>通過只以既有產品連線、原公鑰路徑及完整資料庫／身分證明為準。</summary>
    [Fact]
    public async Task ExplicitF12Connection_UsesOneNonPooledStrictProbe()
    {
        using var pin = new SyntheticPin();
        using var settings = NewSettings(GoodButlerKey, pin.Connection().ConnectionString);
        var calls = 0;

        await M1GoodButlerSqlPreflight.VerifyAsync(settings, Guid.NewGuid(), (builder, token) =>
        {
            calls++;
            Assert.Equal("D365APP01", builder.DataSource);
            Assert.Equal("GoodShepherd2Platform", builder.InitialCatalog);
            Assert.Equal(pin.Path, builder.ServerCertificate);
            Assert.True(builder.IntegratedSecurity);
            Assert.Equal(SqlConnectionEncryptOption.Strict, builder.Encrypt);
            Assert.False(builder.TrustServerCertificate);
            Assert.False(builder.Pooling);
            Assert.Equal(0, builder.ConnectRetryCount);
            Assert.True(token.CanBeCanceled);
            return Task.FromResult(7);
        }, CancellationToken.None);

        Assert.Equal(1, calls);
    }

    /// <summary>即使已透過 TLS 開線，錯資料庫或原始／有效登入身分有任一缺失也拒絕。</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(15)]
    public async Task ProofMustContainExactlyAllThreeFacts(int flags)
    {
        using var pin = new SyntheticPin();
        using var settings = NewSettings(GoodButlerKey, pin.Connection().ConnectionString);

        await Assert.ThrowsAsync<InvalidDataException>(() => M1GoodButlerSqlPreflight.VerifyAsync(
            settings, Guid.NewGuid(), (_, _) => Task.FromResult(flags), CancellationToken.None));
    }

    /// <summary>晚到取消不接受沒有完成的 SQL 證據，測試委派可用合成成功觸發這個邊界。</summary>
    [Fact]
    public async Task CallerCancellationDuringRead_RefusesReturnedProof()
    {
        using var pin = new SyntheticPin();
        using var settings = NewSettings(GoodButlerKey, pin.Connection().ConnectionString);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M1GoodButlerSqlPreflight.VerifyAsync(
            settings, Guid.NewGuid(), (_, _) =>
            {
                cancellation.Cancel();
                return Task.FromResult(7);
            }, cancellation.Token));
    }

    /// <summary>用單一測試設定鍵建立只在本例使用的 configuration，caller 擁有清理。</summary>
    private static ConfigurationRoot NewSettings(string key, string value) =>
        (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [key] = value
        }).Build();

    /// <summary>前置拒絕案例不得進入 SQL 接縫，若進入就明確令測試失敗。</summary>
    private static Task<int> UnexpectedProbe(SqlConnectionStringBuilder _, CancellationToken __) =>
        throw new InvalidOperationException("The SQL probe must not run.");

    /// <summary>一個案例只擁有一份合成公鑰路徑，不使用真憑證，結束後刪除唯一檔案與空目錄。</summary>
    private sealed class SyntheticPin : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("speechmessage-m1-sql-");
        /// <summary>F12 的檔案前置需要存在、絕對、非 link 的合成 pin。</summary>
        internal string Path { get; }

        /// <summary>建立一個無真實資料的合成 pin，握手由離線委派取代。</summary>
        internal SyntheticPin()
        {
            Path = System.IO.Path.Combine(root.FullName, "synthetic.cer");
            File.WriteAllBytes(Path, [1]);
        }

        /// <summary>生成精確參數以核對 F12 parser 所需的核定部署範圍。</summary>
        internal SqlConnectionStringBuilder Connection() => new()
        {
            DataSource = "D365APP01",
            InitialCatalog = "GoodShepherd2Platform",
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Strict,
            ServerCertificate = Path
        };

        /// <summary>只清理本案例已知檔案，便於發現意外殘留。</summary>
        public void Dispose()
        {
            File.Delete(Path);
            root.Delete();
        }
    }
}
