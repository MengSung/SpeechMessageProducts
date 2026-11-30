/*
檔案整體說明
目的與定位：驗證 M1 單產品診斷及雙產品建立／清理入口，以實際 F12 路徑核對各自的 SQL 設定、Strict 公鑰釘選及身分。
主要功能與流程：以 F12 正式設定解析搭配合成 SQL 證明，注入缺設定、弱化 TLS、非核定主機、部分身分證明與取消。結果表另外模擬核准網路身分、錯誤登入、錯誤型別、空列及重複列。
使用邊界與維護：測試不開 SQL，所有設定及公鑰檔為合成。每例擁有單一暫存目錄，使用完畢刪除已知檔及空目錄；資料表與 reader 由本案例處置，不保留伺服器資料。
驗證方式：未通過 F12 parser 不呼叫探測，合理設定必須保持各自的原 pin、整合身分及有界期限。雙產品先驗兩份設定，再按序取得兩份獨立的證明；首組失敗或取消不能進到次組，不以本機使用者代替 SQL 網路登入。
*/
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護單產品診斷與雙產品建立／清理的專屬 SQL 設定、實際身分及失敗即拒絕。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1GoodButlerSqlPreflightTests
{
    private const string GoodButlerKey = "TestTenants:Products:GoodButler:SchedulingConnectionString";
    private const string GoodShepherdKey = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";

    /// <summary>在 SQL 尚未連線前拒絕別台主機、第二個 IPv4 或可路由 IPv6；固定 VM 的連線本地 IPv6 可以存在但不算核定 TCP 證據。</summary>
    [Theory]
    [InlineData("192.168.50.20", null, true)]
    [InlineData("192.168.50.20", "fe80::c1", true)]
    [InlineData("192.168.50.21", null, false)]
    [InlineData("192.168.50.20", "192.168.50.21", false)]
    [InlineData("192.168.50.20", "fd00::c1", false)]
    [InlineData("fe80::c1", null, false)]
    public void SqlEndpointResolution_RequiresExactVm(string first, string? second, bool accepted)
    {
        IPAddress[] addresses = second is null ? [IPAddress.Parse(first)] : [IPAddress.Parse(first), IPAddress.Parse(second)];
        if (accepted) M1GoodButlerSqlPreflight.RequireApprovedResolution(addresses);
        else Assert.Throws<InvalidDataException>(() => M1GoodButlerSqlPreflight.RequireApprovedResolution(addresses));
    }

    /// <summary>核定 SQL 必須讀回伺服器登入並比對原始與有效 SID，不得把本機登入當作網路認證。</summary>
    [Fact]
    public void WindowsNetworkCredential_UsesFixedServerSideProofWithoutRpcParameters()
    {
        var sql = M1GoodButlerSqlPreflight.ReadProofSql;
        Assert.Contains("1 AS reachable", sql, StringComparison.Ordinal);
        Assert.Contains("SUSER_SNAME() AS login_name", sql, StringComparison.Ordinal);
        Assert.Contains(@"SUSER_SID(N'SPEECHMESSAGE\administrator')", sql, StringComparison.Ordinal);
        Assert.Contains("original_security_id", sql, StringComparison.Ordinal);
        Assert.Contains("SUSER_SID()", sql, StringComparison.Ordinal);
        Assert.Contains("DB_NAME() = N'GoodShepherd2Platform'", sql, StringComparison.Ordinal);
        Assert.Contains("CONNECTIONPROPERTY('local_net_address')", sql, StringComparison.Ordinal);
        Assert.Contains("CONNECTIONPROPERTY('local_tcp_port')", sql, StringComparison.Ordinal);
        Assert.Contains("192.168.50.20", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@windowsSid", sql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>以伺服器實際回傳形狀的合成表驗證結果接受與失敗邊界；不是 SQL 實機測試。</summary>
    [Theory]
    [InlineData(1, @"SPEECHMESSAGE\Administrator", 1, true)]
    [InlineData(1, @"OTHERDOMAIN\administrator", 1, false)]
    [InlineData(1, @"SPEECHMESSAGE\administrator ", 1, false)]
    [InlineData(1, null, 1, false)]
    [InlineData(0, @"SPEECHMESSAGE\administrator", 1, false)]
    [InlineData(1, @"SPEECHMESSAGE\administrator", 0, false)]
    [InlineData(1, @"SPEECHMESSAGE\administrator", 2, false)]
    public async Task ServerResult_RejectsWrongLoginReachabilityOrCardinality(
        int reachable, string? login, int rows, bool approve)
    {
        using var table = new DataTable();
        table.Columns.Add("reachable", typeof(int));
        table.Columns.Add("login_name", typeof(string));
        table.Columns.Add("proof", typeof(int));
        for (var i = 0; i < rows; i++)
        {
            table.Rows.Add(reachable, (object?)login ?? DBNull.Value, 15);
        }

        await using var reader = table.CreateDataReader();
        if (approve)
        {
            Assert.Equal(15, await M1GoodButlerSqlPreflight.ReadResultAsync(reader, CancellationToken.None));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(
                () => M1GoodButlerSqlPreflight.ReadResultAsync(reader, CancellationToken.None));
        }
    }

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
            return Task.FromResult(15);
        }, CancellationToken.None);

        Assert.Equal(1, calls);
    }

    /// <summary>即使已透過 TLS 開線，核定 TCP 端點、資料庫或兩種登入身分任一缺失也拒絕。</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(31)]
    public async Task ProofMustContainExactlyAllFourFacts(int flags)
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
                return Task.FromResult(15);
            }, cancellation.Token));
    }


    /// <summary>缺少任一產品設定時，在第一個 SQL 探測前拒絕，不能拿另一產品的資料代替。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PairWithOneMissingConfiguration_DoesNotProbeAnyProduct(bool missingShepherd)
    {
        using var pin = new SyntheticPin();
        using var settings = NewSettings(missingShepherd ? GoodButlerKey : GoodShepherdKey, pin.Connection().ConnectionString);

        await Assert.ThrowsAsync<InvalidDataException>(() => M1GoodButlerSqlPreflight.VerifyPairAsync(
            settings, Guid.NewGuid(), Guid.NewGuid(), UnexpectedProbe, CancellationToken.None));
    }

    /// <summary>空白或把兩產品綁成同一正式組織時必須拒絕，不開任何連線。</summary>
    [Theory]
    [InlineData("empty-shepherd")]
    [InlineData("empty-butler")]
    [InlineData("same")]
    public async Task PairWithInvalidOrganizationBinding_FailsBeforeNetwork(string mode)
    {
        using var pin = new SyntheticPin();
        using var settings = NewPairSettings(pin.Connection().ConnectionString, pin.Connection().ConnectionString);
        var id = Guid.NewGuid();
        var shepherd = mode == "empty-shepherd" ? Guid.Empty : id;
        var butler = mode == "empty-butler" ? Guid.Empty : mode == "same" ? id : Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidDataException>(() => M1GoodButlerSqlPreflight.VerifyPairAsync(
            settings, shepherd, butler, UnexpectedProbe, CancellationToken.None));
    }

    /// <summary>兩產品各用自己的 pin 與新物理連線；測試只觀測有界 SQL 委派，沒有真實網路請求。</summary>
    [Fact]
    public async Task PairUsesSeparateProductSettingsAndReadOnlyProofsInOrder()
    {
        using var shepherdPin = new SyntheticPin();
        using var butlerPin = new SyntheticPin();
        using var settings = NewPairSettings(shepherdPin.Connection().ConnectionString, butlerPin.Connection().ConnectionString);
        var seen = new List<(string App, string Pin)>();

        await M1GoodButlerSqlPreflight.VerifyPairAsync(settings, Guid.NewGuid(), Guid.NewGuid(), (options, token) =>
        {
            Assert.False(options.Pooling);
            Assert.False(options.Enlist);
            Assert.False(options.TrustServerCertificate);
            Assert.Equal(SqlConnectionEncryptOption.Strict, options.Encrypt);
            Assert.True(options.IntegratedSecurity);
            Assert.True(token.CanBeCanceled);
            seen.Add((options.ApplicationName, options.ServerCertificate));
            return Task.FromResult(15);
        }, CancellationToken.None);

        Assert.Equal(new[] { ("3P-M1-GoodShepherd2-CleanupPreflight", shepherdPin.Path),
            ("3P-M1-GoodButler-CleanupPreflight", butlerPin.Path) }, seen);
    }

    /// <summary>第二份設定未過 F12 守門時先拒絕整組；不在第一份探測後才發現跨主機。</summary>
    [Fact]
    public async Task InvalidSecondConfiguration_StopsBeforeAnyProbe()
    {
        using var pin = new SyntheticPin();
        var invalid = pin.Connection();
        invalid.DataSource = "synthetic.invalid";
        using var settings = NewPairSettings(pin.Connection().ConnectionString, invalid.ConnectionString);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => M1GoodButlerSqlPreflight.VerifyPairAsync(
            settings, Guid.NewGuid(), Guid.NewGuid(), UnexpectedProbe, CancellationToken.None));
    }

    /// <summary>首組證明缺旗標或外部已取消時，都不得開啟下一組的連線。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PairStopsAfterFirstIncompleteOrCancelledProof(bool cancel)
    {
        using var pin = new SyntheticPin();
        using var settings = NewPairSettings(pin.Connection().ConnectionString, pin.Connection().ConnectionString);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;

        var failure = await Record.ExceptionAsync(() => M1GoodButlerSqlPreflight.VerifyPairAsync(
            settings, Guid.NewGuid(), Guid.NewGuid(), (_, _) =>
            {
                calls++;
                if (cancel) cancellation.Cancel();
                return Task.FromResult(cancel ? 15 : 7);
            }, cancellation.Token));

        Assert.True(cancel ? failure is OperationCanceledException : failure is InvalidDataException);
        Assert.Equal(1, calls);
    }

    /// <summary>本例只擁有這兩個隔離的合成設定，不讀 User Secrets，caller 結束後處置。</summary>
    private static ConfigurationRoot NewPairSettings(string shepherd, string butler) =>
        (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [GoodShepherdKey] = shepherd,
            [GoodButlerKey] = butler
        }).Build();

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
