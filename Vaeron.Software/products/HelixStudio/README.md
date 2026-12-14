# HelixStudio

裝在工廠電腦上的平台：平台離線運作，工具各自打包成工具套件檔（.stpkg），客戶照授權匯入。

## 在哪裡

- 平台：`src/HelixStudio/`（WPF）
- 平台和工具之間的約定：`src/HelixStudio.Contract/`
- 工具：`src/InSpecTool/`、`src/VNCSCP/`、`src/ProcessMonitor/`；工具的 `manifest.json` 是它的名稱、版本、說明，`guide/` 是操作說明的圖，跟著工具打包
- 資料庫：`database/PostgreSQL/`，庫 `helix_studio`，一個主題一個 schema（`databases/helix_studio/schemas/<主題>/`）
- 宣告：`product.json`（部署到哪、帶哪幾支工具、要哪幾把私鑰）
- 只有它用的安裝檔：`Desktop/`（`installer.json` 名稱、埠、出哪幾版、資料庫結構版本；`HelixStudio.iss` 安裝檔腳本；`obfuscar.xml` 混淆設定；`user-guide.txt` 裝進安裝資料夾的操作說明）

## 改程式

各層的寫法照專案外 `.claude/samples`（`Nova-Software/.claude/samples`）的 Store、Service、Logic、Core、Model。

## 多一支工具

1. `src/<工具>/` 開一格，放跟資料夾同名的專案檔與 `manifest.json`；執行 `dotnet sln add src/<工具>/<工具>.csproj`。
2. 它的表照下一節「改資料庫結構」加，主題名就是 schema 名。
3. `product.json` 的 `plugins` 加 `src/<工具>`。
4. 試做先放 `research/<題目>/`，試好才搬進 `src/`。

## 改資料庫結構

1. 討論好後改進開發資料庫（埠 5434，帳號、密碼在 `tools/Setup/compose.yaml`；正式安裝的資料庫服務才是 5433）。
2. 同步改 `database/PostgreSQL/databases/helix_studio/schemas/<主題>/` 裡那一樣東西的檔；新的檔在 `database/PostgreSQL/init.sql` 照順序加一行。
3. 新的主題在 `tools/BuildModels/appsettings.json` 用到它的那一支程式加進 `Schemas`，執行 `dotnet run --project tools/BuildModels` 重新產生模型。
4. 結構改了要讓客戶的資料庫重建時，把 `Desktop/installer.json` 的 `databaseVersion` 改成這一版。
