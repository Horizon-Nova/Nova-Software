# Licensing

發工具金鑰、簽工具套件（打包時 `deploy/Desktop` 用它簽）、產生簽章金鑰（環境準備用它產生開發用的那一把）。

進平台不用授權。只綁一樣：工具金鑰，綁一台電腦、一定帶到期日；開工具與解開工具設定都用它。試用和正式是同一份安裝檔，差別只在發的那一把工具金鑰：准開哪幾支工具、到哪一天。

## 發工具金鑰

在專案根目錄執行：

```
dotnet run --project tools/Licensing -- toolkey-read <申請碼>
dotnet run --project tools/Licensing -- toolkey <申請碼> ../keys/HelixStudio/toolkey.pem <客戶> <工具清單> <到期日>
```

- 申請碼：客戶開一支還沒啟用的工具時，「啟用」那一層按複製給你的那一段；裡面是那台電腦的機器識別與要開的工具。`toolkey-read` 先看它來自哪台電腦、要開哪一支。
- 私鑰：專案外 `keys/HelixStudio/toolkey.pem`，向 RuanLuojie 索取。
- 工具清單：工具 `manifest.json` 的 `tool_no`，逗號隔開（例：`local.inspec,local.vncscp`）。
- 到期日：`yyyy-MM-dd`，一定要給；當天仍可用。完全免費的發 `9999-01-01`（工具目錄照寫 9999-01-01）。沒有到期日的金鑰平台不收。
- 發出來的那一段交給客戶貼進「啟用」那一層；要改工具設定時同一把貼進設定裡那支工具的鎖，解開幾分鐘照設定「工具設定解鎖多久」。
