# BuildModels

從資料庫產生 EF Core 模型：每一個主題（schema）的表與 `vw_` 各一個類別，連同 DbContext，寫進用到它的那支程式的 `Models/<資料庫>/`。那個資料夾只放產生的檔，不手改。

- 連線：平台開發用的那一份，`src/HelixStudio/appsettings.json`
- 目標：`appsettings.json` 的 `Targets`，一筆是一份模型：`Database` 連哪一個資料庫、`Output` 寫到哪個資料夾、`Schemas` 哪幾個主題

## 重新產生

1. 開發資料庫已經是要的結構（埠 5434，程式帳號 helix_app）。
2. 在專案根目錄執行 `dotnet run --project tools/BuildModels`。
