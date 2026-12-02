/*
檔案整體說明
目的與定位：確認賣方診斷通過實際 ILogger 格式化後，只留下允許的片段。
主要功能與流程：用獨立的測試記錄器擷取格式化內容，驗證載具、信箱及買受人姓名遮罩，並核對異常輸入不新增日誌行。
使用邊界與維護：只用測試建立的合成資料，記錄器無外部輸出，不保存狀態物件、例外、連線或註冊。每個案例的字串輸出只由該案例持有。
失敗時由 xUnit 診斷未符合的遮罩或輸出內容，不接觸真的密鑰與個資。
*/
using Microsoft.Extensions.Logging;
using SpeechMessage.Invoicing.Models;
using Xunit;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>保護診斷輸出與原始發票資料之間的邊界。</summary>
public sealed class SellerDiagnosticsTests
{
    private static readonly Action<ILogger, string, string, string, SellerProfile, Exception?> WriteDiagnostic =
        LoggerMessage.Define<string, string, string, SellerProfile>(LogLevel.Information, new EventId(1),
            "載具 {Carrier} 信箱 {Email} 買方 {Buyer} 賣方設定 {Profile}");

    /// <summary>正常與不合法的個資欄位在實際日誌內都不保留完整輸入或秘密。</summary>
    [Fact]
    public void Diagnostics_NoSecretsOrFullPersonalDataInLogs()
    {
        var logger = new CaptureLogger();
        var carrier = "/" + "SYN0001";
        const string email = "synthetic-buyer@example.test";
        const string name = "陳合成";
        const string syntheticSecret = "合成測試秘密";
        var profile = new SellerProfile(new SellerScope(Guid.NewGuid(), "Synthetic", SellerKind.Platform, null),
            "00000000", "合成賣方", "Fake", IssueMode.Managed, InvoicingEnvironment.Test, 2, true, syntheticSecret);
        WriteDiagnostic(logger,
            SellerDiagnostics.MaskCarrier(carrier), SellerDiagnostics.MaskEmail(email),
            SellerDiagnostics.MaskBuyerName(name), profile, null);

        Assert.Contains("***0001", logger.Message, StringComparison.Ordinal);
        Assert.Contains("***@example.test", logger.Message, StringComparison.Ordinal);
        Assert.Contains("陳***", logger.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(carrier, logger.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(email, logger.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(name, logger.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticSecret, logger.Message, StringComparison.Ordinal);
        Assert.Equal("***", SellerDiagnostics.MaskCarrier("SYN\n789"));
        Assert.Equal("***", SellerDiagnostics.MaskEmail("local@unsafe\n.test"));
        Assert.Equal("***", SellerDiagnostics.MaskBuyerName("陳"));
    }

    /// <summary>只保存最後一筆格式化測試訊息，無緩衝佇列、外部輸出或處置責任。</summary>
    private sealed class CaptureLogger : ILogger
    {
        /// <summary>此案例唯一的合成日誌輸出。</summary>
        public string Message { get; private set; } = string.Empty;

        /// <summary>此記錄器不保存範圍資料。</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>允許測試中的標準資訊訊息進入格式化。</summary>
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        /// <summary>使用實際日誌格式化器，避免測試直接檢查未渲染的模板。</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Message = formatter(state, exception);
    }
}
