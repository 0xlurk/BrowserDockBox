# BrowserDockBox

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?logo=windows)](https://github.com/0xlurk/BrowserDockBox)
[![.NET](https://img.shields.io/badge/.NET-7.0%20WPF-512BD4?logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/7.0)
[![Zero Injection](https://img.shields.io/badge/Safety-Zero%20JS%20Injection%20%2F%20No%20Script-2EA043)](#為什麼安全零腳本零注入)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

> **Windows 輕量可擴充瀏覽器視窗停靠與循環倒數小工具（支援 1～6 開自由加減）** — 解決網頁遊戲「**最小化／被遮擋就暫停**」與「**限制最小視窗大小**」的雙重痛點。完全使用原廠 Edge / Chrome 視窗，**0 腳本、0 JS 注入、單檔僅 ~220 KB**！
>
> *A lightweight, zero-injection Windows window manager & AFK countdown timer for keeping 1 to 6 browser windows (Edge / Chrome / any app) visible at full size in tiny corner peeks without pausing background-throttled web games.*

---

## 🎯 適用情境（Use Cases）

### 1. 🎮 瀏覽器遊戲／網頁遊戲雙開掛機（最核心痛點）
玩網頁遊戲時常遇到三個超煩的限制：
- 視窗最小化、切分頁，或被其他視窗完全蓋住時，瀏覽器會觸發省電節流（Occlusion）導致**遊戲暫停**。
- 遊戲本身有**最小視窗解析度限制**，而且原廠 Chrome / Edge 視窗也寫死了約 `500px` 最小寬度，想拉小卻縮不下去，導致雙開佔掉整個螢幕。
- 遊戲嚴格禁止外掛與腳本，不敢裝油猴腳本或修改瀏覽器核心。

**BrowserDockBox 的解法**：保留你原本的 **Edge + Chrome 完整大尺寸**，透過 Windows 原生視窗定位將它們推到螢幕右下角邊緣，只在角落露出極小兩格（最小可調到 `70×40`！）。畫面保持真實前景可見、完全不縮原視窗尺寸、點一下右下角小格瞬間彈回原大小操作，操作完按 `Alt + Q` 立刻縮回角落！

### 2. ⏱️ 定時巡檢／收菜／體力回復循環提醒
掛機通常需要每隔幾分鐘回去點一次操作。內建**全自動三色倒數計時器**：
- 當你把兩個視窗都縮回角落時，**自動開始倒數**（預設 5 分鐘，可自訂 1～180 分鐘）。
- 時間到時控制條與右下角兩小格**同步變紅**並播放柔和音樂提醒（可自由關閉或試聽 6 首療癒曲目）。
- 點開視窗處理後自動重置，處理完再次縮回角落就自動開始下一輪！

### 3. 📈 盯盤、監控儀表板、邊工作邊掛直播
不限於遊戲，任何想「同時開著兩個特定視窗但平常不擋畫面，需要時一秒叫出」的情境都適用（支援任意 Windows 桌面視窗，且**絕不綁架**你其他工作用的瀏覽器視窗）。

---

## ✨ 核心特色

| 功能 | 說明 |
| :--- | :--- |
| **動態可擴充槽位（1～6 開）** | 預設單開 1 格最省空間；點 **`＋`** 一鍵新增至最多 6 個獨立視窗（Edge / Chrome / 任意視窗混搭），點 **`✕`** 自動還原並收縮，各槽位搭配獨立識別色，絕不綁架其他工作視窗。 |
| **右下角極小微露（預設）** | 保持瀏覽器原本大尺寸（突破瀏覽器 `500px` 與遊戲最小視窗限制），只在右下角依序錯開露出極小格子（`70×40` / `110×55` / `160×85` / `220×120`），支援橫排／直排。 |
| **點擊秒還原・支援最大化** | 點擊右下角微露小格，瞬間彈回原本位置與大尺寸（原本是最大化也會自動還原最大化）；按 **`Alt + Q`** 立刻縮回。 |
| **真視窗縮小停靠模式** | 亦可於 `⚙` 設定切換為直接縮小停靠模式，彈性配合不同需求。 |
| **防手滑三色倒數計時** | 🟢 **綠色**（待機／中途開窗暫停保留秒數）→ 🟡 **黃色**（全部縮小自動倒數）→ 🔴 **紅色**（時間到同步紅框提醒，開窗處理即自動重置）。 |
| **6 首柔和立體聲提示音樂** | 內建自然泛音＋微殘響合成樂器音色，**無刺耳警報聲**：<br>• **3 秒內短提示**：清脆風鈴、水滴豎琴、溫暖木琴<br>• **10 秒療癒旋律**：夢幻八音盒、午後電鋼琴、星空豎琴<br>支援一鍵靜音（`🔔`/`🔕`）、三段音量、即時試聽、開窗自動停播。 |

---

## 🛡️ 為什麼安全？（零腳本・零注入）

- **100% 原廠瀏覽器**：你照常使用自己電腦原本的 Microsoft Edge、Google Chrome 或其他瀏覽器。
- **0 JS 注入 / 0 記憶體讀寫**：本工具僅呼叫 Windows 原生 Win32 視窗位置與置頂 API（`SetWindowPos` / `ShowWindow` / `SetForegroundWindow`），與你親手用滑鼠把視窗拉到螢幕角落的效果完全相同。
- **0 外部網路連線**：完全離線本機執行，不會收集或上傳任何資料。

---

## 🚀 快速開始（3 步驟上手）

### 方式一：直接下載免安裝單檔（推薦）
1. 前往右側 **[Releases](https://github.com/0xlurk/BrowserDockBox/releases)** 下載最新版的 `BrowserDockBox.exe`（單檔約 220 KB，需安裝 [.NET 7 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/7.0)）。
2. 把你要掛機的分頁拉成獨立視窗（單開或 Edge + Chrome 多開皆可），開啟 `BrowserDockBox.exe`。
3. 點擊 **`選 #1`** 挑好第一個視窗（要多開就點 **`＋`** 隨時擴充至最多 6 個），按下 **`📥 縮到角落 (Alt+Q)`** 即可開始掛機！
   - 需要操作時：直接用滑鼠點右下角那兩小格（或點控制條上的視窗名）。
   - 操作完成後：按鍵盤 **`Alt + Q`** 立刻全部縮回角落並自動倒數。

### 方式二：自行從原始碼編譯
系統需求：Windows 10 / 11、[.NET 7 SDK](https://dotnet.microsoft.com/download/dotnet/7.0)

```powershell
# 複製專案
git clone https://github.com/0xlurk/BrowserDockBox.git
cd BrowserDockBox

# 編譯 Release 版本
dotnet build -c Release

# 打包為單一免安裝執行檔
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o ./publish
```

---

## ⌨️ 快捷鍵與操作提示

- **`Alt + Q`**：全域快捷鍵，一鍵將已綁定的視窗全部縮回右下角。
- **拖曳 `⋮⋮`**：自由移動控制條到螢幕任何位置，關閉時自動記憶位置、尺寸、倒數分鐘數與音樂偏好。
- **關閉程式時**：會自動將所有停靠中的視窗安全還原回原本大小與非置頂狀態。

---

## 🌐 English Overview

**BrowserDockBox** is a lightweight (~220 KB) Windows WPF utility built with pure Win32 APIs (`SetWindowPos`, `RegisterHotKey`) designed for players and multitaskers who need **1 to 6 browser windows (e.g., Edge + Chrome) to stay actively rendered without occupying the whole screen**.

### Why BrowserDockBox?
- **Prevent Browser Occlusion Pausing**: Many web games pause when minimized or covered by other windows due to Chromium's native occlusion throttling.
- **Bypass Minimum Window Size Limits**: Instead of shrinking browsers below their ~500px minimum width (or breaking game layout), **Corner Peek Mode** keeps windows at their full original resolution while sliding them to the bottom-right edge—leaving only two tiny clickable tiles (`70×40` to `220×120`).
- **100% Safe & Zero Injection**: Works with your stock Chrome/Edge windows. No JavaScript injection, no DOM tampering, no browser extensions, no memory reading.
- **Built-in Smart AFK Countdown Timer**: Automatically starts counting down (Yellow) when all bound windows are docked, pauses safely (Green) if you peek mid-way, turns Red (syncing with the corner tiles) when time's up, and plays one of **6 gentle synthesized stereo melodies** (3 short chimes under 3s, 3 relaxing 10s loops—no harsh alarms).

---

## 📄 License

This project is licensed under the [MIT License](LICENSE).
