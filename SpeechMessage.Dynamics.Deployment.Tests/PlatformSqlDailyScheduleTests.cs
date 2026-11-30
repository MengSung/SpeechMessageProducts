/*
檔案整體說明

目的與定位：保護 F11 固定每日排程 SQL 命令在 SQL Server 2022 RTM 的 Encrypt=Strict 環境中，不以用戶端參數呼叫 TDS RPC。
主要功能與流程：以未開啟的 SqlConnection 建立正式命令，核對固定工作鍵、其 UTF-8 SHA-256 ledger 與 recurring 索引鍵都在唯讀 SQL batch 內宣告，且 SqlCommand.Parameters 為空、命令種類及五秒逾時維持原契約。
使用邊界與維護：本檔只建立本案例擁有的未連線 SqlConnection 與 SqlCommand，不讀 User Secrets、不解析憑證、不連線 D365／SQL／LINE、不建立排程或修改資料；命令先 Dispose，再 Dispose 連線。測試資料皆為計畫固定的程式常值。
驗證方式：若正式命令重新加入用戶端 SQL 參數、錯誤變更工作鍵／ledger 或放寬逾時，本測試會失敗。此為離線命令建構契約，不代表測試 VM 上的 Strict RPC 相容性或每日排程已通過；實機結果須另以 Live3P 證據判定。
*/
using System;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>
/// 保護 F11 排程查詢的固定、無用戶端參數 SQL batch 契約。
/// 測試不開啟 SQL 連線；實際 TDS Strict 傳輸仍需測試 VM Live3P 驗證。
/// </summary>
public sealed class PlatformSqlDailyScheduleTests
{
    private const string ExpectedJobKey = "GoodShepherd2:channel-health:daily";
    private const string ExpectedLedger = "schedule:E9967B14FDC2D63AC1C9BDB240B48530384AD35D87887084C915A10C9E08CACD";
    private const string ExpectedRecurring = "recurring-job:schedule:E9967B14FDC2D63AC1C9BDB240B48530384AD35D87887084C915A10C9E08CACD";

    /// <summary>
    /// 保護 Strict SQL 查詢使用固定 batch 常值而非 SqlParameter RPC。
    /// 故障注入為現況下缺少無參數命令建構器；決定性斷言核對常值、空參數集合、文字命令與五秒逾時。
    /// 連線保持未開啟，案例唯一擁有者依 using 順序先釋放命令再釋放連線。
    /// </summary>
    [Fact]
    public void CreateCommand_UsesFixedBatchValuesWithoutRpcParameters()
    {
        var factory = typeof(PlatformSqlDailySchedule).GetMethod(
            "CreateCommand",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(factory);

        using var connection = new SqlConnection();
        using var command = (SqlCommand)factory!.Invoke(null, new object[] { connection })!;

        Assert.Equal(System.Data.CommandType.Text, command.CommandType);
        Assert.Equal(5, command.CommandTimeout);
        Assert.Empty(command.Parameters);
        Assert.Contains("DECLARE @jobKey nvarchar(100) = N'" + ExpectedJobKey + "'", command.CommandText, StringComparison.Ordinal);
        Assert.Contains("DECLARE @ledger nvarchar(100) = N'" + ExpectedLedger + "'", command.CommandText, StringComparison.Ordinal);
        Assert.Contains("DECLARE @recurring nvarchar(100) = N'" + ExpectedRecurring + "'", command.CommandText, StringComparison.Ordinal);
    }
}
