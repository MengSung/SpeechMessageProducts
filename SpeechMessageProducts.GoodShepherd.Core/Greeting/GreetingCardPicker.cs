/*
檔案整體說明
目的與定位：G2-4 的祝福卡純識別選擇，讓相同已驗清冊及上年度實際採用內容得到可重現的候選。
主要功能與流程：核對固定有界卡片代碼清冊與最近一年度已送代碼，排除相同內容後按 Ordinal 選最小代碼。
有重複、格式錯誤或來源超限時整批拒絕；沒有可用的不同內容則回空，由上游記錄固定結果。
使用邊界與維護：代碼須一對一表示已核定內容，不能以同內容多別名規避兩年不同的要求。
卡片素材、教會品牌及經文由外部已驗來源取得；此處不讀網路、不保存個資、集合、快取或背景工作。
合成案例確認清冊順序、重複識別與連兩年排除。
*/
#nullable enable
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.Greeting;

/// <summary>只選擇可用的正式卡片版型代碼，回傳不包含個資或卡片正文。</summary>
public static class GreetingCardPicker
{
    private const int MaximumCards = 64;

    /// <summary>以完整清冊選出不同於上一年度已送內容的穩定代碼。不存在合法替代時回空。</summary>
    /// <param name="cardCodes">同教會與事件的已驗唯讀清冊，代碼與內容須一對一，最大 64 筆。</param>
    /// <param name="previousAcceptedCard">同一教會、同人、同類型上一年度已確認發送的代碼。成功查無才可傳空。</param>
    public static string? Pick(IReadOnlyList<string> cardCodes, string? previousAcceptedCard)
    {
#if NETFRAMEWORK
        if (cardCodes is null) throw new ArgumentNullException(nameof(cardCodes));
#else
        ArgumentNullException.ThrowIfNull(cardCodes);
#endif
        var count = cardCodes.Count;
        if (count is < 0 or > MaximumCards || previousAcceptedCard is not null && !IsCardCode(previousAcceptedCard))
            throw new InvalidOperationException("祝福卡權威清冊無法確認。");

        var keys = new HashSet<string>(StringComparer.Ordinal);
        string? selected = null;
        for (var index = 0; index < count; index++)
        {
            var code = cardCodes[index];
            if (!IsCardCode(code) || !keys.Add(code))
                throw new InvalidOperationException("祝福卡清冊含無效或重複的正式代碼。");
            if (code != previousAcceptedCard && (selected is null || string.CompareOrdinal(code, selected) < 0))
                selected = code;
        }
        return selected;
    }

    /// <summary>符合 new_greetinglog 的有界固定代碼，可直接與正式卡片識別作 Ordinal 比對。</summary>
    internal static bool IsCardCode(string? value)
    {
        if (value is not { Length: > 0 and <= 50 }) return false;
        foreach (var c in value)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-' or '_' or '.'))
                return false;
        return true;
    }
}
