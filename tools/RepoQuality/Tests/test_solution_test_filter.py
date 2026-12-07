"""檔案整體說明

目的與定位：使用暫存空方案執行 dotnet test 的真實 VSTest 入口，同一組參數走與產品方案相同的 MSBuild solution target。逐項移除核定排除條件或插入覆寫，斷言子程序拒絕並帶固定錯誤代碼。
測試範圍：空方案沒有任何產品專案、D365 SDK、測試帳號、外部網路或資料；只比較退出碼與診斷，並保留核定一般篩選及核定 LiveGS2 工作包。
生命週期：每次進程由 unittest 直接擁有，限時結束。TemporaryDirectory 持有唯一合成輸入，完成或例外後都回收，無共享組態、秘密或產品資料。
"""

import pathlib
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
TARGETS = ROOT / "Directory.Solution.targets"
PLAN = ROOT / "文件/規劃設計書/產品規劃書/好牧人2.0/實作計畫-好牧人2.0-1.0/02_三條線操作說明.md"


class SolutionTestFilterTests(unittest.TestCase):
    """確認一般與實機選擇在啟動入口得到核定行為。"""

    def setUp(self):
        """建空方案，覆製 repository target，讓 red 測試也可執行。"""
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = pathlib.Path(temp.name)
        self.solution = self.root / "SpeechMessageProducts.sln"
        self.solution.write_text(
            "Microsoft Visual Studio Solution File, Format Version 12.00\nGlobal\nEndGlobal\n",
            encoding="utf-8",
        )
        if TARGETS.is_file():
            shutil.copyfile(TARGETS, self.root / TARGETS.name)
        self.filter = re.search(
            r'dotnet test .* -c Release --filter "(Category!=[^"]+)"',
            PLAN.read_text(encoding="utf-8-sig"),
        ).group(1)

    def run_filter(self, *arguments):
        """只允許空方案的列舉命令。逾時時 subprocess 回收直接擁有的進程。"""
        return subprocess.run(
            ["dotnet", "test", str(self.solution), "--no-build", "--list-tests", *arguments],
            cwd=self.root,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=45,
            check=False,
        )

    def test_all_required_categories_are_excluded(self):
        """逐項移除排除項，並驗遺漏及 OR 擴張，各回非零與固定診斷。"""
        conditions = self.filter.split("&")
        for arguments in [(), ("--filter", self.filter + "|Category=P7Live")] + [
            ("--filter", "&".join(item for item in conditions if item != missing))
            for missing in conditions
        ]:
            with self.subTest(arguments=arguments):
                result = self.run_filter(*arguments)
                self.assertNotEqual(0, result.returncode)
                self.assertIn("GS2TEST001", result.stdout)

    def test_plan_offline_and_explicit_package_filters_are_allowed(self):
        """保留 02 §4 的離線模式和只含單一工作包的 LiveGS2 模式。"""
        for value in (self.filter, "Category=LiveGS2&WP=G3-0"):
            with self.subTest(value=value):
                result = self.run_filter("--filter", value)
                self.assertEqual(0, result.returncode, result.stdout)

    def test_runsettings_filter_override_is_rejected(self):
        """額外 runsettings 參數不能換成會選取舊實機的篩選。"""
        result = self.run_filter("--filter", self.filter, "--", "RunConfiguration.TestCaseFilter=Category=P7Live")
        self.assertNotEqual(0, result.returncode)
        self.assertIn("GS2TEST001", result.stdout)


if __name__ == "__main__":
    unittest.main()
