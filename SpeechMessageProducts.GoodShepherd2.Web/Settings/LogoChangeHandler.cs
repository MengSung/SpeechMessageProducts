/*
檔案整體說明

目的與定位：把 G1-6 教會設定的公開 Logo 輸入交由 F7 既有發布器。同時維持好牧人 2.0
要求的 PNG、正方形及 1 MiB 限制，不在教會設定另建解碼器、背景工作或公開路徑。

主要功能與流程：從伺服器已授權的教會建立固定產品範圍，使用短生命期的唯讀串流閘門。
F7 已取得容量並啟動逾時後才開始讀取。閘門只保留 PNG 開頭的 24 個位元組供驗證與重播，
整筆來源最多讀取 1 MiB 加一個位元組。F7 負責完整解碼、文件發布、失敗清理及輸出 SHA。
C-036 入口在讀來源前先登記原作業，發布前持久化完整摘要及同作業 F4 回收工作。已有素材可在重啟時讀回，
無確認結果保留原登記供查證。C-036 在同教會鎖內完成發布，先存未明狀態再送設定提交。
已發起的作業只讀回相同素材與權威設定，不重新提交或補發布缺檔。
平台 SQL 鎖內再取得 F7 本機把手，直到發布及設定 I/O 返回才歸還，以涵蓋平台連線意外中斷。

使用邊界與維護：呼叫端驗證 F8 操作者及教會，並擁有上傳來源。處理器不持有來源、
憑證或結果，DI 負責 F7 生命週期。每次呼叫在發布或故障後關閉閘門，來源由呼叫端處置。
預期輸入拒絕只帶固定訊息。取消與真正 I/O 故障原樣交上層。設定只由呼叫端提供的受保護委派提交。
*/
using System.Buffers.Binary;
using SpeechMessage.Assets;
using SpeechMessageProducts.GoodShepherd.Core.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>依權威教會範圍發布符合 G1-6 輸入條件的公開 Logo，回傳 F7 已完成的素材描述。</summary>
/// <param name="store">Host 唯一持有的 F7 素材存放服務。</param>
/// <param name="fileGate">與 F7 共用本機根的 C-036 互斥服務。舊版非追蹤發布無須此依賴。</param>
/// <param name="reclaimSchedule">正式部署的 F4 回收排程。舊版非追蹤發布及本機存放測試可省略。</param>
internal sealed class LogoChangeHandler(IPublicAssetStore store, TrackedLogoFileGate? fileGate = null,
    TrackedLogoReclaimSchedule? reclaimSchedule = null)
{
    /// <summary>在 F7 執行範圍內驗證並發布單一來源；來源不移轉所有權。</summary>
    /// <param name="church">由 Host 核對 F8 權限後取得的正式教會範圍。</param>
    /// <param name="source">從目前位置開始的可讀來源，支援合作取消並由呼叫端擁有。</param>
    /// <param name="cancellationToken">只作用於本次發布，由 F7 傳遞至來源。</param>
    /// <returns>F7 已完成發布的 HTTPS 網址及內容 SHA，可用於後續版本提交。</returns>
    public async Task<PublicAsset> PublishAsync(AuthorizedChurch church, Stream source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(church);
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (!source.CanRead)
            throw new ArgumentException("教會 Logo 來源不可讀。", nameof(source));

        using var input = new ChurchLogoInput(source);
        return await store.PutTenantLogoAsync(new AssetScope("GoodShepherd2", church.Id), input, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>在平台 SQL 鎖內登記與發布同一作業素材，再等待受保護設定提交。已發布素材從原作業讀回。</summary>
    /// <typeparam name="T">提交回呼的結果型別，由呼叫端提供，不能借出任何鎖或 I/O 資源。</typeparam>
    /// <param name="church">伺服器已核對的教會，不接收上傳參數作為授權。</param>
    /// <param name="operationId">伺服器配置並在重試保持相同的作業識別。</param>
    /// <param name="source">呼叫者擁有的可讀 PNG，沒有既有素材時才借讀。</param>
    /// <param name="registry">固定平台 SQL 的持久登記器，不由本次作業處置。</param>
    /// <param name="commit">同教會同作業的受保護設定提交，完整返回後才離開鎖。排程另行執行。</param>
    /// <param name="readCommitted">唯讀查證同教會、作業識別及原素材的設定。無法證實時回空。</param>
    /// <param name="ct">本次合作式取消，直到 SQL 與檔案操作已返回才離開。</param>
    /// <returns>發布及設定提交都完成後的結果。提交不明時保留素材及原登記供查證。</returns>
    internal Task<T> PublishTrackedAsync<T>(AuthorizedChurch church, Guid operationId, Stream source,
        SqlTrackedLogoRegistry registry, Func<PublicAsset, CancellationToken, Task<T>> commit,
        Func<PublicAsset, CancellationToken, Task<T?>> readCommitted, CancellationToken ct) where T : class
    {
        ArgumentNullException.ThrowIfNull(church);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(readCommitted);
        if (!source.CanRead)
            throw new ArgumentException("教會 Logo 來源不可讀。", nameof(source));
        if (store is not FileSystemPublicAssetStore tracked || fileGate is null)
            throw new InvalidOperationException("未配置可恢復的公開 Logo 儲存。");

        var scope = new AssetScope(GoodShepherd2Product.Name, church.Id);
        return registry.RunExclusiveAsync(scope, async token =>
        {
            using var held = fileGate.Acquire(scope, token);
            var registration = await registry.ReserveAsync(scope, operationId, token).ConfigureAwait(false);
            var published = await PrepareTrackedAssetAsync(scope, operationId, source, registration, registry, tracked, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            T result;
            if (registration.CommitState == TrackedLogoCommitState.NotAttempted)
            {
                await registry.BeginCommitAsync(scope, operationId, registration.Suffix, published.Sha256, token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                result = await commit(published, token).ConfigureAwait(false);
            }
            else
            {
                result = await readCommitted(published, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Logo 設定尚無權威提交證據。");
            }
            await registry.ConfirmCommitAsync(scope, operationId, registration.Suffix, published.Sha256, token)
                .ConfigureAwait(false);
            return result;
        }, ct);
    }

    /// <summary>持鎖期間借用來源發布或讀回原素材，檔案處置完成後才回傳公開描述。</summary>
    private async Task<PublicAsset> PrepareTrackedAssetAsync(AssetScope scope, Guid operationId, Stream source,
        TrackedLogoRegistration registration, SqlTrackedLogoRegistry registry, FileSystemPublicAssetStore tracked,
        CancellationToken ct)
    {
        if (registration.Sha256 is { } digest &&
            await tracked.ReadTrackedTenantLogoAsync(scope, registration.Suffix, digest, ct).ConfigureAwait(false) is { } existing)
            return existing;
        if (registration.CommitState != TrackedLogoCommitState.NotAttempted)
            throw new InvalidOperationException("已發起的 Logo 作業缺少原素材。");

        using var input = new ChurchLogoInput(source, trackedUpload: true);
        return await tracked.PutTrackedTenantLogoAsync(scope, input, registration.Suffix,
            async (asset, token) =>
            {
                await registry.RecordPreparedAsync(scope, operationId, registration.Suffix, asset.Sha256, token)
                    .ConfigureAwait(false);
                if (reclaimSchedule is not null)
                    await reclaimSchedule.ScheduleAsync(scope.TenantId, operationId, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
    }

    /// <summary>一次發布內供 F7 單一讀取者使用的來源閘門，不啟動 I/O 或擁有來源。</summary>
    /// <param name="source">由呼叫端擁有的來源，與閘門不共享讀取。</param>
    /// <param name="trackedUpload">追蹤上傳使用可由 HTTP 區分的預期輸入拒絕型別。</param>
    private sealed class ChurchLogoInput(Stream source, bool trackedUpload = false) : Stream
    {
        private const int MaximumBytes = 1024 * 1024;
        private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        private readonly byte[] _header = new byte[24];
        private int _consumed;
        private bool _ready;
        private bool _disposed;

        /// <summary>閘門只在本次 F7 呼叫內允許讀取。</summary>
        public override bool CanRead => !_disposed;

        /// <summary>來源驗證與大小限制均依序讀取，禁止回跳或任意定位。</summary>
        public override bool CanSeek => false;

        /// <summary>借用入口僅讀取，不修改來源。</summary>
        public override bool CanWrite => false;

        /// <summary>未知長度由讀取時限制，不能由呼叫端的長度宣告取代。</summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>不允許查詢或調整閘門位置，避免繞過開頭和累積長度驗證。</summary>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>同步讀取使用同一閘門，重播已驗證的開頭後才讀取後續資料。</summary>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>以有界範圍同步讀取，超額探測最多消耗一個位元組。</summary>
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.IsEmpty)
                return 0;
            if (!_ready)
                ValidateHeader(source.ReadAtLeast(_header, _header.Length, false));
            if (_consumed < _header.Length)
                return CopyHeader(buffer);
            return AddSourceRead(source.Read(buffer[..GetReadLength(buffer.Length)]));
        }

        /// <summary>陣列讀取委派到相同的非同步順序與取消路徑。</summary>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <summary>第一次讀取取得並驗證 PNG 開頭；取消不會遺留未等待的來源讀取。</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return 0;
            if (!_ready)
                ValidateHeader(await source.ReadAtLeastAsync(_header, _header.Length, false,
                    cancellationToken).ConfigureAwait(false));
            if (_consumed < _header.Length)
                return CopyHeader(buffer.Span);
            var read = await source.ReadAsync(buffer[..GetReadLength(buffer.Length)], cancellationToken).ConfigureAwait(false);
            return AddSourceRead(read);
        }

        /// <summary>唯讀閘門沒有寫入緩衝區可以 flush。</summary>
        public override void Flush() => throw new NotSupportedException();

        /// <summary>禁止跳過尚未驗證的來源資料。</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>禁止更改已借用來源的長度。</summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>禁止透過發布入口修改來源。</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>停用閘門並清除檔頭，不處置呼叫端來源。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                Array.Clear(_header);
            }
            base.Dispose(disposing);
        }

        /// <summary>只驗 PNG signature、第一個 IHDR 的固定長度及正方形尺寸，完整內容由 F7 解碼。</summary>
        private void ValidateHeader(int length)
        {
            if (length != _header.Length || !_header.AsSpan(0, 8).SequenceEqual(PngSignature)
                || BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(8, 4)) != 13
                || !_header.AsSpan(12, 4).SequenceEqual("IHDR"u8))
                throw InputError("教會 Logo 必須使用 PNG 檔案。");

            var width = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(16, 4));
            var height = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(20, 4));
            if (width == 0 || width != height)
                throw InputError("教會 Logo 必須為正方形。");
            _ready = true;
        }

        /// <summary>重播開頭並按實際交還位元組計數，讓小緩衝區也能讀到完整來源。</summary>
        private int CopyHeader(Span<byte> buffer)
        {
            var count = Math.Min(buffer.Length, _header.Length - _consumed);
            _header.AsSpan(_consumed, count).CopyTo(buffer);
            _consumed += count;
            return count;
        }

        /// <summary>每次只要求尚餘容量及一個探測位元組。</summary>
        private int GetReadLength(int requested) => Math.Min(requested, MaximumBytes + 1 - _consumed);

        /// <summary>超額立即拒絕，F7 不會收到超額資料作為正常完成的讀取。</summary>
        private int AddSourceRead(int count)
        {
            if (count > MaximumBytes - _consumed)
                throw InputError("教會 Logo 的來源大小不可超過 1 MiB。");
            _consumed += count;
            return count;
        }

        /// <summary>保留舊版呼叫例外契約，追蹤上傳可明確區分格式拒絕與其他設定或依賴錯誤。</summary>
        private ArgumentException InputError(string message) =>
            trackedUpload ? new LogoInputException(message) : new ArgumentException(message);
    }
}

/// <summary>預期的追蹤 PNG 輸入拒絕，呼叫端只回傳固定 HTTP 狀態。</summary>
internal sealed class LogoInputException(string message) : ArgumentException(message);
