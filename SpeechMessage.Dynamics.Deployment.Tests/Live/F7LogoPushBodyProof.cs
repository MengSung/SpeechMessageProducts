/*
檔案整體說明
目的與定位：F7 實機回合使用真F5後，驗證凍結HTTP內容確實包含本輪已讀回的權威公開圖示，不另建推播入口。
主要功能與流程：借入單次出站請求，僅接受小於固定容量的JSON單則訊息；核對messages/sender/iconUrl逐層唯一，與本輪指定PNG精確相等才傳給內層。
使用邊界與維護：呼叫端擁有F5的狀態及HttpClient，這裡不另驗證租戶或持有憑證、收件人與本文；局部JSON及讀取緩衝只活至一次呼叫。任何衝突都在HTTP前拒絕，不回顯內容，原始Request/Response仍由原owner管理。
*/
using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只檢查F7真實凍結本文的公開圖示；不能取代F5的收件人與品牌權威檢查。</summary>
internal sealed class F7LogoPushBodyProof(HttpMessageHandler inner, Uri icon) : DelegatingHandler(inner)
{
    private const int MaximumBody = 4096;

    /// <summary>完整核對本輪要求的圖示與未重複的JSON欄位，拒絕後不呼叫真HTTP。</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is not { } content || content.Headers.ContentLength is not (>= 1 and <= MaximumBody) ||
            content.Headers.ContentType?.MediaType != "application/json") throw Rejected();
        await content.LoadIntoBufferAsync(MaximumBody, cancellationToken).ConfigureAwait(false);
        byte[] bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var body = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
            var messages = Unique(body.RootElement, "messages");
            if (messages.ValueKind != JsonValueKind.Array || messages.GetArrayLength() != 1) throw Rejected();
            var sender = Unique(messages[0], "sender");
            var value = Unique(sender, "iconUrl");
            if (value.ValueKind != JsonValueKind.String || !string.Equals(value.GetString(), icon.AbsoluteUri, StringComparison.Ordinal))
                throw Rejected();
        }
        catch (JsonException failure)
        {
            throw new InvalidDataException("F7 frozen push proof is not valid JSON.", failure);
        }
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只借用特定欄位，決不取最後一筆覆蓋前面值；其他內容不擷取或留存。</summary>
    private static JsonElement Unique(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object) throw Rejected();
        JsonElement value = default;
        foreach (var item in parent.EnumerateObject())
        {
            if (!item.NameEquals(name)) continue;
            if (value.ValueKind != JsonValueKind.Undefined) throw Rejected();
            value = item.Value;
        }
        return value.ValueKind == JsonValueKind.Undefined ? throw Rejected() : value;
    }

    /// <summary>固定分類，不帶完整推播本文、租戶、認證或收件人。</summary>
    private static InvalidDataException Rejected() => new("F7 frozen push lacks the verified public icon.");
}
