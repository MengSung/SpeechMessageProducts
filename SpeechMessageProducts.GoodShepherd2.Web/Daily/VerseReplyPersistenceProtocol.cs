/*
檔案整體說明
目的與定位：G2-1 經文回覆歷史與原事件收據的資料層純值協議，供未來已核定的持久 adapter 使用。
主要功能與流程：以教會與正式 Contact 為歷史範圍，保留最近十個經文 ID；每個 webhook OperationId 另保存
原 Channel、Contact、教會、經文與 UTC 時間。規劃時先核對事件自己的原收據，再從目前歷史排除候選並產生
下一版歷史及收據；持久 adapter 必須將兩者放進同一原子交易。未知提交只能用原事件鍵讀回精確收據對帳。
使用邊界與維護：本檔不指定或推斷 D365 欄位、Alternate Key、Owner、Audit 或保留期限，也不連線或寫入資料。
DTO 對輸入集合做有界防禦複製，不持有 SDK、使用者內容、連線或背景工作。schema 能力結果在權威發布讀回前
保持未就緒；同步 SDK 租約及資料保留政策由未來 adapter／部署 owner 明確提供並驗證。
*/
using System.Buffers.Binary;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>Contact 最近十個正式經文識別的不可變快照，與每事件重播收據分開保存。</summary>
internal sealed class VerseHistorySnapshot
{
    /// <summary>建立有界、去重且不含空識別的歷史值；輸入集合不會被保留。</summary>
    internal VerseHistorySnapshot(AttendanceScope scope, Guid contactId, IReadOnlyList<Guid> recentVerseIds,
        Guid? rowId, string? rowVersion)
    {
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty || contactId == Guid.Empty ||
            recentVerseIds is null || recentVerseIds.Count > 10 || recentVerseIds.Any(id => id == Guid.Empty) ||
            recentVerseIds.Distinct().Count() != recentVerseIds.Count ||
            rowVersion is { Length: > 128 } || rowVersion is { Length: 0 } ||
            (rowId is null) != (rowVersion is null) || rowId == Guid.Empty)
            throw new ArgumentException("經文歷史快照無效。", nameof(recentVerseIds));

        Scope = scope;
        ContactId = contactId;
        RecentVerseIds = Array.AsReadOnly(recentVerseIds.ToArray());
        RowId = rowId;
        RowVersion = rowVersion;
    }

    /// <summary>歷史列已驗證的組織及教會範圍。</summary>
    internal AttendanceScope Scope { get; }
    /// <summary>歷史所屬的資料庫 Contact 身分。</summary>
    internal Guid ContactId { get; }
    /// <summary>最多十筆且順序由最舊至最新的正式經文 ID。</summary>
    internal IReadOnlyList<Guid> RecentVerseIds { get; }
    /// <summary>既有歷史列的正式主鍵；首次建立時為 null。</summary>
    internal Guid? RowId { get; }
    /// <summary>既有列的 RowVersion，無列時為 null。</summary>
    internal string? RowVersion { get; }
}

/// <summary>不可變原 webhook 經文收據，足以按教會、原 Channel、Contact 與 OperationId 驗證重播。</summary>
/// <param name="Scope">已驗證的組織與教會。</param>
/// <param name="ChannelId">原事件的 Channel 識別，不由衍生 OperationId 反推。</param>
/// <param name="ContactId">原事件已驗證的正式 Contact。</param>
/// <param name="OperationId">伺服器從原事件推導的穩定鍵。</param>
/// <param name="Status">原事件完成時的固定選擇狀態。</param>
/// <param name="VerseId">被選中的正式經文資料列識別，無可用經文終態時為 null。</param>
/// <param name="SelectedAtUtc">選擇完成時的 UTC 瞬間。</param>
internal sealed record VerseReplyReceipt(AttendanceScope Scope, string ChannelId, Guid ContactId,
    Guid OperationId, VerseReplySelectionStatus Status, Guid? VerseId, DateTimeOffset SelectedAtUtc);

/// <summary>原事件收據的終態，確保無候選結果也可在重送時保持一致。</summary>
internal enum VerseReplySelectionStatus
{
    /// <summary>原事件已選定一筆正式經文。</summary>
    Selected = 100000000,
    /// <summary>原事件完成選擇時沒有可用候選，後續重送仍不得另挑經文。</summary>
    NoVerseAvailable = 100000001
}

/// <summary>純值規劃結果；有新選擇時資料 adapter 必須原子提交歷史與收據。</summary>
/// <param name="IsReplay">既有原收據經範圍逐欄核對後為 true。</param>
/// <param name="ReceiptToCommit">新事件的待建立收據，或原事件重播收據。</param>
/// <param name="NextHistory">新事件選擇後的最多十節歷史；重播及無候選時為 null。</param>
/// <param name="ExpectedHistoryRowVersion">更新既有歷史時的 CAS 版本，首次建立時為 null。</param>
/// <param name="MustCommitAtomically">是否要求新歷史與原事件收據同交易提交。</param>
internal sealed record VerseReplyPersistencePlan(bool IsReplay, VerseReplyReceipt? ReceiptToCommit,
    VerseHistorySnapshot? NextHistory, string? ExpectedHistoryRowVersion, bool MustCommitAtomically);

/// <summary>已發布 D365 經文歷史／收據結構的唯讀 capability 結果，不包含 SDK metadata 物件。</summary>
/// <param name="IsReady">只有權威發布讀回核對全部欄型、鍵、並行與保留政策後才可為 true。</param>
/// <param name="Blockers">固定且不含資料值的阻斷原因。</param>
internal sealed record VerseReplySchemaReadiness(bool IsReady, IReadOnlyList<string> Blockers)
{
    /// <summary>當前 CR-B-011 尚待欄位、鍵及保留期限核定時的保守未就緒狀態。</summary>
    internal static VerseReplySchemaReadiness AwaitingAuthority { get; } = new(false,
        Array.AsReadOnly(new[] { "CR-B-011 欄型、Active key、RowVersion 與收據保留期限尚待權威核定" }));
}

/// <summary>G2-1 經文來源的純協議規劃及未知提交讀回比較。</summary>
internal static class VerseReplyPersistenceProtocol
{
    private const int MaximumCandidates = 2000;

    /// <summary>建立與當前 Contact 解綁的原事件鍵，使重送可先找到並拒絕範圍變更的既有收據。</summary>
    internal static Guid CreateOperationId(Guid organizationId, string channelId, string webhookEventId)
    {
        if (organizationId == Guid.Empty || string.IsNullOrWhiteSpace(channelId) || channelId.Length > 128 ||
            string.IsNullOrWhiteSpace(webhookEventId) || webhookEventId.Length > 128)
            throw new ArgumentException("經文原事件鍵輸入無效。");
        return DeterministicGuid.Create("Gs2.CheckIn.VerseReply.v2", organizationId, channelId, webhookEventId);
    }

    /// <summary>先核對原事件收據；無收據時排除 Contact 最近十節並規劃原子歷史／收據變更。</summary>
    internal static VerseReplyPersistencePlan Plan(AttendanceScope scope, string channelId, Guid contactId,
        Guid operationId, DateTimeOffset selectedAtUtc, IReadOnlyList<Guid> candidates,
        VerseHistorySnapshot? history, VerseReplyReceipt? existingReceipt)
    {
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty || contactId == Guid.Empty ||
            string.IsNullOrWhiteSpace(channelId) || channelId.Length > 128 || operationId == Guid.Empty ||
            selectedAtUtc.Offset != TimeSpan.Zero || selectedAtUtc == default ||
            candidates is null || candidates.Count > MaximumCandidates)
            throw new ArgumentException("經文回覆協議輸入無效。");

        if (existingReceipt is not null)
        {
            if (existingReceipt.Scope != scope || existingReceipt.ChannelId != channelId ||
                existingReceipt.ContactId != contactId || existingReceipt.OperationId != operationId ||
                !HasValidReceiptSelection(existingReceipt) ||
                existingReceipt.SelectedAtUtc.Offset != TimeSpan.Zero ||
                existingReceipt.SelectedAtUtc == default)
                throw new InvalidOperationException("原經文收據與本次已驗範圍不一致。");
            return new VerseReplyPersistencePlan(true, existingReceipt, null, null, false);
        }

        if (history is not null && (history.Scope != scope || history.ContactId != contactId ||
            string.IsNullOrWhiteSpace(history.RowVersion)))
            throw new InvalidOperationException("經文歷史與本次已驗範圍不一致。");

        var recent = history?.RecentVerseIds ?? Array.Empty<Guid>();
        var selection = BinaryPrimitives.ReadUInt32LittleEndian(operationId.ToByteArray().AsSpan(0, sizeof(uint)));
        var selectedId = VersePicker.Pick(candidates, recent, (int)(selection % int.MaxValue));
        if (selectedId is null)
            return new VerseReplyPersistencePlan(false,
                new VerseReplyReceipt(scope, channelId, contactId, operationId,
                    VerseReplySelectionStatus.NoVerseAvailable, null, selectedAtUtc),
                null, null, true);

        var nextHistory = recent.Append(selectedId.Value).TakeLast(10).ToArray();
        var receipt = new VerseReplyReceipt(scope, channelId, contactId, operationId,
            VerseReplySelectionStatus.Selected, selectedId.Value, selectedAtUtc);
        return new VerseReplyPersistencePlan(false,
            receipt,
            new VerseHistorySnapshot(scope, contactId, nextHistory, history?.RowId, history?.RowVersion),
            history?.RowVersion,
            true);
    }

    /// <summary>未知交易後僅接受原收據逐欄相同的讀回；缺列或衝突均維持未解，不授權重送。</summary>
    internal static VerseReplyUnknownCommitResolution ResolveUnknownCommit(VerseReplyReceipt intended,
        VerseReplyReceipt? readback)
    {
        ArgumentNullException.ThrowIfNull(intended);
        return readback is not null && intended == readback
            ? VerseReplyUnknownCommitResolution.Confirmed
            : VerseReplyUnknownCommitResolution.Unresolved;
    }

    /// <summary>檢查終態與經文 Lookup 的空值關係，拒絕不完整或互相矛盾的持久收據。</summary>
    private static bool HasValidReceiptSelection(VerseReplyReceipt receipt) => receipt.Status switch
    {
        VerseReplySelectionStatus.Selected => receipt.VerseId is { } verseId && verseId != Guid.Empty,
        VerseReplySelectionStatus.NoVerseAvailable => receipt.VerseId is null,
        _ => false
    };
}

/// <summary>原子提交結果未知後依原收據唯讀對帳的有限結果。</summary>
internal enum VerseReplyUnknownCommitResolution
{
    /// <summary>原事件收據逐欄讀回相同，原意圖已確認。</summary>
    Confirmed,
    /// <summary>讀回缺列或與原意圖不同，維持待對帳且不得重新提交。</summary>
    Unresolved
}
