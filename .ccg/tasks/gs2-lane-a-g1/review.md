# G1-0a Review

Updated: 2026-12-03 22:55 Asia/Taipei (UTC+08:00)

## External Review Status

- The successful Claude-only reviewer output reported no Critical findings and verified the 421-test Web suite and 122 Node tests at that revision.
- Review warnings about dead AddLaneA repeat protection, missing route-verb coverage, route literal discovery, test-host failure cleanup, and untested lane JSON parsing were fixed and rerun.
- The review also identified that broad lane `CanHandle` implementations could intercept F9 approval postbacks. The dispatcher now reserves `ap=` in startup prefix validation and routes matching postbacks directly to the native F9 fallback. Tests cover both reserved-prefix rejection and broad-handler bypass, and the configured Program test resolves the scoped `ApprovalPostbackHandler` wrapper.
- Equal-priority overlap that depends on runtime `CanHandle` remains a fail-closed execution-time check. The exception propagates to the existing Webhook queue error owner. The startup validator cannot determine arbitrary handler runtime predicates without executing business code.
- The configuration loader only fills keys with no existing effective value. `IConfigurationManager` assignment broadcasts defaults through current providers, so a source comment records this behavior. Only non-secret lane defaults are loaded.

## Final Dual-Model Attempt

The final `Start-CcgDualModelRun.ps1` invocation did not complete either backend. Gemini returned 403／503. Claude reported the monthly spend limit. `dualModelComplete=false`; this is not a successful dual-model review. No model output was available for the final F9 changes.

## Local Verification

- `dotnet test SpeechMessageProducts.GoodShepherd2.Web.Tests -c Release`: 428 passed, 0 failed.
- `node --test SpeechMessageProducts.GoodShepherd2.Web.Tests/js/*.test.cjs`: 122 passed, 0 failed.
- `dotnet build SpeechMessageProducts.GoodShepherd2.Web -c Release`: 0 warnings, 0 errors.
- `dotnet build SpeechMessageProducts.GoodShepherd.Core -c Release -f net462` and `-f net10.0`: both passed with 0 warnings and 0 errors.
- Core.Tests: 413 passed for `net48` and 413 passed for `net10.0`.
- Dynamics.Plugins.Tests: 621 passed for `net48`.
- `python tools/RepoQuality/check_file_documentation.py`: 2,506 checked, 0 failures.
- LiveGS2 deployment and `/health/ready` remain pending integration-branch merge.

## G1-1 合併候選複驗

- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜`f8198abf9` 全方案 Release 建置 0 錯誤。LocalDB 就緒後完整重跑 32 組共 12,196 項通過。兩位申請人的併發回應依實際勝出列驗證，落敗者只取得末四碼。實機清理路徑以合成 SDK 驗證範圍、資料列版本及租約歸還。
- 送件、雙鍵拒重與零殘留的實機證據仍待 goodshepherd20 解除停寫、CR-A-006 的 `new_consenton` 發布讀回。T00 仍待 U1 與測試站部署。外部雙模型審查因供應商額度不足未完成。
