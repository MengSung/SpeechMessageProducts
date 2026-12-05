# 檔案整體說明
# 目的與定位：保護 M2 基線工具對固定資源範圍、完整計數及同回合時序的檢查。
# 主要功能與流程：使用獨立合成前後收據，注入分組計數錯置、活動作業殘留、缺欄、
# 重複欄、非零首寫基線、角色資料殘留、時序錯誤、切換部署、工作程序或正式 Channel，以及清理同時漏查。
# 逐項斷言比較結果、退出碼與雜湊。
# 使用邊界與維護：全部資料由單案擁有，命令測試的獨立暫存目錄於 finally 路徑清除。
# 不接觸真實組織、網路、憑證或背景服務，合成計數不代表彩排環境結果。

from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

import compare_m2_baseline as baseline


def fixture():
    """建立可獨立核對的合成回合，兩個 Channel 與兩個測試教會分開呈現。"""
    prior = {
        "organization": "goodshepherd20",
        "organizationId": "ec4d281b-bbe7-f111-8cce-00155d007916",
        "runId": "df4b6959-be45-4ac9-9535-9023fa25f65e",
        "capturedAt": "2026-12-04T20:00:00+08:00",
        "deploymentSha": "a" * 40,
        "workerProcess": dict(pid=6420, startedAt="2026-12-04T19:58:00+08:00"),
        "host": dict(webhookRetained=0, hangfireEnqueued=0, hangfireProcessing=0,
                     hangfireScheduled=8, activeConnections=1),
        "channels": {"T00": dict(lineChannelId="2000000001", menus=1, aliases=0, availableSlots=0),
                     "T01": dict(lineChannelId="2000000002", menus=2, aliases=1, availableSlots=12)},
        "tenants": {code: dict(accounts=0, contacts=0, groups=0, nodes=0, settings=0,
                               importJobs=0, invites=0, auditEvents=0, sendRecords=0, allocations=0,
                               applications=0, approvals=0, paymentIntents=0, memberDrafts=0,
                               roles=0, rolePermissions=0, roleAssignments=0)
                    for code in ("g001", "g002")},
    }
    current = deepcopy(prior)
    current["capturedAt"] = "2026-12-04T21:00:00+08:00"
    return prior, current


class M2BaselineTests(unittest.TestCase):
    """測試逐項差異、回合邊界及檔案介面，避免缺值與加總抵銷。"""

    def test_independent_counts_and_background_work(self):
        """兩個 Channel 的宮格總數相同時，各自的偏差仍會保留。"""
        before, after = fixture()
        self.assertEqual([], baseline.compare(before, after))
        after["channels"]["T00"]["menus"] += 1
        after["channels"]["T01"]["menus"] -= 1
        after["host"]["hangfireProcessing"] = 1
        after["tenants"]["g001"]["importJobs"] = 1
        self.assertEqual(["channel.T00.menus", "channel.T01.menus", "host.hangfireProcessing",
                          "tenant.g001.importJobs"], baseline.compare(before, after))

    def test_rejects_replaced_channel_or_deployed_revision_even_with_equal_counts(self):
        """同回合 T01 換正式頻道或 Host 換部署版本時，全部計數相同仍不能判定回到原基線。"""
        for mutate in (
            lambda value: value["channels"]["T01"].__setitem__("lineChannelId", "2000000003"),
            lambda value: value["channels"]["T01"].__setitem__("lineChannelId", value["channels"]["T00"]["lineChannelId"]),
            lambda value: value["channels"]["T01"].pop("lineChannelId"),
            lambda value: value.__setitem__("deploymentSha", "b" * 40),
            lambda value: value.pop("deploymentSha"),
        ):
            before, after = fixture()
            mutate(after)
            with self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_matches_the_same_worker_across_timezone_formats(self):
        """同一工作程序的啟動時刻即使以不同時區表示，仍是同一筆觀察。"""
        before, after = fixture()
        after["workerProcess"]["startedAt"] = "2026-12-04T11:58:00+00:00"
        self.assertEqual([], baseline.compare(before, after))

    def test_rejects_recycled_worker_with_equal_counts(self):
        """換 PID 或回收後重用舊 PID 時，相等的資源數無法證明原 Host 已排空。"""
        for field, value in (("pid", 6432), ("startedAt", "2026-12-04T20:50:00+08:00")):
            before, after = fixture()
            after["workerProcess"][field] = value
            with self.subTest(field=field), self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_rejects_invalid_worker_identity(self):
        """拒絕缺工作程序、無時區、晚於取樣及不合法 PID。"""
        for worker in (
            None,
            dict(pid=True, startedAt="2026-12-04T19:58:00+08:00"),
            dict(pid=0, startedAt="2026-12-04T19:58:00+08:00"),
            dict(pid=6420, startedAt="2026-12-04T19:58:00"),
            dict(pid=6420, startedAt="2026-12-04T21:05:00+08:00"),
        ):
            before, after = fixture()
            if worker is None:
                after.pop("workerProcess")
            else:
                after["workerProcess"] = worker
            with self.subTest(worker=worker), self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_onboarding_approval_and_invite_draft_cannot_be_omitted(self):
        """開通申請、F9 審核、付款意圖與待核驗草稿均獨立比較，不得省略。"""
        before, after = fixture()
        after["tenants"]["g001"]["approvals"] = 1
        after["tenants"]["g002"]["memberDrafts"] = 1
        self.assertEqual(["tenant.g001.approvals", "tenant.g002.memberDrafts"],
                         baseline.compare(before, after))
        del after["tenants"]["g001"]["paymentIntents"]
        with self.assertRaises(ValueError):
            baseline.compare(before, after)

    def test_role_counts_require_all_three_sources_and_expose_residual(self):
        """三種權限資料各自不可省略，殘留回報對應教會與計數。"""
        for field in ("roles", "rolePermissions", "roleAssignments"):
            before, after = fixture()
            after["tenants"]["g002"][field] = 1
            with self.subTest(field=field):
                self.assertEqual([f"tenant.g002.{field}"], baseline.compare(before, after))
                del after["tenants"]["g002"][field]
                with self.assertRaises(ValueError):
                    baseline.compare(before, after)

    def test_first_write_cli_rejects_nonzero_tenant_counts(self):
        """單檔首寫只要求教會資料為零，既有 Host 與 Channel 計數可非零。"""
        before, _ = fixture()
        with TemporaryDirectory() as folder:
            path = Path(folder) / "before.json"
            command = [sys.executable, str(Path(baseline.__file__)), str(path), "--first-write-baseline"]
            path.write_text(json.dumps(before), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(path.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["beforeSha256"])
            before["tenants"]["g002"]["roleAssignments"] = 1
            path.write_text(json.dumps(before), encoding="utf-8")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)

    def test_rejects_missing_counts_and_wrong_run(self):
        """任何範圍、必需欄位、組織與時間缺漏均無法判為清理通過。"""
        for change in (
            lambda value: value["host"].pop("activeConnections"),
            lambda value: value["tenants"].pop("g002"),
            lambda value: value["channels"]["T01"].__setitem__("menus", True),
            lambda value: value.__setitem__("organization", "construction"),
            lambda value: value.__setitem__("capturedAt", "2026-12-04T20:00:00+08:00"),
        ):
            before, after = fixture()
            change(after)
            with self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_cleanup_requires_each_formal_identity_to_be_absent(self):
        """即使計數相等，保留某個主鍵、錯教會或漏一筆查驗時，仍不能通過。"""
        before, after = fixture()
        tenant = "df4b6959-be45-4ac9-9535-9023fa25f65a"
        before_cleanup = {key: before[key] for key in ("runId", "organization", "organizationId")}
        before_cleanup["capturedAt"] = "2026-12-04T20:30:00+08:00"
        other = "df4b6959-be45-4ac9-9535-9023fa25f65c"
        before_cleanup["tenants"] = {"g001": tenant, "g002": other}
        before_cleanup["records"] = [
            dict(entity="account", id=tenant, tenantCode="g001", present=True),
            dict(entity="account", id=other, tenantCode="g002", present=True),
            dict(entity="new_importjob", id="df4b6959-be45-4ac9-9535-9023fa25f65b", tenantCode="g001", present=True),
            dict(entity="new_tenantapplication", id="df4b6959-be45-4ac9-9535-9023fa25f65d", tenantCode="g001", present=True),
        ]
        created = deepcopy(before_cleanup)
        created["capturedAt"] = "2026-12-04T20:20:00+08:00"
        for record in created["records"]:
            record.pop("present")
        after_cleanup = deepcopy(before_cleanup)
        after_cleanup["capturedAt"] = "2026-12-04T20:55:00+08:00"
        for record in after_cleanup["records"]:
            record["present"] = False
        self.assertEqual([], baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created))
        after_cleanup["records"][2]["present"] = True
        self.assertEqual(["new_importjob"], baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created))
        with TemporaryDirectory() as folder:
            paths = [Path(folder) / f"{index}.json" for index in range(5)]
            for path, document in zip(paths, (before, after, before_cleanup, after_cleanup, created)):
                path.write_text(json.dumps(document), encoding="utf-8")
            comparison_only = [sys.executable, str(Path(baseline.__file__)), str(paths[0]), str(paths[1])]
            command = comparison_only + ["--cleanup-before", str(paths[2]), "--cleanup-after", str(paths[3]),
                                         "--created-records", str(paths[4])]
            result = subprocess.run(command, capture_output=True, text=True, timeout=20)
            self.assertEqual(1, result.returncode)
            self.assertEqual(["new_importjob"], json.loads(result.stdout)["residualEntityTypes"])
            after_cleanup["records"][2]["present"] = False
            paths[3].write_text(json.dumps(after_cleanup), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(paths[3].read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["cleanupAfterSha256"])
            for proof, path in ((before, paths[0]), (after, paths[1])):
                proof["tenants"]["g001"]["roles"] = 1
                path.write_text(json.dumps(proof), encoding="utf-8")
            self.assertEqual(0, subprocess.run(comparison_only, capture_output=True, timeout=20).returncode)
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)
            before["tenants"]["g001"]["roles"] = 0
            paths[0].write_text(json.dumps(before), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20)
            self.assertEqual(1, result.returncode)
            self.assertEqual(["tenant.g001.roles"], json.loads(result.stdout)["differentCounters"])
            after["tenants"]["g001"]["roles"] = 0
        after_cleanup["records"][2]["tenantCode"] = "g002"
        with self.assertRaises(ValueError):
            baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created)
        after_cleanup["records"].pop()
        with self.assertRaises(ValueError):
            baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created)

    def test_cleanup_cli_requires_all_created_identities(self):
        """清理前後若同時漏掉一筆建立清冊的節點，計數仍相等也須拒絕。"""
        before, after = fixture()
        owners = {"g001": "df4b6959-be45-4ac9-9535-9023fa25f65a",
                  "g002": "df4b6959-be45-4ac9-9535-9023fa25f65c"}
        node = dict(entity="new_pastoralnode", id="df4b6959-be45-4ac9-9535-9023fa25f65b",
                    tenantCode="g001")
        created = {key: before[key] for key in ("runId", "organization", "organizationId")}
        created.update(capturedAt="2026-12-04T20:20:00+08:00", tenants=owners,
                       records=[dict(entity="account", id=identifier, tenantCode=code)
                                for code, identifier in owners.items()] + [node])
        prior = deepcopy(created)
        prior.update(capturedAt="2026-12-04T20:30:00+08:00",
                     records=[dict(row, present=True) for row in created["records"]])
        current = deepcopy(prior)
        current.update(capturedAt="2026-12-04T20:55:00+08:00",
                       records=[dict(row, present=False) for row in prior["records"]])
        with TemporaryDirectory() as folder:
            paths = [Path(folder) / f"{index}.json" for index in range(5)]
            for path, document in zip(paths, (before, after, prior, current, created)):
                path.write_text(json.dumps(document), encoding="utf-8")
            command = [sys.executable, str(Path(baseline.__file__)), str(paths[0]), str(paths[1]),
                       "--cleanup-before", str(paths[2]), "--cleanup-after", str(paths[3])]
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)
            command.extend(("--created-records", str(paths[4])))
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(paths[4].read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["createdRecordsSha256"])
            for path, document in zip(paths[2:4], (prior, current)):
                document["records"].pop()
                path.write_text(json.dumps(document), encoding="utf-8")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)


    def test_cli_hashes_and_rejects_duplicate_receipt_keys(self):
        """實際命令保留原始位元組雜湊，重複鍵或殘留連線各有明確退出碼。"""
        before, after = fixture()
        with TemporaryDirectory() as folder:
            before_file = Path(folder) / "before.json"
            after_file = Path(folder) / "after.json"
            before_file.write_text(json.dumps(before), encoding="utf-8")
            after_file.write_text(json.dumps(after), encoding="utf-8")
            command = [sys.executable, str(Path(baseline.__file__)), str(before_file), str(after_file)]
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(before_file.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["beforeSha256"])
            after["host"]["activeConnections"] = 2
            after_file.write_text(json.dumps(after), encoding="utf-8")
            self.assertEqual(1, subprocess.run(command, capture_output=True, timeout=20).returncode)
            after_file.write_text('{"runId":"duplicate",' + json.dumps(after)[1:], encoding="utf-8")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)


if __name__ == "__main__":
    unittest.main()
