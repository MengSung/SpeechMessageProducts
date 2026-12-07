/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 D1 出帳使用的單張 Flex。帳務中心的公開署名由伺服器部署提供，預設為「好牧人帳務中心」。
 *
 * 主要功能與流程：每次只接受已核對的用量月份，建立獨立卡片，以固定繁體中文及不變文化格式表示帳期。
 * 署名限有限的名稱字元，不接受網址、付款資料或組合 HTML，並保留 F5 自己的權威租戶品牌規則。
 *
 * 使用邊界與維護：Builder 只保留一份不含帳單或個資的部署公開文字。卡片不帶姓名、收件資料、帳單識別、
 * 付款狀態、金額、網址或操作按鈕；由本次呼叫的 F5 擁有，發送後不留快取。沒有網路、背景程序或 Session。
 */
using System.Globalization;
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.Billing;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>僅為受權的 D1 工作組裝純卡片，不能從外部請求選收件人、顯示名稱或品牌。</summary>
internal sealed class BillingFlexBuilder
{
    private const string DefaultSignature = "好牧人帳務中心";
    private readonly string signature;

    /// <summary>只讀部署設定一次，拒絕超長或可能呈現成聯絡地址的署名，未設定時採公開預設。</summary>
    internal BillingFlexBuilder(IConfiguration configuration)
    {
        var value = configuration["GoodShepherd2:Billing:SenderName"];
        if (string.IsNullOrEmpty(value))
        {
            signature = DefaultSignature;
            return;
        }

        if (value.Length > 64 || value.Any(char.IsControl))
            throw new ArgumentException("The configured billing signature is invalid.", nameof(configuration));

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            signature = DefaultSignature;
            return;
        }

        if (trimmed.Length > 32 || !char.IsLetter(trimmed[0]) ||
            trimmed.Any(static character => !(char.IsLetter(character) || character is ' ' or '-' or '・' or '·')))
            throw new ArgumentException("The configured billing signature is invalid.", nameof(configuration));

        signature = trimmed;
    }

    /// <summary>用權威月份建立全新的純文字卡片；月分不合法時拒絕，不猜測主機時區或當前用量。</summary>
    internal FlexMessage Build(BillingMonth period)
    {
        if (period.Year is < 2000 or > 9998 || period.Month is < 1 or > 12)
            throw new ArgumentException("The billing month is invalid.", nameof(period));

        var body = new BoxComponent(BoxLayout.Vertical);
        body.Contents.Add(new TextComponent("月結帳單已出帳") { Wrap = true });
        body.Contents.Add(new TextComponent(string.Create(CultureInfo.InvariantCulture,
            $"帳務期間：{period.Year:D4} 年 {period.Month:D2} 月")) { Wrap = true });
        body.Contents.Add(new TextComponent("請在帳務中心查看帳單。") { Wrap = true });
        body.Contents.Add(new TextComponent(signature) { Wrap = true });
        return new FlexMessage("月結帳單通知") { Contents = new BubbleContainer { Body = body } };
    }
}
