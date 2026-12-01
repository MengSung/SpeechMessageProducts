# 唯讀排查證據

本文件僅保留模型能力、程式判斷與匿名結果；不保留驗證資訊、使用者對話或網路標頭。

## 本機模型目錄（coding 路徑）

```json
[
  {
    "slug": "gpt-6.1-sol",
    "input_modalities": [
      "text",
      "image"
    ],
    "supported_reasoning_levels": [
      {
        "effort": "low",
        "description": ""
      },
      {
        "effort": "medium",
        "description": ""
      },
      {
        "effort": "high",
        "description": ""
      },
      {
        "effort": "xhigh",
        "description": ""
      },
      {
        "effort": "max",
        "description": ""
      }
    ],
    "supports_reasoning_summaries": true,
    "supports_reasoning_summary_parameter": true,
    "supported_endpoints": [
      "/v1/responses",
      "/v1/chat/completions"
    ],
    "default_reasoning_level": "medium"
  },
  {
    "slug": "gpt-6.2-sol",
    "input_modalities": [
      "text"
    ],
    "supported_reasoning_levels": [
      {
        "effort": "low",
        "description": ""
      },
      {
        "effort": "medium",
        "description": ""
      },
      {
        "effort": "high",
        "description": ""
      },
      {
        "effort": "xhigh",
        "description": ""
      },
      {
        "effort": "max",
        "description": ""
      },
      {
        "effort": "ultra",
        "description": ""
      }
    ],
    "supports_reasoning_summary_parameter": false,
    "supported_endpoints": [],
    "default_reasoning_level": "low"
  },
  {
    "slug": "gpt-6.2-astra",
    "input_modalities": [
      "text"
    ],
    "supported_reasoning_levels": [
      {
        "effort": "low",
        "description": ""
      },
      {
        "effort": "medium",
        "description": ""
      },
      {
        "effort": "high",
        "description": ""
      },
      {
        "effort": "xhigh",
        "description": ""
      },
      {
        "effort": "max",
        "description": ""
      },
      {
        "effort": "ultra",
        "description": ""
      }
    ],
    "supports_reasoning_summary_parameter": false,
    "supported_endpoints": [],
    "default_reasoning_level": "low"
  }
]
```

## 桌面 App 靜態判斷

- 安裝套件：OpenAI.Codex_26.1120.6357.0；owl-app.ini 版本 26.1120.50957。未檢查更新、未更新或重新啟動。
- Work 模型解析：webview/assets/async/366996.9782070574.js 將 configurable_thinking_effort / thinking_efforts / product_features.attachments 轉換成 modelConfigBySlug 內對應能力。
- Work 設定：webview/assets/async/181649.8480631449.js 與 603068.792cfcf2db.js 的模型推理選項讀取 modelConfigBySlug[model].thinkingEfforts。
- Coding 圖片插入：webview/assets/async/102734.cdd4b920b9.js 等，inputModalities 不含 image 時拒絕；Work 拖放走另一條 attachments 路徑。
- 上述為唯讀安裝檔觀察，不是 UI 實機重現；尚未取得 6.2 Work 當前 /models 回應，不能認定實際缺欄位或上游不支援。

## 查詢界限

- 已找到 Work 瀏覽器資料目錄，但 Chromium block cache 正被占用，讀取回報 PermissionError；未關閉程式、未解鎖、未複製認證資料、未擷取完整流量。
- 不讀 auth.json、Cookie、CodexManager rpc-token、資料庫秘密或對話檔案。
- 本地設定未變更；模型清單出現 xhigh 不能證明上游接受或實際使用。

## 外部分析

- 自癒入口已並行呼叫 Gemini / Claude，兩次健康檢查通過；Claude 產生可用結果，Gemini 兩次回覆 HTTP 503。
- summary: 20261128-162611-sol62-capabilities-analysis-analyzer/summary.json；ok=false、dualModelComplete=false、quotaBlocked=false、degradedFallback=false。
- 這是雙模型未完成，不是獲准的 quota 單模型降級；Claude 結果僅作旁證，未進入修改。
- Claude 同意最重要缺口是 Work 真正 /models 能力，不可把 coding catalog 或 summaries 旗標直接認定為根因。
- 對 Claude「reasoning token 隨等級改變可證明實際生效」的建議不採用：用量變動不是決定性證據；需供應端確認有效參數，否則標示無法驗證。

## 2026-11-28 後續唯讀查核

- 49792.d8d33ace73.js 的模型 query 透過 Request.safeGet("/models") 取得資料，再交給 Ov 解析；queryKey 分為 chatgpt-models 與 chatgpt-models/merged，staleTime 為 FIVE_MINUTES，refetchOnWindowFocus=true。這只證明客戶端取用相對端點與快取規則，不證明實際路由 host、上游支援或 6.2 回應內容。
- 89655.189d969517.js 中，選用模型只有在 configurableThinkingEffort 為真且 thinkingEfforts 非空時，才由選用值或模型預設取出 thinkingEffort。這是選取值判斷，不足以單獨證明滑桿渲染的完整條件。
- 唯讀 UI 可取得視窗控制樹；嘗試開啟本次調查對話時回報 coordinate input geometry is unavailable，沒有成功切換或變更模型。不因這項限制停止其他對話或重啟 App。
- 本輪官方文件搜尋未取得可支持 Sol 6.2 能力的結果；不補造官方支援聲明。
- 重試 run：20261128-184559-sol62-capabilities-analysis-retry-analyzer；Claude 有可用輸出，Gemini 正式分析 HTTP 403、probe HTTP 503。ok=false、dualModelComplete=false、quotaBlocked=false、degradedFallback=false。不是完整雙模型成功，也不是 quota 降級。
- Claude 輸出中「未經自癒入口」的自述不採信：本輪實際由專案入口啟動，以上述 summary.json 為準。「上游缺欄位即不支援」也不成立，缺能力宣告仍可能是資料錯誤；延遲或 token 用量變化仍不能證明指定 effort 生效。

目前最可疑的是 Work 能力宣告或處理相容性，但未取得實際回應前不得定案。可用的臨時選擇是使用者已觀察到具有推理滑桿的 6.1 Sol；不把 6.2 的「中」認定為真正有效參數。安全查核界限內仍缺實際模型回應，任務維持 planning，未修復、未歸檔。
