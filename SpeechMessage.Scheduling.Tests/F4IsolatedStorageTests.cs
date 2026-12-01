/*
檔案整體說明
目的與定位：保護 F4 實機驗收的隔離設定，確保正式調度選項不變，驗收不能把合成工作交給既有產品佇列。
主要功能與流程：以合成組織及回合識別構造選項，核對同一回合不同產品各自的 schema 與池；故障注入錯誤伺服器、資料庫、TLS、釘選、認證與空回合。
使用邊界與維護：所有斷言只讀選項，零 SQL／D365／LINE 連線、沒有任何私鑰或測試租戶資料。不建立背景工作、session 或共享可變狀態，不能替代具名實機案例。固定公開憑證檔路徑只是選項字串；測試不開啟它，選項在每案結束即由測試釋放參照。
*/
using Microsoft.Data.SqlClient;
using Xunit;

namespace SpeechMessage.Scheduling.Tests;

/// <summary>驗證測試回合不能與另一產品或網站的持久化工作相混。</summary>
public sealed class F4IsolatedStorageTests
{
    /// <summary>固定的測試 SQL 連線形狀；不含帳密或任意主機、資料庫或憑證覆寫。</summary>
    internal const string ApprovedSql = @"Server=tcp:D365APP01,1433;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict;TrustServerCertificate=false;Server Certificate=C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer";

    /// <summary>只有內部回合名稱受影響；公開建構路徑仍採既有 schema，且本回合兩個產品在 SQL 級隔離。</summary>
    [Fact]
    public void LiveStorage_SeparatesEachProductFromOtherLanesAndWebsite()
    {
        var id = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var standard = new SchedulingOptions("GoodShepherd2", organization, ApprovedSql);
        var first = SchedulingOptions.CreateF4LiveFixture("GoodShepherd2", organization, ApprovedSql, id);
        var second = SchedulingOptions.CreateF4LiveFixture("GoodButler", organization, ApprovedSql, id);
        Assert.Equal("scheduler_goodshepherd2", standard.SchemaName);
        Assert.Equal("scheduler_f4live_" + id.ToString("N") + "_goodshepherd2", first.SchemaName);
        Assert.Equal("scheduler_f4live_" + id.ToString("N") + "_goodbutler", second.SchemaName);
        Assert.Equal(first.SchemaName, new SqlConnectionStringBuilder(first.ConnectionString).ApplicationName);
        Assert.Equal(second.SchemaName, new SqlConnectionStringBuilder(second.ConnectionString).ApplicationName);
    }

    /// <summary>傳輸、固定實例或 catalog 不符時不建立任何隔離驗收選項，不借用任意憑證或網域帳密。</summary>
    [Theory]
    [InlineData("D365APP01", "localhost")]
    [InlineData("GoodShepherd2Platform", "master")]
    [InlineData("Encrypt=Strict", "Encrypt=Mandatory")]
    [InlineData("TrustServerCertificate=false", "TrustServerCertificate=true")]
    [InlineData("Integrated Security=true", "Integrated Security=false")]
    [InlineData("d365-9.1-sql-strict-pin.cer", "other.cer")]
    public void LiveStorage_RejectsUnapprovedConnection(string oldValue, string newValue) =>
        Assert.Throws<ArgumentException>(() => SchedulingOptions.CreateF4LiveFixture("GoodShepherd2", Guid.NewGuid(),
            ApprovedSql.Replace(oldValue, newValue, StringComparison.Ordinal), Guid.NewGuid()));

    /// <summary>沒有實際回合識別不能把空值解作共用 schema 或使用全域預設。</summary>
    [Fact]
    public void LiveStorage_RejectsAnEmptyFixtureId() =>
        Assert.Throws<ArgumentException>(() => SchedulingOptions.CreateF4LiveFixture("GoodShepherd2", Guid.NewGuid(),
            ApprovedSql, Guid.Empty));
}
