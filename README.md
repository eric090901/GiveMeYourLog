# GiveMeYourLog

FFXIV 繁中服（API 13）招募板與隊伍排名檢視器。

## 主要功能

- 對應遊戲內招募板（PF）的 16 項分類篩選與快捷切換
- 點開招募詳情時被動讀取 `AgentLookingForGroup.LastViewedListing` 的隊員 `ContentId` 與職業（零額外網路請求）
- 支援手動點擊「解析成員」透過冒險者銘牌（`AgentCharaCard`）查詢並永久快取至本機 `cid_cache.json`（無雲端共享庫、不上傳任何資料）
- 房主與非房主皆優先顯示**該招募副本**的對應成績（支援「該副本最佳 / 優先同職 / 補全本 / 全本最佳」切換）
- 獨立「成員個人成績單」視窗：零式最佳、絕境戰最佳、滅/極幻與最高戰績皆兩行顯示副本名稱與 PR

## 建置方式

1. 確認本機已安裝 .NET SDK 與對應版本的 Dalamud（包含 `Dalamud.dll` 與 `FFXIVClientStructs.dll`）。
2. `Directory.Build.props` 會自動偵測常見啟動器路徑；若放在自訂資料夾，請執行：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Setup-LocalProps.ps1
   
## 安裝方式（自訂插件庫）

1. 開啟遊戲內的 `/xlplugins` → 點右下角 **設定（齒輪）** → **實驗性** → **自訂插件庫**。
2. 貼上以下網址並按 **+** 新增，接著點擊 **儲存並關閉**：
   ```text
   [https://eric090901.github.io/GiveMeYourLog/repo.json](https://eric090901.github.io/GiveMeYourLog/repo.json)