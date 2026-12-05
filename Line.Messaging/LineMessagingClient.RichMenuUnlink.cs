/*
檔案整體說明
目的與定位：C-053 的具名宮格解除 SDK 擴充，供短期 LINE 租約提交原教會的舊宮格批次並查詢原始回執。
主要功能與流程：輸入最多十二個不同且格式完整的 LINE 宮格 ID，只送 unlink 與既有 from 欄位。
取得 202 及唯一受限的正式 request ID 後才交付回執。進度讀取依同一 request ID，要求官方狀態與 UTC 時間完整。
使用邊界與維護：SDK 不推定宮格所有權。Host 先按 C-012、D365 與現行個人連結驗證範圍，並先持久化作業。
SDK 不負責重送或刪除。所有請求與回應在單次 await 內釋放，憑證由既有 SDK 租約管理。
回傳純值不含使用者、權杖或完整回應。逾時或契約不符由呼叫端保留原宮格與容量。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Line.Messaging
{
    /// <summary>LINE 查詢原批次的正式處理狀態。僅成功可作為上層清理的必要證據。</summary>
    public enum RichMenuUnlinkBatchPhase
    {
        /// <summary>供應商仍在處理，應保留舊宮格。</summary>
        Ongoing,
        /// <summary>供應商確認原批次成功，上層仍需核對本教會作業及當前引用。</summary>
        Succeeded,
        /// <summary>部分或全部項目失敗，不能刪除舊宮格。</summary>
        Failed
    }

    public partial class LineMessagingClient
    {
        /// <summary>只解除各指定宮格上的個人連結。回傳正式 request ID，通訊不明時不自行重試。</summary>
        /// <param name="menuIds">Host 已確認屬於原作業的完整舊宮格，最多十二個。</param>
        /// <returns>應與原作業一併保存的 LINE 回執識別。</returns>
        public async Task<string> SubmitScopedRichMenuUnlinkAsync(IReadOnlyCollection<string> menuIds)
        {
            if (menuIds is null || menuIds.Count < 1 || menuIds.Count > 12)
                throw new ArgumentException("A bounded rich menu unlink batch is required.", nameof(menuIds));
            var ids = menuIds.Take(13).ToArray();
            if (ids.Length != menuIds.Count || ids.Length > 12 || ids.Any(id => !IsUnlinkMenuId(id)) ||
                new HashSet<string>(ids, StringComparer.Ordinal).Count != ids.Length)
                throw new ArgumentException("Rich menu unlink targets must be valid and unique.", nameof(menuIds));

            using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl("/bot/richmenu/batch"));
            request.Content = new StringContent(JsonConvert.SerializeObject(new
            {
                operations = ids.Select(id => new { type = "unlink", from = id }).ToArray()
            }), Encoding.UTF8, "application/json");
            using var response = await SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.Accepted ||
                !response.Headers.TryGetValues("x-line-request-id", out var values))
                throw new InvalidOperationException("The LINE unlink acceptance receipt is missing.");
            var receipt = values.Take(2).ToArray();
            if (receipt.Length != 1 || !IsUnlinkRequestId(receipt[0]))
                throw new InvalidOperationException("The LINE unlink acceptance receipt is invalid.");
            return receipt[0];
        }

        /// <summary>以持久的 LINE 回執查詢原批次。未知階段、重複欄位或不合理時間不提供成功證據。</summary>
        /// <param name="requestId">已驗證且與同教會原作業一起保存的正式 LINE 回執。</param>
        /// <returns>該回執限定的供應商階段。</returns>
        public async Task<RichMenuUnlinkBatchPhase> ReadScopedRichMenuUnlinkAsync(string requestId)
        {
            if (!IsUnlinkRequestId(requestId))
                throw new ArgumentException("The LINE unlink request identifier is invalid.", nameof(requestId));

            var json = await GetStringAsync(ApiUrl("/bot/richmenu/progress/batch?requestId=" +
                Uri.EscapeDataString(requestId))).ConfigureAwait(false);
            try
            {
                using var input = new System.IO.StringReader(json);
                using var reader = new JsonTextReader(input) { MaxDepth = 3, DateParseHandling = DateParseHandling.None };
                var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                var phase = result["phase"]?.Type == JTokenType.String ? result.Value<string>("phase") : null;
                if (!ReadUnlinkTime(result["acceptedTime"], out var accepted) || reader.Read())
                    throw new InvalidOperationException("The LINE unlink progress receipt is invalid.");
                if (phase == "ongoing" && result["completedTime"] is null)
                    return RichMenuUnlinkBatchPhase.Ongoing;
                if ((phase == "succeeded" || phase == "failed") &&
                    ReadUnlinkTime(result["completedTime"], out var completed) && completed >= accepted)
                    return phase == "succeeded" ? RichMenuUnlinkBatchPhase.Succeeded : RichMenuUnlinkBatchPhase.Failed;
            }
            catch (JsonException)
            {
                // 供應商本文不應經 JSON 例外進入共用記錄。
                throw new InvalidOperationException("The LINE unlink progress receipt is invalid.");
            }
            throw new InvalidOperationException("The LINE unlink progress receipt is invalid.");
        }

        /// <summary>只接受 LINE 正式宮格前綴與三十二個小寫十六進位字元。</summary>
        private static bool IsUnlinkMenuId(string id) => id != null && id.Length == 41 &&
            id.StartsWith("richmenu-", StringComparison.Ordinal) &&
            id.Skip(9).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        /// <summary>外部 request ID 只用於固定進度查詢。拒絕表頭、URI 及日誌分隔字元。</summary>
        private static bool IsUnlinkRequestId(string requestId) => requestId != null &&
            requestId.Length > 0 && requestId.Length <= 128 &&
            requestId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') ||
                (c >= 'A' && c <= 'Z') || c == '-' || c == '_');

        /// <summary>只接受供應商 UTC 時間文字，供方所回完成時刻不得早於收件時刻。</summary>
        private static bool ReadUnlinkTime(JToken value, out DateTimeOffset time)
        {
            time = default;
            var text = value?.Type == JTokenType.String ? value.Value<string>() : null;
            return text != null && text.EndsWith("Z", StringComparison.Ordinal) &&
                DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out time);
        }
    }
}
