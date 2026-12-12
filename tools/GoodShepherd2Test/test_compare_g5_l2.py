# 檔案整體說明
# 目的與定位：測試 G5-1 L2 回執驗證器面對缺證據、跨教會資料及資源殘留時的判定。
# 主要功能與流程：由固定值產生二十間合成教會與獨立清冊及讀回，注入重複識別、
# 原案跨教會、同步漏查、工作程序重啟、非白名單組織與收據時序錯置。各測試明確
# 斷言拒絕或逐欄差異，同時檢查命令輸出只含原件指紋、計數且不顯示原始正式主鍵。
# 使用邊界與維護：全部輸入為本機合成，命令透過一次性暫存目錄與有界子程序執行，
# 案例退場關閉子程序管線並清除資料，不使用 SDK、網路、操作員帳密或真實正式資料。

from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from uuid import UUID

import compare_g5_l2 as l2
import compare_m2_baseline as m2


def fixture():
    """以固定 UUID 建立獨立的完整六份回執，保留非零主機及 Channel 基線。"""
    common = {
        "organization": "goodshepherd20",
        "organizationId": "ec4d281b-bbe7-f111-8cce-00155d007916",
        "runId": "e4cdf695-02b0-4f8d-bd52-6a3da035ab37",
        "deploymentSha": "a" * 40,
        "channelId": "c66e5c2d-bde7-f111-8cce-00155d007916",
    }
    tenant_codes = [f"g{number:03d}" for number in range(50, 70)]
    host = dict.fromkeys(("webhookRetained", "hangfireEnqueued", "hangfireProcessing", "hangfireScheduled",
                         "activeConnections", "activeTimers", "processHandles", "pushBatchPending"), 0)
    host["processHandles"] = 128
    baseline = common | {
        "capturedAt": "2026-12-12T20:00:00+08:00",
        "workerProcess": {"pid": 6214, "startedAt": "2026-12-12T18:00:00+08:00"},
        "privateBytes": 100_000_000,
        "activeTenantCodes": [],
        "host": host,
        "channel": {"menus": 1, "aliases": 1, "availableSlots": 300},
        "tenants": {code: {"availableCourseSeats": 0, "retainedJobs": 0, "reservedSlots": 0}
                    for code in tenant_codes},
    }
    peak = deepcopy(baseline)
    peak["capturedAt"] = "2026-12-12T20:01:00+08:00"
    peak["host"]["activeConnections"] = 20
    peak["privateBytes"] = 110_000_000
    peak["activeTenantCodes"] = tenant_codes
    drained = deepcopy(baseline)
    drained["capturedAt"] = "2026-12-12T20:05:00+08:00"
    drained["privateBytes"] = 101_000_000
    records = []
    for number, code in enumerate(tenant_codes, start=50):
        tenant = str(UUID(int=number))
        records.extend({"code": code, "tenantId": tenant, "entity": entity, "id": str(UUID(int=number + offset))}
                       for entity, offset in (("account", 0), ("new_slotrequest", 100), ("new_present_record", 200)))
        records[-3]["isTestTenant"] = True
    created = common | {"capturedAt": "2026-12-12T20:02:00+08:00", "records": records}
    prior = common | {"capturedAt": "2026-12-12T20:03:00+08:00",
                      "records": [record | {"present": True} for record in records]}
    current = common | {"capturedAt": "2026-12-12T20:04:00+08:00",
                        "records": [record | {"present": False} | ({"isTestTenant": None} if record["entity"] == "account" else {})
                                    for record in records]}
    return baseline, peak, drained, created, prior, current


class G5L2OfflineTests(unittest.TestCase):
    """保護原回合、逐教會資源與逐主鍵精確清理契約。"""

    def test_verified_round_and_m2_range_stays_restricted(self):
        """完整組合通過 L2；相同租戶範圍不能被既有 M2 CLI 接受。"""
        bundle = fixture()
        result = l2.verify(*bundle)
        self.assertEqual(60, result["originalRecordCount"])
        self.assertEqual([], result["differentCounters"])
        self.assertEqual([], result["residualRecordTypes"])
        self.assertEqual(101_000_000, result["privateBytesSamples"]["drained"])
        baseline = {
            key: bundle[0][key] for key in ("organization", "organizationId", "runId", "capturedAt",
                                           "deploymentSha", "workerProcess")
        } | {
            "host": dict.fromkeys(m2.HOST, 0),
            "channels": {"T01": dict.fromkeys(m2.CHANNEL, 0) | {"lineChannelId": "2000000002"}},
            "tenants": {code: dict.fromkeys(m2.TENANT, 0) for code in bundle[0]["tenants"]},
        }
        with self.assertRaisesRegex(ValueError, "教會範圍"):
            m2.receipt(baseline)

    def test_role_of_each_capture_and_stable_process(self):
        """換複本、程序、部署、Channel 或取樣時序均拒絕。"""
        for index, field, value in (
            (1, "organization", "goodshepherdback"),
            (3, "organizationId", "fdcdf695-02b0-4f8d-bd52-6a3da035ab37"),
            (2, "workerProcess", {"pid": 9999, "startedAt": "2026-12-12T18:00:00+08:00"}),
            (4, "deploymentSha", "b" * 40),
            (5, "channelId", "e4cdf695-02b0-4f8d-bd52-6a3da035ab37"),
            (5, "capturedAt", "2026-12-12T20:06:00+08:00"),
        ):
            with self.subTest(field=field):
                reports = fixture()
                reports[index][field] = value
                with self.assertRaises(ValueError):
                    l2.verify(*reports)

    def test_rejects_foreign_or_missing_tenants_and_incomplete_counters(self):
        """縮小範圍、改用保留基準教會或刪計數欄不能冒充二十間回合。"""
        reports = fixture()
        reports[1]["tenants"]["g049"] = reports[1]["tenants"].pop("g050")
        with self.assertRaisesRegex(ValueError, "二十間"):
            l2.verify(*reports)
        reports = fixture()
        del reports[2]["host"]["pushBatchPending"]
        with self.assertRaisesRegex(ValueError, "計數欄位"):
            l2.verify(*reports)

    def test_proves_twenty_active_and_test_account_flags(self):
        """相同資源值仍須有二十間同時在場，且每筆存在的教會須證明測試旗標。"""
        reports = fixture()
        reports[1]["activeTenantCodes"].pop()
        with self.assertRaisesRegex(ValueError, "同時在場"):
            l2.verify(*reports)
        reports = fixture()
        reports[4]["records"][0]["isTestTenant"] = False
        with self.assertRaisesRegex(ValueError, "測試教會旗標"):
            l2.verify(*reports)

    def test_rejects_duplicate_key_and_cross_tenant_reassignment(self):
        """複製正式主鍵或把某筆原出席列改指鄰教會時拒絕。"""
        reports = fixture()
        reports[3]["records"].append(reports[3]["records"][0].copy())
        with self.assertRaisesRegex(ValueError, "主鍵重複"):
            l2.verify(*reports)
        reports = fixture()
        source, neighbor = reports[5]["records"][2], reports[5]["records"][3]
        source.update(code=neighbor["code"], tenantId=neighbor["tenantId"])
        with self.assertRaisesRegex(ValueError, "與原清冊不符"):
            l2.verify(*reports)

    def test_independent_manifest_detects_matching_omissions(self):
        """前後讀回都漏查同一筆也會被獨立交易清冊檢出。"""
        reports = fixture()
        for index in (4, 5):
            del reports[index]["records"][2]
        with self.assertRaisesRegex(ValueError, "缺少原主鍵"):
            l2.verify(*reports)

    def test_initial_occupancy_and_precise_counter_drift(self):
        """首寫前殘留直接拒絕，尾端只報出實際差異位置與原列的實體類型。"""
        reports = fixture()
        reports[0]["tenants"]["g050"]["retainedJobs"] = 1
        with self.assertRaisesRegex(ValueError, "既有資源"):
            l2.verify(*reports)
        reports = fixture()
        reports[2]["tenants"]["g069"]["retainedJobs"] = 1
        reports[2]["channel"]["aliases"] = 0
        reports[5]["records"][2]["present"] = True
        summary = l2.verify(*reports)
        self.assertEqual(["channel.aliases", "g069.retainedJobs"], summary["differentCounters"])
        self.assertEqual(["new_present_record"], summary["residualRecordTypes"])

    def test_cli_exit_codes_and_raw_hashes(self):
        """命令成功附原件雜湊，殘留回 1，重複 JSON 欄位回 2 且無成功收據。"""
        with TemporaryDirectory() as directory:
            paths = [Path(directory) / f"{number}.json" for number in range(6)]
            docs = fixture()
            for path, document in zip(paths, docs, strict=True):
                path.write_text(json.dumps(document), encoding="utf-8")
            command = [sys.executable, str(Path(l2.__file__)), *map(str, paths)]
            result = subprocess.run(command, capture_output=True, timeout=10, check=False)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(sha256(paths[0].read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["inputSha256"]["baseline"])
            self.assertNotIn(docs[0]["channelId"].encode(), result.stdout)
            docs[5]["records"][2]["present"] = True
            paths[5].write_text(json.dumps(docs[5]), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, timeout=10, check=False)
            self.assertEqual(1, result.returncode, result.stderr)
            paths[1].write_text('{"organization":1,"organization":2}', encoding="utf-8")
            result = subprocess.run(command, capture_output=True, timeout=10, check=False)
            self.assertEqual(2, result.returncode)
            self.assertFalse(result.stdout)


if __name__ == "__main__":
    unittest.main()
