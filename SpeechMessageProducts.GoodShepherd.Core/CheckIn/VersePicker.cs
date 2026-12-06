/*
檔案整體說明
目的與定位：供 G2-1 簽到回覆挑選經文正式識別，依本會友已授權的最近十節歷史避開重複內容。
主要功能與流程：限制候選及歷史大小、拒絕不完整或重複的正式候選，去除最近十節後由伺服器的非負選擇值挑選。
使用邊界與維護：呼叫端從本次教會及會友範圍取得歷史，資料庫以正式經文 ID 區分同文內容。
本規則不讀個資、文字、D365 或亂數來源，候選集合只在操作內借用，無快取、背景程序或持有資源。
候選耗盡回空值，回覆仍可呈現簽到結果。雙目標測試排除歷史與正式識別重複拒絕。
*/
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>無跨操作狀態的經文選擇規則，唯一輸出是被選中的正式經文 ID。</summary>
public static class VersePicker
{
    /// <summary>排除已授權最近十節，依當次伺服器選擇值挑一節。無候選回空值。</summary>
    public static Guid? Pick(IReadOnlyList<Guid> candidates, IReadOnlyList<Guid> recent, int selection)
    {
        if (candidates is null || recent is null || candidates.Count > 2000 || recent.Count > 10 || selection < 0)
            throw new ArgumentException("經文選擇範圍無效。");
        var history = new HashSet<Guid>(recent);
        if (history.Contains(Guid.Empty))
            throw new InvalidOperationException("經文歷史缺少正式識別。");

        var seen = new HashSet<Guid>();
        var eligible = new List<Guid>(candidates.Count);
        foreach (var id in candidates)
        {
            if (id == Guid.Empty || !seen.Add(id))
                throw new InvalidOperationException("經文候選識別缺漏或重複。");
            if (!history.Contains(id))
                eligible.Add(id);
        }
        return eligible.Count == 0 ? null : eligible[selection % eligible.Count];
    }
}
