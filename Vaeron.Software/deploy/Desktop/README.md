# Desktop

把產品做成 Windows 安裝檔（Inno Setup）與工具套件。每個產品共用這一格：打包程式（`Package.csproj`、`Publisher.cs`）、安裝畫面的繁體中文字（`ChineseTraditional.isl`）、`legal/` 使用者授權合約與第三方聲明、`smoke.ps1` 安裝測試。

## 一個產品要有的

- `products/<產品>/product.json`：`deploy` 有 `Desktop`（值是平台那支程式，例：`src/HelixStudio`）、`plugins` 列工具、`keys` 有 `signing`
- `products/<產品>/Desktop/installer.json`：AppId、名稱、安裝資料夾、資料庫服務與埠、混淆後不能再看得到的型別名稱、資料庫結構版本、出哪幾版（.NET、CPU、PostgreSQL、VC++）
- `products/<產品>/Desktop/<產品>.iss`：安裝檔腳本；它旁邊的檔（例：操作說明）由它自己帶進安裝檔
- `products/<產品>/Desktop/obfuscar.xml`：混淆設定
- 正式簽章私鑰：專案外 `keys/<產品>/signing.pem`（位置寫在 `Directory.Build.props` 的 `KeyFolder`），不在版控、不會下載；向 RuanLuojie 索取

## 包版

先建置一次方案（`dotnet build Vaeron.Software.sln`），環境準備會把外部檔案與 NuGet 離線套件備好；之後打包不連網。在專案根目錄執行：

```
dotnet run --project deploy/Desktop -- HelixStudio
dotnet run --project deploy/Desktop -- HelixStudio VNCSCP
```

- 第一行打包整個產品：成品在 `out/release/HelixStudio/Desktop/HelixStudio-<版本>/<Windows 版本>/`，一份安裝檔，旁邊是那一版的工具套件。
- 第二行只打一支工具（名稱是 `src/` 底下的資料夾）：成品在 `out/release/HelixStudio/Desktop/<工具>-<版本>/<Windows 版本>/`，平台安裝檔與其他工具不動。
- 每一版自帶 .NET 的發佈在 `out/compile/HelixStudio/Release/<.NET>/<CPU>/publish/`；混淆、工具套件、解開的 PostgreSQL 與打包工具這些途中的檔在 `out/compile/Package/obj/`。
- 用 Visual Studio 時把 `Package` 設成啟始專案按 F5，打包整個產品。
- 打包出去的平台只信正式公鑰；嵌著開發用公鑰的 dll 會被擋下來。

## 安裝測試

`smoke.ps1` 在乾淨、沒有網路的測試機上安裝、開平台、平台開著時更新、移除、再裝一次，每一版各跑一次。每一步成不成看報告裡的 `log.csv`：那是安裝檔與平台寫進日誌的紀錄。報告在 `out/run/smoke-test/`。

```
powershell -ExecutionPolicy Bypass -File deploy/Desktop/smoke.ps1 -Product HelixStudio -Edition Win10-11-x64 -Vm HelixTest-Win11
```

測試機來自 VM-Lab（做法見那裡的 README）：`lab.ps1 -Image win11-ltsc-x64 -Name HelixTest-Win11`
