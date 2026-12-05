/*
檔案整體說明
目的與定位：F4 速率設定在 Host 啟動時的單一解析入口，為已驗證的固定部署產品建立不可變的建立／刪除上限。
主要功能與流程：從 SchedulingRateLimits 的產品鍵讀取兩種核定操作，未提供的操作各用 100；顯式設定只允許
1 至 100 的整數。拒絕未知操作、非純值與非法數字，讓 Host 在取得 SQL 及啟動 worker 之前失敗。
使用邊界與維護：解析只借用主機組態，不保存組態、租戶值或憑證；回傳物件只含兩個整數並由該 Host 的 DI 擁有。
計數與 UTC 延期由 SQL adapter 擁有，本檔沒有連線、快取、計時器、背景工作或可處置資源。組態變更須重啟；
由 F4 的 LocalDB 測試驗證預設、低額度、啟動拒絕、跨產品／Channel 分區及停止後資源排空。
*/
using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace SpeechMessage.Scheduling;

/// <summary>固定部署產品的兩個限額，隨 Host 生命週期借用；沒有請求或作業可覆寫。</summary>
internal sealed class ChannelRateLimits
{
    /// <summary>兩種操作的供應商硬上限及缺省值，不可由組態提高。</summary>
    internal const int Maximum = 100;

    private const string SectionName = "SchedulingRateLimits";
    private readonly int create;
    private readonly int delete;

    private ChannelRateLimits(int create, int delete)
    {
        this.create = create;
        this.delete = delete;
    }

    /// <summary>針對目前部署產品解析已定義的操作，別的產品設定不會遷入此 Host 的限額。</summary>
    internal static ChannelRateLimits Read(IConfiguration? configuration, string product)
    {
        var root = configuration?.GetSection(SectionName);
        if (root?.Value is not null)
            throw InvalidConfiguration();

        var section = root?.GetSection(product);
        if (section?.Value is not null)
            throw InvalidConfiguration();

        var create = Maximum;
        var delete = Maximum;
        if (section is not null)
        {
            foreach (var child in section.GetChildren())
            {
                if (child.GetChildren().Any() ||
                    !int.TryParse(child.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ||
                    limit is < 1 or > Maximum)
                    throw InvalidConfiguration();

                if (child.Key.Equals("richmenu-create", StringComparison.OrdinalIgnoreCase))
                    create = limit;
                else if (child.Key.Equals("richmenu-delete", StringComparison.OrdinalIgnoreCase))
                    delete = limit;
                else
                    throw InvalidConfiguration();
            }
        }
        return new ChannelRateLimits(create, delete);
    }

    /// <summary>只接受原 F4 契約的兩種操作，使用啟動設定的純值並避免逐次讀取組態。</summary>
    internal int GetLimit(string operation) => operation switch
    {
        "richmenu-create" => create,
        "richmenu-delete" => delete,
        _ => throw new ArgumentException("An approved rich menu operation is required.", nameof(operation))
    };

    private static InvalidOperationException InvalidConfiguration() =>
        new("SchedulingRateLimits requires an integer from 1 to 100 for each configured rich menu operation.");
}
