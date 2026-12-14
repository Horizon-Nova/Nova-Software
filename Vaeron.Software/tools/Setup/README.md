# Setup

建置前準備環境：每一次建置方案之前由 `Directory.Build.targets` 叫它，進度印在建置輸出；每一樣都在就一下跳過、不連網。

- 外部檔案：`vendor.json` 列的 PostgreSQL、VC++ 下載到 `out/run/vendor/`，邊下載邊驗 sha256，對不上就停下來
- NuGet 離線套件：收進 `out/run/vendor/nuget/`，打包只從這裡拿；專案加了套件或換了 SDK 會自己重新收集
- 開發用簽章金鑰：產生在 `out/run/signing/`；Debug 版的平台信這一把，自己簽的工具套件裝得起來
- 開發資料庫：有 Docker 時照 `compose.yaml` 啟動 `helix-studio-db`（埠 5434，不跟這台電腦上正式安裝的 HelixStudioDB 搶 5433），資料在 `out/run/PostgreSQL/`；第一次啟動照 `initdb/helix_studio.sql` 跑 `database/PostgreSQL/init.sql`；沒有 Docker 只警告
- 位置：都寫在專案根目錄的 `Directory.Build.props`

## 第一次在一台電腦上

1. 用 Visual Studio 開 `Vaeron.Software.sln`，或只裝 .NET SDK 用命令列（SDK 版本照 `global.json`；用 VS 時缺的元件照 `.vsconfig` 提示安裝）。
2. 建置一次：`dotnet build Vaeron.Software.sln`。只有這一次要連網。
3. 要打包或發授權時，向 RuanLuojie 索取正式私鑰，放進專案外的 `keys/HelixStudio/`。

## 開發資料庫照 init.sql 重建

1. `docker compose -f tools/Setup/compose.yaml down`
2. 刪掉 `out/run/PostgreSQL/`。
3. 建置一次方案：容器重新啟動，資料夾是空的，照 `database/PostgreSQL/init.sql` 建好。

## 換外部檔案

換 PostgreSQL 或 VC++ 版本時，改 `vendor.json` 的路徑、來源與 sha256，再建置一次。
