/*
 * 檔案整體說明
 *
 * 目的與定位：此檔真正由 SpeechMessage.Hosting 組件編譯，保留 ToolUtilityNameSpace.Diagnostics 供舊來源相容；ToolUtility 僅以型別轉送指向本唯一實作。
 * Debug／Release 共用的錯誤輸出 owner，依啟動快照獨立啟用檔案與 LINE。 雙開先完成 JSONL 落檔及 flush 再放入最多 64 筆的 LINE 佇列；LINE-only 不寫檔。
 * 不保存例外、請求、身分或驗證資料。 每個部署目錄最多保留目前檔與五份備份，單筆不超過 4 KiB；正常路徑不執行任何 I/O。
 * F11固定產品僅在sender呼叫前加前綴，queue／檔案仍是原安全JSON，通知失敗沿同一incident記狀態。
 * P5-12 的失敗彙總另有純值白名單入口，只接受已核定教會 GUID、筆數與封閉 UTC 窗，
 * 沿用同一 Write／flush／有界通知管線，不把動態摘要塞進 exception.Message 或 operation。
 * F3 沙箱 outbox 另以 ReportPersistedFailure 傳入穩定 incident、原始 UTC、固定產品與操作；
 * caller 只可重建同型別安全例外，輸出明標 Reconstructed，位置與堆疊屬於接收端投影，
 * 不宣稱保留跨程序前的原例外堆疊。入口不保存 durable incident 去重快取，僅沿用 weak key；
 * Dataverse CAS owner 負責跨程序去重，crash 後同 incident 可能至少一次重送，不承諾 exactly once。
 *
 * 主要功能與流程：
 * 本檔宣告 ExceptionDiagnostics。
 * - 建立獨立 owner。directory 必須由部署組合根提供，不能來自 request。 命名 mutex 讓相同目錄的多程序輪替不會互相覆寫；只在錯誤落檔期間持有。
 * - 啟動唯一通知 consumer。sender 必須遵守 cancellation，且由呼叫端在本 owner drain 後釋放。 不繼承呼叫者 ExecutionContext，避免 request 的
 * AsyncLocal 身分流入長命背景工作。
 * - 在功能確定失敗的邊界呼叫。相同例外實例以 weak key 去重，不延長例外生命； 只有呼叫者 token 已取消的 OperationCanceledException 視為正常取消，內部逾時仍須記錄。 不讀
 * Message、Data、原始 StackTrace 或使用者值。true 表示已落檔，或 LINE-only 已入列， 不代表 LINE 已送達。雙開時磁碟失敗不發送 LINE；全關回傳 false，且無檔案／通知副作用。
 * - 字段僅接受開發者擁有的型別／方法符號並限制 80 字；這不是任意文字的去識別化器。 呼叫端禁止傳入 route 實值、request identifier、姓名或 log formatter 的動態內容。
 * 電子發票存證逾期預警沿用共用輸出，由 SQL 原子去重後只提交事件 ID、賣方內部 ID、UTC 與固定張數。
 * 主要操作入口包含 StartNotifications、Report、ReportPersistedFailure、Symbol、StackSymbols、Write、AppendWithinDegradedCap、WriteStatus、Emergency；
 * 其餘入口見下方成員契約。
 *
 * 使用邊界與維護：
 * 本檔的前置條件、錯誤及資源責任以各型別／成員契約為準；此導讀不把呼叫參數視為授權，也不擴張被借入依賴的所有權。
 * 變更介面、資料格式、取消或清理順序時，須一併核對下列合作檔案及對應測試，不能只改目前檔案。
 * 可沿 SpeechMessage.Hosting/Diagnostics/ExceptionReporting.cs 追查目前工作樹中的合作／使用位置。
 */
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ToolUtilityNameSpace.Diagnostics;

/// <summary>
/// Debug／Release 共用的錯誤輸出 owner，依啟動快照獨立啟用檔案與 LINE。
/// 雙開先完成 JSONL 落檔及 flush 再放入最多 64 筆的 LINE 佇列；LINE-only 不寫檔。
/// 不保存例外、請求、身分或驗證資料。
/// 每個部署目錄最多保留目前檔與五份備份，單筆不超過 4 KiB；正常路徑不執行任何 I/O。
/// </summary>
public sealed class ExceptionDiagnostics : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly long _maximumFileBytes;
    private readonly Mutex? _fileMutex;
    private readonly ExceptionOutputOptions _outputOptions;
    private readonly ConditionalWeakTable<Exception, object> _reported = new();
    private readonly Channel<string> _notifications = Channel.CreateBounded<string>(
        new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource _stop = new();
    private readonly AsyncLocal<bool> _sending = new();
    private Task? _consumer;
    private Task? _disposeTask;
    private bool _closed;

    /// <summary>
    /// 建立獨立 owner。directory 必須由部署組合根提供，不能來自 request。
    /// 命名 mutex 讓相同目錄的多程序輪替不會互相覆寫；只在錯誤落檔期間持有。
    /// </summary>
    public ExceptionDiagnostics(string directory, long maximumFileBytes = 5 * 1024 * 1024,
        ExceptionOutputOptions? outputOptions = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumFileBytes, 4096L);
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _maximumFileBytes = maximumFileBytes;
        _outputOptions = outputOptions ?? new ExceptionOutputOptions();
        var normalized = OperatingSystem.IsWindows() ? _directory.ToUpperInvariant() : _directory;
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        // 關閉檔案輸出時不取得具名 mutex，LINE-only 不依賴檔案／跨程序物件權限。
        if (_outputOptions.WriteExceptionLog)
            _fileMutex = new Mutex(false, (OperatingSystem.IsWindows() ? "Global\\" : "") + "ExceptionLog-" + identity);
    }

    /// <summary>
    /// 啟動唯一通知 consumer。sender 必須遵守 cancellation，且由呼叫端在本 owner drain 後釋放。
    /// 不繼承呼叫者 ExecutionContext，避免 request 的 AsyncLocal 身分流入長命背景工作。
    /// </summary>
    public void StartNotifications(Func<string, CancellationToken, Task> sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_outputOptions.SendLine) return;
            if (_consumer != null) throw new InvalidOperationException("Notification consumer already started.");
            if (ExecutionContext.IsFlowSuppressed()) _consumer = Task.Run(() => ConsumeAsync(sender));
            else
            {
                using (ExecutionContext.SuppressFlow()) _consumer = Task.Run(() => ConsumeAsync(sender));
            }
        }
    }

    /// <summary>
    /// 在功能確定失敗的邊界呼叫。相同例外實例以 weak key 去重，不延長例外生命；
    /// 只有呼叫者 token 已取消的 OperationCanceledException 視為正常取消，內部逾時仍須記錄。
    /// 只從可信入口讀伺服器診斷關聯；不讀 Message、Data、原始 StackTrace 或使用者值。true 表示已落檔，或 LINE-only 已入列，
    /// 不代表 LINE 已送達。雙開時磁碟失敗不發送 LINE；全關回傳 false，且無檔案／通知副作用。
    /// </summary>
    // P1已編譯呼叫端的四參數ABI必須保持原順序；只豁免此既有簽章的排列建議，
    // 不豁免caller cancellation、內部timeout或通知保序的行為驗證。
    [SuppressMessage("Design", "CA1068:CancellationToken parameters must come last",
        Justification = "Preserves the existing four-parameter ToolUtility ABI and optional defaults for forwarded callers.")]
    public bool Report(Exception? exception, string operation, CancellationToken cancellationToken = default,
        bool notify = true)
    {
        lock (_gate)
        {
            if (_closed || (exception != null && _reported.TryGetValue(exception, out _))) return false;
            var sendLine = _outputOptions.SendLine && notify && !_sending.Value;
            if (!_outputOptions.WriteExceptionLog && !sendLine) return false;
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                // middleware 已確認正常取消時仍留 weak marker，避免外層 framework logger 再次上報。
                _reported.Add(exception, new object());
                return false;
            }
            try
            {
                var incidentId = Guid.NewGuid().ToString("N");
                var record = JsonSerializer.Serialize(new
                {
                    IncidentId = incidentId,
                    TraceId = ExceptionTrace.Current.Id,
                    Utc = DateTimeOffset.UtcNow,
                    Operation = Symbol(operation),
                    ExceptionType = Symbol(exception?.GetType().FullName ?? "ReportedError"),
                    Location = Symbol(exception?.TargetSite?.DeclaringType?.FullName) + "." +
                               Symbol(exception?.TargetSite?.Name),
                    HResult = exception?.HResult ?? 0,
                    Stack = StackSymbols(exception)
                }, JsonOptions);
                return Publish(record, incidentId, sendLine, exception);
            }
            catch
            {
                Emergency("ExceptionLogWriteFailed");
                return false;
            }
        }
    }

    /// <summary>
    /// 將 F3 沙箱 outbox 的已持久化失敗送入既有 Publish→flush→有界 LINE 管線。
    /// 只接受非空 incident、零 offset UTC、三種固定產品及 ProductMismatch 操作，
    /// 不把可清洗字串當成可信輸入，也不接受原始 payload 或例外本文。
    /// </summary>
    /// <param name="exception">
    /// caller 依持久事件重建的同型別安全例外，不能還原原程序堆疊；輸出以
    /// ExceptionProjection=Reconstructed 明標，Location／Stack 僅投影此接收端實例。
    /// 不讀 Message、Data、ToString 或原始 StackTrace 字串；只留有界型別與程式符號。
    /// </param>
    /// <param name="incidentId">持久事件的穩定非空 GUID，日誌與 LINE 原樣使用其 N 格式。</param>
    /// <param name="occurrenceUtc">持久事件的原始發生時間，必須 offset 為零，不以接收時間取代。</param>
    /// <param name="product">僅允許精確 GoodShepherd2、GoodButler 或 GoodGuild，不構成租戶授權。</param>
    /// <param name="operation">caller 擁有的固定 SlotRequest.ProductMismatch，禁止任何動態內容。</param>
    /// <param name="cancellationToken">
    /// 僅此 caller token 已取消的 OperationCanceledException 屬正常取消並留下 weak marker；
    /// 例外內部 token 的逾時仍是失敗，非 OCE 故障亦不因 caller 取消而略過。
    /// </param>
    /// <returns>
    /// 與 Report 相同，true 只代表落檔或 LINE-only 入列接受，不保證送達；
    /// 全關、已關閉、同例外重報或輸出失敗回傳 false。雙開先 flush，滿載保留既有狀態語義。
    /// </returns>
    /// <remarks>
    /// 不保留 durable incident 快取；同實例僅以共用 weak key 去重，不延長例外、request、
    /// 身分或憑證生命。Dataverse CAS owner 負責跨程序去重；crash 可造成相同 incident
    /// 至少一次重送，不能承諾 exactly once。僅安全 JSON 值進入既有 64 筆 queue，
    /// 由本 owner 在 DisposeAsync 排空／取消並清除；sender 由外層於 drain 後釋放。
    /// </remarks>
    /// <exception cref="ArgumentNullException">exception 為 null，尚未產生任何輸出。</exception>
    /// <exception cref="ArgumentException">incident、UTC、產品或操作不符白名單，尚未產生任何輸出。</exception>
    public bool ReportPersistedFailure(Exception exception, Guid incidentId, DateTimeOffset occurrenceUtc,
        string product, string operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (incidentId == Guid.Empty || occurrenceUtc.Offset != TimeSpan.Zero ||
            product is not ("GoodShepherd2" or "GoodButler" or "GoodGuild") ||
            !string.Equals(operation, "SlotRequest.ProductMismatch", StringComparison.Ordinal))
            throw new ArgumentException("Persisted failure requires a stable identity, UTC and approved product/operation.");

        lock (_gate)
        {
            if (_closed || _reported.TryGetValue(exception, out _)) return false;
            var sendLine = _outputOptions.SendLine && !_sending.Value;
            if (!_outputOptions.WriteExceptionLog && !sendLine) return false;
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                _reported.Add(exception, new object());
                return false;
            }
            try
            {
                var incident = incidentId.ToString("N");
                var record = JsonSerializer.Serialize(new
                {
                    IncidentId = incident,
                    Utc = occurrenceUtc,
                    Product = product,
                    Operation = operation,
                    ExceptionProjection = "Reconstructed",
                    ExceptionType = Symbol(exception.GetType().FullName),
                    Location = Symbol(exception.TargetSite?.DeclaringType?.FullName) + "." +
                               Symbol(exception.TargetSite?.Name),
                    HResult = exception.HResult,
                    Stack = StackSymbols(exception)
                }, JsonOptions);
                return Publish(record, incident, sendLine, exception);
            }
            catch { Emergency("ExceptionLogWriteFailed"); return false; }
        }
    }

    /// <summary>
    /// 將已由發票 SQL 去重的紅燈事件送入共用落檔及 LINE 管線，只傳事件識別、賣方內部代碼、
    /// 筆數和固定操作。資料庫的事件擁有者負責跨程序去重；本方法不保存發票、Session 或例外。
    /// </summary>
    /// <param name="incidentId">已寫入電子發票稽核表的穩定事件主鍵。</param>
    /// <param name="sellerId">經部署和資料庫共同核對的賣方內部代碼。</param>
    /// <param name="occurrenceUtc">事件原始的零 offset UTC 時間。</param>
    /// <returns>同共用診斷的輸出接受狀態，雙開仍需先落檔及 flush。</returns>
    public bool ReportInvoiceDeadline(Guid incidentId, Guid sellerId, DateTimeOffset occurrenceUtc)
    {
        if (incidentId == Guid.Empty || sellerId == Guid.Empty || occurrenceUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Invoice deadline diagnostics require stable identities and UTC.");

        lock (_gate)
        {
            if (_closed) return false;
            var sendLine = _outputOptions.SendLine && !_sending.Value;
            if (!_outputOptions.WriteExceptionLog && !sendLine) return false;
            try
            {
                var incident = incidentId.ToString("N");
                var record = JsonSerializer.Serialize(new
                {
                    IncidentId = incident,
                    Utc = occurrenceUtc,
                    Operation = "Invoicing.DepositDeadline",
                    SellerId = sellerId,
                    Count = 1
                }, JsonOptions);
                return Publish(record, incident, sendLine);
            }
            catch { Emergency("ExceptionLogWriteFailed"); return false; }
        }
    }

    /// <summary>
    /// 由已驗部署來源的失敗彙總呼叫；白名單僅正式教會 ID、筆數及至多一小時 UTC 窗。
    /// 不接受任意文字、例外本文、活動、個資或憑證；去重由排程 owner 的窗界線負責。
    /// true 只代表落檔或入列，不代表 LINE 送達；四種輸出組合與既有 Report 完全相同。
    /// </summary>
    public bool ReportFailureSummary(Guid churchId, long count, DateTimeOffset windowStartUtc, DateTimeOffset windowEndUtc)
    {
        if (churchId == Guid.Empty || count is <= 0 or > 1000000000 ||
            windowStartUtc.Offset != TimeSpan.Zero || windowEndUtc.Offset != TimeSpan.Zero ||
            windowEndUtc <= windowStartUtc || windowEndUtc - windowStartUtc > TimeSpan.FromHours(1))
            throw new ArgumentException("Failure summary requires a formal identity, bounded count and closed UTC window.");
        lock (_gate)
        {
            var sendLine = _outputOptions.SendLine && !_sending.Value;
            if (_closed || (!_outputOptions.WriteExceptionLog && !sendLine)) return false;
            try
            {
                var incidentId = Guid.NewGuid().ToString("N");
                var record = JsonSerializer.Serialize(new
                {
                    IncidentId = incidentId, Utc = DateTimeOffset.UtcNow, Operation = "Messaging.FailureSummary",
                    ChurchId = churchId, Count = count, WindowStartUtc = windowStartUtc, WindowEndUtc = windowEndUtc
                }, JsonOptions);
                return Publish(record, incidentId, sendLine);
            }
            catch { Emergency("ExceptionLogWriteFailed"); return false; }
        }
    }

    /// <summary>
    /// 僅在 _gate 內共用發布；雙開先 flush，LINE-only 不落檔，滿載只走既有狀態後備。
    /// 只有成功落檔後才標記 exception weak key，不會延長原例外或任何來源資料的生命。
    /// </summary>
    private bool Publish(string record, string incidentId, bool sendLine, Exception? exception = null)
    {
        if (_outputOptions.WriteExceptionLog && !Write(record)) return false;
        if (exception != null) _reported.Add(exception, new object());
        if (sendLine && !_notifications.Writer.TryWrite(record))
        {
            WriteStatus("LineQueueFull", incidentId);
            return _outputOptions.WriteExceptionLog;
        }
        return true;
    }

    /// <summary>
    /// 字段僅接受開發者擁有的型別／方法符號並限制 80 字；這不是任意文字的去識別化器。
    /// 呼叫端禁止傳入 route 實值、request identifier、姓名或 log formatter 的動態內容。
    /// </summary>
    private static string Symbol(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "unknown";
        var output = new StringBuilder(Math.Min(value.Length, 80));
        foreach (var c in value)
        {
            if (output.Length == 80) break;
            output.Append(char.IsLetterOrDigit(c) || c is '.' or '_' or '+' or '-' ? c : '_');
        }
        return output.ToString();
    }

    /// <summary>
    /// 最多五層程式符號與 PDB 行號，不輸出原始路徑／參數／訊息，方便定位 Release 故障。
    /// 無 PDB 時行號為 0；不保存 StackTrace 或 MethodBase 物件。
    /// </summary>
    private static string StackSymbols(Exception? exception)
    {
        if (exception == null) return "";
        var trace = new StackTrace(exception, true);
        var symbols = new StringBuilder();
        for (var i = 0; i < Math.Min(trace.FrameCount, 5); i++)
        {
            var frame = trace.GetFrame(i);
            var method = frame?.GetMethod();
            symbols.Append(Symbol(method?.DeclaringType?.FullName + "." + method?.Name));
            symbols.Append(':').Append(frame?.GetFileLineNumber() ?? 0).Append(';');
        }
        return symbols.ToString();
    }

    /// <summary>
    /// 跨程序鎖最多等一秒；UTF-8 無 BOM、CRLF、flush(true) 成功後才允許 LINE 入列。
    /// stream 與 mutex 取得權在 finally／using 確定性釋放。磁碟滿或拒絕存取回 stderr，
    /// 不遞迴寫入同一 logger；不得將診斷檔放在 wwwroot 或公開檔案服務目錄。
    /// </summary>
    private bool Write(string record)
    {
        var acquired = false;
        try
        {
            try { acquired = _fileMutex!.WaitOne(TimeSpan.FromSeconds(1)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) { Emergency("ExceptionLogLockTimeout"); return false; }
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, "Exception.log");
            var bytes = Encoding.UTF8.GetBytes(record + "\r\n");
            if (bytes.Length > 4096) throw new InvalidOperationException("Diagnostic record size exceeded.");
            if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > _maximumFileBytes)
            {
                try
                {
                    for (var i = 5; i >= 1; i--)
                    {
                        var target = Path.Combine(_directory, $"Exception.{i}.log");
                        var source = i == 1 ? path : Path.Combine(_directory, $"Exception.{i - 1}.log");
                        if (File.Exists(source)) File.Move(source, target, true);
                    }
                }
                catch
                {
                    // 外部讀取器未開放 delete share 時無法輪替；先保留原始證據，
                    // 只允許在兩倍正常上限內降級附加。每次新事件仍會重試輪替，
                    // 讀取器釋放後即恢復五份備份策略；達硬上限則拒絕寫入，
                    // 避免以無界檔案成長換取告警，且不會在未 flush 時入列 LINE。
                    Emergency("ExceptionLogRotationFailed");
                    return AppendWithinDegradedCap(path, bytes);
                }
            }
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch { Emergency("ExceptionLogWriteFailed"); return false; }
        finally { if (acquired) _fileMutex!.ReleaseMutex(); }
    }

    /// <summary>
    /// 輪替遭外部讀取器拒絕時的有限降級路徑。允許檔案暫時成長至正常上限兩倍，
    /// 使用允許其他讀取器且禁止並行寫入的短生命串流，並以 flush(true) 確保證據已落盤。
    /// 下一筆事件會再次嘗試輪替；硬上限內無法開啟或寫入時回傳 false，呼叫端不得通知 LINE。
    /// </summary>
    private bool AppendWithinDegradedCap(string path, byte[] bytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var currentLength = stream.Length;
            var hardCap = _maximumFileBytes > long.MaxValue / 2 ? long.MaxValue : _maximumFileBytes * 2;
            if (currentLength > hardCap - bytes.Length)
            {
                Emergency("ExceptionLogDegradedCapReached");
                return false;
            }

            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch
        {
            Emergency("ExceptionLogWriteFailed");
            return false;
        }
    }

    /// <summary>通知狀態按檔案開關寫本地或固定 stderr；不包含 provider 回應、不再次入列。</summary>
    private void WriteStatus(string status, string? incident)
    {
        // LINE-only 的發送失敗、滿載與關機狀態只能輸出固定 stderr，不能繞過檔案開關。
        if (_outputOptions.WriteExceptionLog)
            Write(JsonSerializer.Serialize(new { Utc = DateTimeOffset.UtcNow, Status = status, Incident = incident }));
        else Emergency(status);
    }

    /// <summary>最後保底不讀原例外，避免磁碟錯誤把機密路徑或例外文字送到 stdout。</summary>
    private static void Emergency(string code)
    {
        try { Console.Error.WriteLine("[ExceptionDiagnostics] " + code); } catch { }
    }

    /// <summary>
    /// 單一 reader 逐筆傳送；每筆最多五秒。sender 故障只記狀態；關機取消後剩餘摘要
    /// 由 Dispose 清空。未加入自動重試，以免不確定已送達時造成管理者收到重複訊息。
    /// </summary>
    private async Task ConsumeAsync(Func<string, CancellationToken, Task> sender)
    {
        try
        {
            await foreach (var message in _notifications.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    // sender 路徑若透過任何 ILogger 再報錯，只允許落檔，避免背景工作互相生出告警。
                    _sending.Value = true;
                    var outgoing = _outputOptions.Product is { } product ? "[" + product + "] " + message : message;
                    await sender(outgoing, timeout.Token).ConfigureAwait(false);
                }
                catch
                {
                    using var incident = JsonDocument.Parse(message);
                    lock (_gate) WriteStatus("LineDeliveryFailed", incident.RootElement.GetProperty("IncidentId").GetString());
                }
                finally { _sending.Value = false; }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    /// <summary>
    /// 停止接收並等待最多五秒 drain，再取消可取消的 sender 並等待實際完成，
    /// 最後清空摘要、weak keys、CTS 與 mutex。多次 Dispose 共用同一完成 task，
    /// 防止任何 consumer 尚未停止時提前釋放 I/O 資源。
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposeTask != null) return new ValueTask(_disposeTask);
            _closed = true;
            _notifications.Writer.TryComplete();
            _disposeTask = FinishAsync();
            return new ValueTask(_disposeTask);
        }
    }

    /// <summary>只由 Dispose 啟動一次；有限關機計時器本身也以 using 釋放。</summary>
    private async Task FinishAsync()
    {
        if (_consumer != null)
        {
            using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await _consumer.WaitAsync(drain.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { _stop.Cancel(); await _consumer.ConfigureAwait(false); }
        }
        lock (_gate)
        {
            var remaining = 0;
            while (_notifications.Reader.TryRead(out _)) remaining++;
            if (remaining > 0) WriteStatus("LinePendingAtShutdown", remaining.ToString(CultureInfo.InvariantCulture));
            _reported.Clear();
            _consumer = null;
            _stop.Dispose();
            _fileMutex?.Dispose();
        }
    }
}
