/*
檔案整體說明
目的與定位：在 F12 父交易的 Windows 執行節點取得當次開機識別、單調刻度、頻率及 UTC 牆鐘，
交由 F12ClockAuthority 與獨立提交的錨點和高水位比對。此處僅提供觀察值，無權延長錨點或保留期限。
主要流程：固定查詢本機系統開機資訊，取同機高解析度刻度和牆鐘，確認回傳形狀及核定節點後產生純值。
信任與生命週期：來源限定執行主機，沒有呼叫者或組織輸入。每次同步查詢只借用一次固定長度值型緩衝區，
離開呼叫即結束使用，不持有控制代碼、計時器、工作、快取或使用者資料。並行呼叫各自獨立，無背景重試。
失敗與驗證：原生介面不可用、權限不足或查詢異常均中止父交易。離線測試驗證異常形狀與跨開機拒絕；
部署仍須在實際外掛身分驗證原生介面可用，獨立錨點取樣端須使用相同的開機資訊與計數器來源。
*/
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>
/// 在核定 Windows 節點擷取一次本機時間證據。跨程序共用的開機識別只來自核心，
/// 避免將程序回收誤判成重新開機，或由可調整的牆鐘反推開機時間。
/// </summary>
internal static class F12WindowsClock
{
    private const int SystemBootEnvironmentInformation = 90;
    private const int BootEnvironmentSize = 32;

    /// <summary>
    /// 以固定配置接收 Windows 的 SYSTEM_BOOT_ENVIRONMENT_INFORMATION。
    /// 僅解讀開頭的 GUID，後續韌體種類、對齊及啟動旗標保留空間供系統填入。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = BootEnvironmentSize)]
    private struct BootEnvironment
    {
        /// <summary>本次系統開機的識別，只有查詢成功且回傳大小相符才能作為證據。</summary>
        [FieldOffset(0)]
        internal Guid BootIdentifier;
    }

    /// <summary>
    /// 單次同步讀取原生開機資訊，輸出緩衝由執行階段管理。呼叫失敗須保留原例外，
    /// 回傳狀態與實際長度則交由取樣檢查一併驗證。
    /// </summary>
    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQuerySystemInformation(int informationClass, out BootEnvironment environment,
        int bufferSize, out int returnedSize);

    /// <summary>
    /// 由父交易在讀得已提交的錨點後呼叫。先取牆鐘再取刻度，避免中途排程暫停時沿用較早的
    /// 單調時間延長有效期。兩者誤差仍須由權威判定依當次錨點的容許值檢查。
    /// </summary>
    internal static F12ClockObservation Observe()
    {
        var node = Environment.MachineName;
        var status = NtQuerySystemInformation(SystemBootEnvironmentInformation, out var environment,
            BootEnvironmentSize, out var returnedSize);
        var wallUtc = DateTime.UtcNow;
        var counter = Stopwatch.GetTimestamp();
        return Validate(node, status, returnedSize, environment.BootIdentifier, Stopwatch.IsHighResolution,
            counter, Stopwatch.Frequency, wallUtc);
    }

    /// <summary>
    /// 驗證本機原生回覆與計數器形狀。低解析度模式可能依賴牆鐘，無法獨立驗證時間回退。
    /// 僅供本機取樣及離線故障注入，父交易不得經由訊息參數提供這些值。
    /// </summary>
    internal static F12ClockObservation Validate(string node, int status, int returnedSize, Guid boot,
        bool highResolution, long counter, long frequency, DateTime wallUtc)
    {
        if (node != "D365APP01" || status != 0 || returnedSize != BootEnvironmentSize || boot == Guid.Empty ||
            !highResolution || counter < 0 || frequency <= 0 || wallUtc.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("GS2_F12_WINDOWS_CLOCK_REJECTED");

        return new F12ClockObservation(node, boot, counter, frequency, wallUtc);
    }
}
