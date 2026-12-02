/*
檔案整體說明
目的與定位：執行買受人偏好平台驗證、以賣方界定的秘密 HMAC 鍵派生定位鍵，再委派持久化給 IBuyerPreferenceStore。
主要功能與流程：入口只接受已由伺服器解析的 SellerProfile、服務端 opaque buyer reference 與一次性 draft。先驗證有限欄位並從 key provider 借用至少 32-byte key；用 domain-separated HMAC-SHA256 導出 BuyerKey；按載具／捐贈／統編對平台查詢。僅明確 DoesNotExist 拒絕，Exists 標 Verified，Unknown、InvalidInput、非呼叫端取消的 timeout/network exception 均標 Pending。完成所有 HTTP 查詢後才呼叫 store，因而不會持有 SQL 連線等待平台。
使用邊界與維護：SellerId 必須來自已驗證伺服器範圍，opaque reference 僅定位且不能由 API 當成授權身分。HMAC key 不複製、不快取、不輸出；參照編碼與 payload 雜湊後即清除暫存 byte buffer。載具、統編與信箱只活在本次作業及受控 SQL 保存中，model ToString 固定遮罩；不記錄欄位或例外本文，平台傳輸例外以原始 Exception 傳給共用 ExceptionReporting 安全投影。呼叫端 cancellation 原樣傳播且不寫入；store 擁有短連線、交易與命令並於成功/失敗確定釋放。定向測試驗證判定、隔離、無 HTTP 期間 SQL session、輸出及 drain。
*/
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.Services;

/// <summary>以平台明確結果分類買受人偏好，並按賣方安全派生持久鍵。</summary>
/// <param name="store">每次短 SQL 操作的偏好持久化 owner。</param>
/// <param name="keyProvider">由秘密管理器提供 HMAC 金鑰的可信依賴。</param>
/// <param name="platform">核驗本次偏好中可查詢的載具或營業人統編。</param>
/// <param name="clock">提供持久快照的 UTC 時間。</param>
public sealed class BuyerPreferenceService(
    IBuyerPreferenceStore store,
    IBuyerPreferenceKeyProvider keyProvider,
    IPlatformQueryClient platform,
    TimeProvider clock)
{
    private static readonly byte[] DomainTag = Encoding.ASCII.GetBytes("SpeechMessage.Invoicing.BuyerPreference.v1\0");

    /// <summary>依已驗證賣方與伺服器 opaque reference 讀取偏好；此定位值不構成終端使用者授權。</summary>
    /// <param name="profile">由伺服器 resolver 取得的賣方快照。</param>
    /// <param name="buyerReference">由主機信任層導出的參照，不能來自 request body 或視為 caller identity。</param>
    /// <param name="cancellationToken">取消單次 SQL 讀取並釋放連線與讀取器。</param>
    /// <returns>同賣方的遮罩模型或沒有已保存偏好時的空值。</returns>
    public async Task<BuyerPreference?> FindAsync(SellerProfile profile, string buyerReference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Scope.SellerId == Guid.Empty || string.IsNullOrWhiteSpace(buyerReference) ||
            buyerReference.Length > 512)
        {
            throw new ArgumentException("Buyer preference lookup input is outside the supported bounds.");
        }

        var key = keyProvider.GetKey();
        if (key.Length < 32)
        {
            throw new InvalidOperationException("Buyer preference HMAC key must contain at least 32 bytes.");
        }

        var buyerKey = DeriveBuyerKey(key.Span, profile.Scope.SellerId, buyerReference);
        try
        {
            return await store.FindAsync(profile.Scope.SellerId, buyerKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not BuyerPreferenceRejectedException &&
            (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            ExceptionReporting.Report(failure, "Invoicing.FindBuyerPreference", cancellationToken);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buyerKey);
        }
    }

    /// <summary>
    /// 先完成平台查詢再持久化。平台明確不存在是唯一拒絕條件；其他平台不確定結果存為 Pending。
    /// 例外診斷只接收原始 Exception，動態個資不進 operation 或自訂訊息。
    /// </summary>
    /// <param name="profile">伺服器已驗證並解析的賣方設定，不得由 API body 建構。</param>
    /// <param name="buyerReference">伺服器導出的 opaque reference，僅作偏好定位，不能授權。</param>
    /// <param name="draft">本次欲保存的買受人偏好，完整個資不得輸出。</param>
    /// <param name="cancellationToken">呼叫端取消時傳播取消且不持久化。</param>
    /// <returns>保存成功的安全字串化偏好快照。</returns>
    public async Task<BuyerPreference> SaveAsync(SellerProfile profile, string buyerReference,
        BuyerPreferenceDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(draft);
        ValidateInput(profile, buyerReference, draft);

        var key = keyProvider.GetKey();
        if (key.Length < 32)
        {
            throw new InvalidOperationException("Buyer preference HMAC key must contain at least 32 bytes.");
        }

        var buyerKey = DeriveBuyerKey(key.Span, profile.Scope.SellerId, buyerReference);
        try
        {
            var state = await VerifyAsync(profile, draft, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var preference = new BuyerPreference(profile.Scope.SellerId, ImmutableArray.CreateRange(buyerKey), draft.Choice,
                draft.CarrierCode, draft.TaxId, draft.Email, state, clock.GetUtcNow());
            await store.SaveAsync(profile.Scope.SellerId, preference, cancellationToken).ConfigureAwait(false);
            return preference;
        }
        catch (Exception failure) when (failure is not BuyerPreferenceRejectedException &&
            (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            ExceptionReporting.Report(failure, "Invoicing.SaveBuyerPreference", cancellationToken);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buyerKey);
        }
    }

    /// <summary>送件前重驗待確認資料；呼叫端應傳入實際將送出的買方快照，不重用其他要求的結果。</summary>
    /// <param name="profile">由可信 Host 解析的賣方；不得以買方資料自行選擇。</param>
    /// <param name="draft">本次送件擁有的買方快照；本方法不載入、覆寫或保留偏好資料。</param>
    /// <param name="cancellationToken">原樣傳入平台查詢，呼叫端取消時不得解讀為明確拒絕。</param>
    /// <returns>僅表示本次欄位驗證結果；平台未知仍待確認，明確不存在拋出業務拒絕。</returns>
    public Task<BuyerPreferenceVerificationState> VerifyBeforeSendAsync(SellerProfile profile,
        BuyerPreferenceDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(draft);
        if (profile.Scope.SellerId == Guid.Empty)
            throw new ArgumentException("An authorized seller scope is required.", nameof(profile));
        ValidateDraft(draft);
        cancellationToken.ThrowIfCancellationRequested();
        return VerifyAsync(profile, draft, cancellationToken);
    }

    /// <summary>依可查詢欄位逐項驗證，不持有 SQL 資源；失敗不確定時回 Pending。</summary>
    private async Task<BuyerPreferenceVerificationState> VerifyAsync(SellerProfile profile,
        BuyerPreferenceDraft draft, CancellationToken cancellationToken)
    {
        var state = BuyerPreferenceVerificationState.Verified;
        try
        {
            if (draft.Choice == CarrierChoice.MobileBarcode && draft.CarrierCode is { Length: > 0 })
            {
                state = Combine(state, await platform.LookupMobileBarcodeAsync(profile, draft.CarrierCode,
                    cancellationToken).ConfigureAwait(false));
            }
            else if (draft.Choice == CarrierChoice.Donation && draft.CarrierCode is { Length: > 0 })
            {
                state = Combine(state, await platform.LookupDonationCodeAsync(profile, draft.CarrierCode,
                    cancellationToken).ConfigureAwait(false));
            }

            if (draft.TaxId is { Length: > 0 })
            {
                state = Combine(state, await platform.LookupTaxIdAsync(profile, draft.TaxId,
                    cancellationToken).ConfigureAwait(false));
            }
            return state;
        }
        catch (BuyerPreferenceRejectedException)
        {
            throw;
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            ExceptionReporting.Report(failure, "Invoicing.VerifyBuyerPreference", cancellationToken);
            return BuyerPreferenceVerificationState.Pending;
        }
    }

    /// <summary>明確不存在時 fail closed；null 或非 Exists 結果保持 Pending。</summary>
    private static BuyerPreferenceVerificationState Combine(BuyerPreferenceVerificationState current,
        PlatformQueryResult? result)
    {
        if (result?.Verification == PlatformVerification.DoesNotExist)
        {
            throw new BuyerPreferenceRejectedException();
        }

        return current == BuyerPreferenceVerificationState.Pending || result?.Verification != PlatformVerification.Exists
            ? BuyerPreferenceVerificationState.Pending
            : BuyerPreferenceVerificationState.Verified;
    }

    /// <summary>限制由 SQL schema 定義的資料大小並要求定位參照和賣方來源齊備。</summary>
    private static void ValidateInput(SellerProfile profile, string buyerReference, BuyerPreferenceDraft draft)
    {
        if (profile.Scope.SellerId == Guid.Empty || string.IsNullOrWhiteSpace(buyerReference) ||
            buyerReference.Length > 512)
        {
            throw new ArgumentException("Buyer preference identity is outside the supported bounds.");
        }

        ValidateDraft(draft);
    }

    /// <summary>限制送件及保存共用欄位；從不把內容附到例外。</summary>
    private static void ValidateDraft(BuyerPreferenceDraft draft)
    {
        if (!Enum.IsDefined(draft.Choice) ||
            draft.CarrierCode?.Length > 400 || draft.TaxId?.Length > 8 || draft.Email?.Length > 254)
        {
            throw new ArgumentException("Buyer preference input is outside the supported bounds.");
        }
    }

    /// <summary>
    /// 以 domain tag、賣方 GUID 與長度前綴參照建立無歧義 HMAC 訊息；暫存識別資料在雜湊後清除。
    /// </summary>
    private static byte[] DeriveBuyerKey(ReadOnlySpan<byte> key, Guid sellerId, string buyerReference)
    {
        var referenceBytes = new UTF8Encoding(false, true).GetBytes(buyerReference);
        var payload = new byte[DomainTag.Length + 16 + sizeof(int) + referenceBytes.Length];
        try
        {
            DomainTag.CopyTo(payload, 0);
            sellerId.TryWriteBytes(payload.AsSpan(DomainTag.Length, 16));
            var lengthOffset = DomainTag.Length + 16;
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(lengthOffset, sizeof(int)), referenceBytes.Length);
            referenceBytes.CopyTo(payload, lengthOffset + sizeof(int));
            return HMACSHA256.HashData(key, payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(referenceBytes);
            CryptographicOperations.ZeroMemory(payload);
        }
    }
}
