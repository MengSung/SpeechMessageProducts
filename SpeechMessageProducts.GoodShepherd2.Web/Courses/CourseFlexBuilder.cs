/*
 * 檔案整體說明
 * 目的與定位：把已驗同教會且仍開放的 G2-5 課程轉成單張 LINE Flex 候選。
 * 主要流程：驗證教會與權威 UTC 期間，使用 Host 的固定教會 LIFF app，產生與宮格相同的 /courses 入口。
 * 使用邊界與維護：卡片只承載課程公開名稱及費用，不帶會友識別、個資、訂單或授權憑據。
 * 每次回傳新圖形，並不發送或保存；F5 發送端另須驗教會、Channel、白名單及推播配額。
 * 課程已關閉、逾期或範圍不符時拒絕產生；實機送出與手機驗證依工作包報告執行。
 */
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>產生純 Flex 資料，與既有宮格導向同一受保護課程頁。</summary>
internal static class CourseFlexBuilder
{
    /// <summary>只接受來源確認的課程、同教會與固定 LIFF ID，沒有動態 redirect。</summary>
    internal static FlexMessage Build(CourseDefinition course, Guid churchId, string liffId, DateTimeOffset now)
    {
        if (churchId == Guid.Empty || course.ChurchId != churchId || !CourseCatalog.IsEnrollmentOpen(course, now) ||
            liffId is not { Length: > 0 and <= 128 } || !liffId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("The course cannot be published to the current LIFF app.");

        var body = new BoxComponent(BoxLayout.Vertical);
        body.Contents.Add(new TextComponent(course.Name) { Wrap = true });
        body.Contents.Add(new TextComponent(course.FeeTwd == 0 ? "免費" : $"NT$ {course.FeeTwd}"));
        var footer = new BoxComponent(BoxLayout.Vertical);
        footer.Contents.Add(new ButtonComponent(new UriTemplateAction("我要報名", $"https://liff.line.me/{liffId}/courses")));
        return new FlexMessage("裝備課程")
        {
            Contents = new BubbleContainer { Body = body, Footer = footer }
        };
    }
}
