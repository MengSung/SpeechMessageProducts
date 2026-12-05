/*
檔案整體說明

目的與定位：定義 G1-4 的無狀態宮格換版協調器與動作邊界。此 Core 流程只保證操作順序，
由 Web／工作服務提供 LINE 建置、會員連結、權威讀回及舊版清理實作；本檔不連線 LINE、
不寫 D365，也不取代 F4 的 Channel 排程、限流與跨程序冪等保護。

主要功能與流程：先驗證單一 Channel、教會及舊版正式識別，再依序建立新版、切換該教會會員、
確認權威讀回均指向新版，最後才刪除舊版。新舊版本在確認前都保留，切換中途失敗時已切換
者仍有新版、尚未切換者仍有舊版。任何動作例外或呼叫端取消會停止後續步驟並原樣傳遞。

信任邊界與生命週期：Channel／教會 GUID 必須由呼叫端的伺服器端授權流程取得，不能使用
用戶端路由值授權。協調器與動作介面不保存使用者清單、憑證或共享狀態；每次呼叫只持有
動作參考至 await 完成，不建立背景工作、計時器、註冊或連線。動作實作擁有其外部資源並須
設定逾時、遵守傳入取消權杖及確定釋放。多程序併發排程須由 F4／持久 store 保護；本檔不以
程序內鎖冒充資料庫冪等性。若舊版刪除結果不明，原例外會上傳呼叫端診斷，不會盲目重試。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>單次換版流程呼叫 LINE／持久 store 的動作邊界；實作擁有其連線及其他資源。</summary>
public interface IMenuSwapActions
{
    /// <summary>為指定 Channel／教會建立並完成新版宮格，成功後回傳 LINE 正式 richMenuId。</summary>
    /// <param name="channelId">已由伺服器授權的 Channel GUID。</param>
    /// <param name="churchId">已由伺服器授權的教會 GUID。</param>
    /// <param name="cancellationToken">呼叫端提供且由下游操作遵守的取消權杖。</param>
    /// <returns>建立完成且圖片可用的新版本正式識別。</returns>
    /// <remarks>若建立或上傳在回傳識別前失敗，實作須清理本次已建立的部分資源或持久排入自有資源清理工作。</remarks>
    /// <exception cref="OperationCanceledException">呼叫端取消建立。</exception>
    Task<string> CreateReplacementAsync(Guid channelId, Guid churchId, CancellationToken cancellationToken);

    /// <summary>刪除尚未開始連結會員的新版，或持久排入本教會自有候選的清理工作。</summary>
    /// <param name="channelId">已授權的 Channel GUID。</param>
    /// <param name="churchId">已授權的教會 GUID。</param>
    /// <param name="replacementId">本次換版新建且尚未開始指派給會員的版本識別。</param>
    /// <param name="cancellationToken">協調器於原操作取消後傳入不可取消權杖；實作必須使用自身有界逾時。</param>
    /// <remarks>只有在任何會員連結動作尚未開始時才能呼叫；外部失敗須保留原識別並交由持久清理／告警流程。</remarks>
    Task DeleteUnlinkedReplacementAsync(Guid channelId, Guid churchId, string replacementId,
        CancellationToken cancellationToken);

    /// <summary>將教會所有受管理會員逐一切換至新版；部分成功時不得刪除仍可能使用的舊版。</summary>
    /// <param name="channelId">已授權的 Channel GUID。</param>
    /// <param name="churchId">已授權的教會 GUID。</param>
    /// <param name="replacementId">已建立的新版本正式識別。</param>
    /// <param name="cancellationToken">呼叫端取消權杖。</param>
    /// <exception cref="OperationCanceledException">呼叫端取消會員切換。</exception>
    Task SwitchMembersAsync(Guid channelId, Guid churchId, string replacementId,
        CancellationToken cancellationToken);

    /// <summary>從權威來源確認教會會員均已改掛新版後才允許回傳成功。</summary>
    /// <param name="channelId">已授權的 Channel GUID。</param>
    /// <param name="churchId">已授權的教會 GUID。</param>
    /// <param name="replacementId">必須與會員讀回值完全相符的新版本識別。</param>
    /// <param name="cancellationToken">呼叫端取消權杖。</param>
    /// <exception cref="InvalidOperationException">任一會員仍指向舊版或讀回資料有衝突。</exception>
    /// <exception cref="OperationCanceledException">呼叫端取消確認。</exception>
    Task ConfirmMembersUseReplacementAsync(Guid channelId, Guid churchId, string replacementId,
        CancellationToken cancellationToken);

    /// <summary>在會員切換已確認後刪除本教會的舊版宮格。</summary>
    /// <param name="channelId">已授權的 Channel GUID。</param>
    /// <param name="churchId">已授權的教會 GUID。</param>
    /// <param name="previousMenuId">須確認仍屬於本教會後才可刪除的舊版正式識別。</param>
    /// <param name="cancellationToken">呼叫端取消權杖。</param>
    /// <exception cref="InvalidOperationException">舊版讀回所有權不符或刪除失敗。</exception>
    /// <exception cref="OperationCanceledException">呼叫端取消清理。</exception>
    Task DeletePreviousAsync(Guid channelId, Guid churchId, string previousMenuId,
        CancellationToken cancellationToken);
}

/// <summary>依建立、切換、確認、清理的次序執行單一教會宮格換版。</summary>
/// <remarks>
/// 本類別不持有跨請求狀態或資源。呼叫端必須先授權並從可信設定取得作用範圍，
/// 再使用 F4 對同 Channel 的建刪請求分批及限流。新版建置或會員切換／確認失敗時不執行舊版刪除，
/// 因此中途失敗仍由舊版或新版服務該會員。各動作必須 await 完整傳輸，不得留下未觀察背景工作。
/// </remarks>
public sealed class MenuSwapOrchestrator
{
    private readonly IMenuSwapActions _actions;

    /// <summary>建立一次性換版流程所需的動作提供者；此處借用提供者且不處置它。</summary>
    /// <param name="actions">由 Host／工作服務擁有並注入的 LINE／持久 store 動作實作。</param>
    /// <exception cref="ArgumentNullException">動作提供者為 null。</exception>
    public MenuSwapOrchestrator(IMenuSwapActions actions)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
    }

    /// <summary>建立新版、切換會員、確認切換，再刪除舊版；所有步驟共用同一授權範圍與取消權杖。</summary>
    /// <param name="channelId">伺服器授權後的 LINE Channel GUID。</param>
    /// <param name="churchId">伺服器授權後的教會 GUID。</param>
    /// <param name="previousMenuId">該教會目前的 LINE richMenuId。</param>
    /// <param name="cancellationToken">整個換版操作的呼叫端取消權杖。</param>
    /// <returns>已建立並確認生效的新版本正式識別。</returns>
    /// <exception cref="ArgumentException">Channel、教會或舊版識別缺失。</exception>
    /// <exception cref="InvalidOperationException">新版識別缺失或與舊版相同。</exception>
    /// <exception cref="OperationCanceledException">任一步驟收到呼叫端取消。</exception>
    public async Task<string> SwapAsync(Guid channelId, Guid churchId, string previousMenuId,
        CancellationToken cancellationToken)
    {
        if (channelId == Guid.Empty)
            throw new ArgumentException("A server-validated Channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty)
            throw new ArgumentException("A server-validated church identity is required.", nameof(churchId));
        if (string.IsNullOrWhiteSpace(previousMenuId))
            throw new ArgumentException("A previous rich menu identity is required.", nameof(previousMenuId));

        cancellationToken.ThrowIfCancellationRequested();
        var replacementId = await _actions.CreateReplacementAsync(channelId, churchId, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(replacementId) ||
            string.Equals(previousMenuId, replacementId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The replacement rich menu identity is invalid or unchanged.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _actions.DeleteUnlinkedReplacementAsync(channelId, churchId, replacementId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException("The cancelled menu swap could not clean or queue its unlinked replacement.",
                    new OperationCanceledException(cancellationToken), cleanupException);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        await _actions.SwitchMembersAsync(channelId, churchId, replacementId, cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        await _actions.ConfirmMembersUseReplacementAsync(channelId, churchId, replacementId, cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        await _actions.DeletePreviousAsync(channelId, churchId, previousMenuId, cancellationToken)
            .ConfigureAwait(false);

        return replacementId;
    }
}
