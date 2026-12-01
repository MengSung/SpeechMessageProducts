/*
檔案整體說明
目的與定位：在 HTTP／排程可信入口產生診斷追查值；共用 provider 只讀本次執行的伺服器識別，不採用 ILogger 任意 scope、Activity、header 或租戶資料。
主要功能與流程：以不可從字串建立的值型別延續同一次工作，必要時由排程終態 filter 短暫恢復原值。輸出僅 N 格式隨機 GUID，與每筆獨立 incident 分工。
使用邊界與維護：AsyncLocal 只保留本次 holder，無 HttpContext、例外或可變業務 scope；Dispose 清空 holder 後還原前值，使延後執行的子流程也不能讀到已結束的關聯。開始與結束須在同一 awaited 執行範圍。無 I/O、背景工作或全域追蹤清冊。
*/
namespace ToolUtilityNameSpace.Diagnostics;

/// <summary>只能由本組件以隨機值建立的診斷關聯，不構成授權或服務端身分。</summary>
public readonly struct ExceptionTrace
{
    private static readonly AsyncLocal<Scope?> Ambient = new();
    private readonly Guid id;

    private ExceptionTrace(Guid id) => this.id = id;

    /// <summary>建立獨立的安全關聯；不依賴上層 traceparent 或 caller 的任何欄位。</summary>
    public static ExceptionTrace New() => new(Guid.NewGuid());

    /// <summary>僅捕捉有效的純值，可交同一工作終態處理，禁止放入工作資料或全域集合。</summary>
    public static ExceptionTrace Current => Ambient.Value is { } scope && scope.IsActive ? scope.Trace : default;

    /// <summary>固定格式公開追查值；未進入可信範圍時沒有值，不能拿 caller ID 填補。</summary>
    public string? Id => id == Guid.Empty ? null : id.ToString("N");

    /// <summary>開啟可撤回的執行範圍；終態處理也需使用 using，確保離開後讀不到此值。</summary>
    public IDisposable Enter() => new Scope(this);

    /// <summary>單一執行範圍的持有者；Dispose 可重入並使已複製的 ExecutionContext 失效。</summary>
    private sealed class Scope : IDisposable
    {
        private Scope? previous;
        private int active = 1;

        /// <summary>只複製不可變的伺服器識別並保存可還原的父範圍。</summary>
        internal Scope(ExceptionTrace trace)
        {
            Trace = trace;
            previous = Ambient.Value;
            Ambient.Value = this;
        }

        /// <summary>此範圍的伺服器診斷索引，不含請求欄位。</summary>
        internal ExceptionTrace Trace { get; }

        /// <summary>跨非同步邊界查核目前範圍仍未退出。</summary>
        internal bool IsActive => Volatile.Read(ref active) != 0;

        /// <summary>先撤回，再只還原自己擁有的 ambient；不在已退出的子流程串接父值。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref active, 0) == 0) return;
            if (ReferenceEquals(Ambient.Value, this)) Ambient.Value = previous;
            previous = null;
        }
    }
}
