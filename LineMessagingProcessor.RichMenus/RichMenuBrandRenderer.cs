/*
檔案整體說明
目的與定位：沿用 RichMenus 的 ImageSharp 管線，將伺服器已核定的教會名稱、PNG Logo 與主題色
合成到固定 LINE 大型宮格底圖。熱區、租戶授權、F7 發布與 LINE 上傳由產品服務負責。
主要功能與流程：先驗證輸入串流長度、PNG 宣告尺寸、品牌區幾何與名稱，再以區域私有無像素池
設定讀圖。只重畫配置中的品牌區，保留外部圖示及頁籤。適當調整名稱字級並自動選黑字或白字；若
正常 PNG 超過一 MiB，再以調色盤壓縮，仍超量便拋錯。成功回傳可從起點讀的 PNG 串流。
使用邊界與維護：底圖來自部署目錄，Logo 及名稱必須由同教會的 F7 與權威資料提供。本檔不從
圖片、路徑或使用者輸入推導授權。呼叫者持有兩個獨立的輸入串流，本類別只借用至等待完成；單次
最多兩張解碼圖（畫布及至多 2048 方形 Logo）。用完確定釋放，輸出在成功後交唯一呼叫者持有，
失敗由本方法釋放。不改全域 ImageSharp，不保存租戶圖／文字、工作、計時器或連線。取消在 I/O
及 CPU 階段邊界檢查，沒有分離的處理工作。真實像素測試驗證大小、同時合成及失敗所有權。
*/
using System.Globalization;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace LineMessagingProcessor.RichMenus;

/// <summary>部署底圖允許重畫的品牌區，以及該區內互不重疊的 Logo 與文字矩形。</summary>
/// <param name="Brand">完全覆蓋底圖舊品牌的矩形，不得覆蓋互動圖示或頁籤。</param>
/// <param name="Logo">方形 PNG 的等比例輸出區。</param>
/// <param name="Title">含名稱的單行文字區。</param>
/// <param name="Reset">選用的非品牌整區重繪範圍，覆蓋舊示範動作文字。</param>
/// <param name="ResetColor">選用的安全範圍底色。</param>
/// <param name="Tiles">只在 Reset 區內顯示的核准使用者動作。</param>
/// <param name="Fills">需覆蓋錯誤來源示範文字的精確畫布補色區。</param>
public sealed record RichMenuBrandLayout(Rectangle Brand, Rectangle Logo, Rectangle Title,
    Rectangle? Reset = null, Color? ResetColor = null, IReadOnlyList<RichMenuBrandTileLabel>? Tiles = null,
    IReadOnlyList<RichMenuImageFill>? Fills = null);

/// <summary>清除舊動作區後重繪的單次純值熱區標籤。</summary>
/// <param name="Bounds">不與其他標籤重疊、且位於重繪範圍內的畫布矩形。</param>
/// <param name="Text">來源清冊的固定動作名稱。</param>
/// <param name="Background">不透明的底色。</param>
/// <param name="Foreground">符合背景對比的文字色。</param>
public sealed record RichMenuBrandTileLabel(Rectangle Bounds, string Text, Color Background, Color Foreground);

/// <summary>覆蓋不受核准之來源樣本文字的完全不透明固定補色矩形。</summary>
/// <param name="Bounds">僅限部署模板固定座標。</param>
/// <param name="Color">與該模板既有底色一致的純值。</param>
public sealed record RichMenuImageFill(Rectangle Bounds, Color Color);

/// <summary>本次授權教會的品牌純值，不擁有像素、輸入串流或外部狀態。</summary>
/// <param name="ChurchName">授權後讀回的教會名稱，最多十二個文字元素。</param>
/// <param name="Background">教會的純色品牌底色；文字顏色根據明暗對比決定。</param>
/// <param name="Layout">經核定模板對應的品牌區位置。</param>
/// <param name="PreserveBrandArea">通道共用設計保留已核定頁首與品牌圖樣，不納入教會 Logo。</param>
public sealed record RichMenuBrandStyle(string ChurchName, Color Background, RichMenuBrandLayout Layout,
    bool PreserveBrandArea = false);

/// <summary>固定字型、無租戶持久狀態的 PNG 合成器，可跨工作借用同一不可變字型。</summary>
public sealed class RichMenuBrandRenderer
{
    private const int CanvasWidth = 2500;
    private const int CanvasHeight = 1686;
    private const int MaxPngBytes = 1024 * 1024;
    private const int MaxLogoSide = 2048;
    private readonly Font font;

    /// <summary>借用部署核定字型，字型內容不含教會、憑證或登入者狀態。</summary>
    public RichMenuBrandRenderer(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (font.Size is < 24 or > 128 || !float.IsFinite(font.Size))
            throw new ArgumentException("The rich menu font size is invalid.", nameof(font));
        this.font = font;
    }

    /// <summary>
    /// 完成有界 PNG 合成。兩個輸入需為不同的可定位串流且由呼叫者持有；成功輸出由呼叫者釋放。
    /// 失敗或取消時自行釋放暫存資源，輸入位置可能已移動。
    /// </summary>
    public async Task<Stream> RenderAsync(Stream template, Stream? logo, RichMenuBrandStyle style,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(style.Layout);
        if (ReferenceEquals(template, logo))
            throw new ArgumentException("Template and logo must use independent streams.");
        ValidateStream(template);
        if (!style.PreserveBrandArea)
        {
            if (logo is null) throw new ArgumentNullException(nameof(logo));
            ValidateStream(logo);
        }
        var layout = style.Layout;
        ValidateLayout(layout);
        if (string.IsNullOrWhiteSpace(style.ChurchName) || style.ChurchName.Length > 96 ||
            style.ChurchName.Any(char.IsControl) || new StringInfo(style.ChurchName).LengthInTextElements > 12)
            throw new ArgumentException("The rich menu church name is invalid.", nameof(style));

        var background = style.Background.ToPixel<Rgba32>();
        if (background.A != byte.MaxValue)
            throw new ArgumentException("The rich menu brand background must be opaque.", nameof(style));
        var text = style.PreserveBrandArea ? null : FitText(style.ChurchName, layout.Title);
        var foreground = SelectTextColor(background);

        var configuration = new Configuration(new PngConfigurationModule())
        {
            MaxDegreeOfParallelism = 1,
            MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { MaximumPoolSizeMegabytes = 0 })
        };
        var options = new DecoderOptions { Configuration = configuration, MaxFrames = 1, SkipMetadata = true };
        await ValidateDimensionsAsync(template, options, isLogo: false, cancellationToken).ConfigureAwait(false);
        if (!style.PreserveBrandArea && logo is not null)
            await ValidateDimensionsAsync(logo, options, isLogo: true, cancellationToken).ConfigureAwait(false);
        using var canvas = await Image.LoadAsync<Rgba32>(options, template, cancellationToken).ConfigureAwait(false);
        using var badge = style.PreserveBrandArea || logo is null ? null :
            await Image.LoadAsync<Rgba32>(options, logo, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (badge is not null && text is not null)
        {
            badge.Mutate(context => context.Resize(layout.Logo.Width, layout.Logo.Height));
            canvas.Mutate(context => context
                .Fill(style.Background, new RectangularPolygon(layout.Brand.X, layout.Brand.Y, layout.Brand.Width, layout.Brand.Height))
                .DrawImage(badge, layout.Logo.Location, 1f)
                .DrawText(text, style.ChurchName, foreground));
        }
        DrawApprovedTiles(canvas, layout, cancellationToken);
        DrawApprovedFills(canvas, layout, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var output = new MemoryStream();
        try
        {
            await canvas.SaveAsPngAsync(output, new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression },
                cancellationToken).ConfigureAwait(false);
            if (output.Length > MaxPngBytes)
            {
                output.SetLength(0);
                await canvas.SaveAsPngAsync(output, new PngEncoder
                {
                    CompressionLevel = PngCompressionLevel.BestCompression,
                    ColorType = PngColorType.Palette
                }, cancellationToken).ConfigureAwait(false);
            }
            if (output.Length > MaxPngBytes)
                throw new InvalidOperationException("The rich menu PNG exceeds one MiB after compression.");
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static void ValidateStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanRead || stream.Length - stream.Position is < 1 or > MaxPngBytes)
            throw new ArgumentException("A readable, bounded PNG stream is required.", nameof(stream));
    }

    private static async Task ValidateDimensionsAsync(Stream stream, DecoderOptions options, bool isLogo,
        CancellationToken cancellationToken)
    {
        var start = stream.Position;
        var size = await Image.IdentifyAsync(options, stream, cancellationToken).ConfigureAwait(false);
        if (isLogo ? size.Width != size.Height || size.Width is < 1 or > MaxLogoSide
            : size.Width != CanvasWidth || size.Height != CanvasHeight)
            throw new ArgumentException("The rich menu PNG dimensions are invalid.", nameof(stream));
        stream.Position = start;
    }

    private static void ValidateLayout(RichMenuBrandLayout layout)
    {
        var canvas = new Rectangle(0, 0, CanvasWidth, CanvasHeight);
        if (!Contains(canvas, layout.Brand) || !Contains(layout.Brand, layout.Logo) ||
            !Contains(layout.Brand, layout.Title) || layout.Logo.Width != layout.Logo.Height ||
            layout.Logo.IntersectsWith(layout.Title) ||
            !IsValidTileLayout(layout, canvas))
            throw new ArgumentException("The rich menu brand layout is invalid.", nameof(layout));
    }

    private static bool IsValidTileLayout(RichMenuBrandLayout layout, Rectangle canvas)
    {
        if (layout.Fills is { } fills && (fills.Count > 4 || fills.Any(fill => fill is null ||
                !Contains(canvas, fill.Bounds) || fill.Color.ToPixel<Rgba32>().A != byte.MaxValue)))
            return false;

        if (layout.Tiles is null) return layout.Reset is null && layout.ResetColor is null;
        if (layout.Reset is not { } reset || layout.ResetColor is not { } resetColor ||
            !Contains(canvas, reset) || layout.Tiles.Count is < 1 or > 8 || resetColor.ToPixel<Rgba32>().A != byte.MaxValue ||
            layout.Tiles.Any(tile => tile is null || tile.Bounds.Width < 40 || tile.Bounds.Height < 40 ||
                !Contains(reset, tile.Bounds) || tile.Background.ToPixel<Rgba32>().A != byte.MaxValue ||
                tile.Foreground.ToPixel<Rgba32>().A != byte.MaxValue))
            return false;

        for (var left = 0; left < layout.Tiles.Count; left++)
            for (var right = left + 1; right < layout.Tiles.Count; right++)
                if (layout.Tiles[left].Bounds.IntersectsWith(layout.Tiles[right].Bounds))
                    return false;
        return true;
    }

    private void DrawApprovedTiles(Image<Rgba32> canvas, RichMenuBrandLayout layout,
        CancellationToken cancellationToken)
    {
        if (layout.Tiles is null || layout.Reset is not { } reset || layout.ResetColor is not { } resetColor)
            return;
        canvas.Mutate(context => context.Fill(resetColor,
            new RectangularPolygon(reset.X, reset.Y, reset.Width, reset.Height)));
        foreach (var tile in layout.Tiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bounds = tile.Bounds;
            var options = FitText(tile.Text, bounds);
            var measured = TextMeasurer.MeasureBounds(tile.Text, options);
            options.HorizontalAlignment = HorizontalAlignment.Center;
            options.Origin = new PointF(bounds.X + bounds.Width / 2f - measured.Width / 2f,
                bounds.Y + (bounds.Height - measured.Height) / 2f);
            canvas.Mutate(context => context
                .Fill(Color.LightGray, new RectangularPolygon(bounds.X, bounds.Y, bounds.Width, bounds.Height))
                .Fill(tile.Background, new RectangularPolygon(bounds.X + 2, bounds.Y + 2,
                    bounds.Width - 4, bounds.Height - 4))
                .DrawText(options, tile.Text, tile.Foreground));
        }
    }

    private static void DrawApprovedFills(Image<Rgba32> canvas, RichMenuBrandLayout layout,
        CancellationToken cancellationToken)
    {
        if (layout.Fills is null) return;
        foreach (var fill in layout.Fills)
        {
            cancellationToken.ThrowIfCancellationRequested();
            canvas.Mutate(context => context.Fill(fill.Color,
                new RectangularPolygon(fill.Bounds.X, fill.Bounds.Y, fill.Bounds.Width, fill.Bounds.Height)));
        }
    }

    private static bool Contains(Rectangle outer, Rectangle inner) =>
        inner.Width > 0 && inner.Height > 0 && inner.X >= outer.X && inner.Y >= outer.Y &&
        (long)inner.X + inner.Width <= outer.Right && (long)inner.Y + inner.Height <= outer.Bottom;

    private RichTextOptions FitText(string value, Rectangle bounds)
    {
        for (var size = (int)font.Size; size >= 24; size -= 2)
        {
            var options = new RichTextOptions(new Font(font, size));
            var measured = TextMeasurer.MeasureBounds(value, options);
            if (measured.Width <= bounds.Width && measured.Height <= bounds.Height)
            {
                options.Origin = new PointF(bounds.X - measured.X, bounds.Y +
                    (bounds.Height - measured.Height) / 2 - measured.Y);
                return options;
            }
        }
        throw new ArgumentException("The church name cannot fit the approved rich menu brand region.", nameof(value));
    }

    private static Color SelectTextColor(Rgba32 background)
    {
        static double Linear(byte component)
        {
            var value = component / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * Linear(background.R) + 0.7152 * Linear(background.G) + 0.0722 * Linear(background.B);
        // 黑白兩色取較高對比，最差仍超過 4.5:1；先要求背景不透明，避免合成後對比下滑。
        return (luminance + 0.05) / 0.05 >= 1.05 / (luminance + 0.05) ? Color.Black : Color.White;
    }
}
