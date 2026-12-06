/*
檔案整體說明
目的與定位：G4-3 的固定 70％ 與 90％ 月結通知規則，供帳本的原子結算及通知待送消費。
主要功能與流程：以已提交使用量、方案總點數及已保留的門檻旗標列出本次新增門檻。
一次跳過兩個門檻可各保留一筆，之後同月下降與回升皆不補發；未確認結算的預扣不算使用量。
使用邊界與維護：本檔只執行純值計算，不持有發送者、背景工作或快取。埠依組織、產品、教會與月結週期
原子保存唯一門檻待送，實際通知由核定發送 owner 確認，跨程序測試需另證明唯一性與 drain。
*/
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Quota;

/// <summary>月額度唯一待送旗標，由持久結算保存在月帳本的權威範圍，不可用本機集合替代。</summary>
[Flags]
public enum QuotaThreshold
{
    /// <summary>沒有新的門檻。</summary>
    None = 0,
    /// <summary>已使用達 70％。</summary>
    Seventy = 1,
    /// <summary>已使用達 90％。</summary>
    Ninety = 2
}

/// <summary>計算月額度的新門檻，供權威結算在當次交易保存。</summary>
public static class QuotaThresholdNotifier
{
    /// <summary>以十進制整數精確比較，避免四捨五入、除零及乘法溢位造成錯誤告警。</summary>
    public static QuotaThreshold Pending(long settledUsage, long planUnits, QuotaThreshold recorded)
    {
        const QuotaThreshold all = QuotaThreshold.Seventy | QuotaThreshold.Ninety;
        if (settledUsage < 0 || planUnits <= 0 || (recorded & ~all) != 0)
            throw new ArgumentOutOfRangeException(nameof(settledUsage), "月額度通知基準無效。");
        var percentNumerator = (decimal)settledUsage * 100;
        var reached = percentNumerator >= (decimal)planUnits * 90 ? all
            : percentNumerator >= (decimal)planUnits * 70 ? QuotaThreshold.Seventy : QuotaThreshold.None;
        return reached & ~recorded;
    }
}
